using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using BACprobe.Core.Alarms;
using BACprobe.Core.Bbmd;
using BACprobe.Core.Browsing;
using BACprobe.Core.Discovery;
using BACprobe.Core.Export;
using BACprobe.Core.Jobs;
using BACprobe.Core.Learning;
using BACprobe.Core.Live;
using BACprobe.Core.Networking;
using BACprobe.Core.Writing;
using System.IO.BACnet;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BACprobe.App;

// Exports, job files, and the result banner after a save.
public sealed partial class MainViewModel
{
    private bool CanExportSelected() => !IsExporting && !_openingJob && SelectedDevice is not null && Objects.Count > 0;

    private bool CanExportAll() => !IsExporting && !IsScanning && !_openingJob && Devices.Count > 0 && (_svc is not null || _pointCache.Count > 0);

    /// <summary>
    /// Every device's point list. Live: read now (so values are fresh). Offline (a job is open): the saved points.
    /// Devices that cannot be read are returned with a reason instead of silently dropped.
    /// </summary>
    private async Task<(List<ExportDevice> Devices, List<(DeviceRow Row, string Reason)> Failed)> CollectAllAsync(IProgress<string> progress)
    {
        var collected = new List<ExportDevice>();
        var failed = new List<(DeviceRow, string)>();
        var rows = Devices.ToList();
        if (_svc is not { } svc)
        {
            // Offline (a saved job): use what was saved.
            foreach (var d in rows)
            {
                if (_pointCache.TryGetValue(d.Instance, out var saved)) collected.Add(saved);
                else failed.Add((d, "points were not read when the job was saved"));
            }
            return (collected, failed);
        }

        // A few devices at a time on the IP network; one at a time behind each router network (an MS/TP trunk) or over MS/TP.
        var devices = rows.Select(r => r.Device).ToList();
        var how = ReadLanes.Describe(ReadLanes.Plan(devices, svc.IsSharedMedium));
        var done = 0;
        var results = await ReadLanes.RunAsync(devices, svc.IsSharedMedium, async d =>
        {
            var read = await PointExporter.CollectAsync(svc.OpenDevice(d), d,
                new Progress<string>(m => progress.Report($"{Volatile.Read(ref done)} of {rows.Count} devices read, {how}. {m}")));
            Interlocked.Increment(ref done);
            return read;
        });
        for (var i = 0; i < results.Count; i++)
        {
            if (results[i] is { Value: { } read })
            {
                _pointCache[rows[i].Instance] = read;
                collected.Add(read);
            }
            else failed.Add((rows[i], results[i].Error?.Message ?? "not read"));
        }
        return (collected, failed);
    }

    [RelayCommand(CanExecute = nameof(CanExportSelected))]
    private async Task ExportSelectedAsync()
    {
        var row = SelectedDevice;
        if (row is null) return;
        var device = new ExportDevice(row.Device, row.ExportName,
            Objects.Select(o => o.Summary).ToList());
        await ExportAsync([device], $"{SafeFileName(device.Name)}-points");
    }

    [RelayCommand(CanExecute = nameof(CanExportAll))]
    private async Task ExportAllAsync()
    {
        var choice = PickExportFile("all-devices-points");
        if (choice is null)
        {
            Status = "Export cancelled.";
            return;
        }

        IsExporting = true;
        try
        {
            List<ExportDevice> collected;
            List<(DeviceRow Row, string Reason)> failed;
            try { (collected, failed) = await CollectAllAsync(new Progress<string>(m => Status = m)); }
            catch (Exception ex)
            {
                Status = $"Could not read the devices for the export: {ex.Message} Likely cause: the connection was closed or dropped while reading. " +
                         "Next step: Scan again, then export again.";
                return;
            }
            if (collected.Count == 0)
            {
                Status = "Could not read any device, so nothing was exported. Likely cause: network drop or the devices stopped answering. Next step: check the connection and try again.";
                return;
            }
            await SaveExportAsync(collected, choice.Value, [.. failed.Select(f => $"device {f.Row.Instance} ({f.Reason})")]);
        }
        finally { IsExporting = false; }
    }

    // Saving reads every device, and opening replaces the connection: neither while a scan, an export or a write is still running.
    private bool CanSaveJob() => !IsScanning && !IsExporting && !_openingJob;

    private bool CanOpenJob() => !IsScanning && !IsExporting && !IsWriting && !_openingJob;

    // While a job file is being read (seconds, from a slow share) nothing else may start: opening it replaces the connection, so a
    // scan, export, save or MS/TP join begun meanwhile would lose it under its feet. Open job and a recent job are two commands, so
    // each one's own "running" state does not cover the other either.
    private bool _openingJob;

    /// <summary>The recent job files (File > Open recent, the Job drop-down), most recent first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartPageRecentJobs), nameof(HasRecentJobs), nameof(HasMoreRecentJobs))]
    private IReadOnlyList<RecentJobRow> _recentJobs = ToRows(AppSettings.Current.RecentJobs);

    /// <summary>The start page lists only the first few, so the pre-flight results below stay in view.</summary>
    public IReadOnlyList<RecentJobRow> StartPageRecentJobs => RecentJobs.Take(StartPageRecentCount).ToList();

    public const int StartPageRecentCount = 4;

    public bool HasRecentJobs => RecentJobs.Count > 0;

    public bool HasMoreRecentJobs => RecentJobs.Count > StartPageRecentCount;

    private static List<RecentJobRow> ToRows(IReadOnlyList<string> paths) => paths.Select((p, i) => new RecentJobRow(p, i)).ToList();

    private void UpdateRecentJobs(Func<IReadOnlyList<string>, IReadOnlyList<string>> change)
    {
        AppSettings.Update(s => s with { RecentJobs = change(s.RecentJobs) });
        RecentJobs = ToRows(AppSettings.Current.RecentJobs);
        ClearRecentJobsCommand.NotifyCanExecuteChanged();
    }

    private void RememberJob(string path) => UpdateRecentJobs(list => Core.Jobs.RecentJobs.Add(list, path));

    [RelayCommand(CanExecute = nameof(HasRecentJobs))]
    private void ClearRecentJobs()
    {
        UpdateRecentJobs(_ => []);
        Status = "Cleared the recent jobs list. The job files themselves are untouched.";
    }

    [RelayCommand(CanExecute = nameof(CanSaveJob))]
    private async Task SaveJobAsync()
    {
        if (Devices.Count == 0)
        {
            Status = "There is nothing to save yet. Scan for devices first (or open an existing job).";
            return;
        }

        var name = JobName.Trim().Length > 0 ? JobName.Trim() : "BACprobe job";
        var path = PickJobSavePath(SafeFileName(name));
        if (path is null)
        {
            Status = "Save cancelled.";
            return;
        }

        IsExporting = true; // blocks Scan/Export while we read every device
        try
        {
            var (collected, failed) = await CollectAllAsync(new Progress<string>(m => Status = m));
            var saved = collected.Select(c => SavedDevice.From(c.Device, c.Name, c.Objects))
                .Concat(failed.Select(f => SavedDevice.From(f.Row.Device, f.Row.ExportName, null)))
                .OrderBy(d => d.Instance).ToList();

            var sessionLog = _log.Entries;
            var writeLog = _persistedLog.Concat(sessionLog.Skip(_sessionLogSaved)).ToList();
            var info = new JobInfo(name, JobNotes.Trim(), _jobCreated, DateTimeOffset.Now,
                BbmdText.Trim().Length > 0 ? BbmdText.Trim() : null, SelectedAdapter?.Info.Cidr,
                typeof(MainViewModel).Assembly.GetName().Version?.ToString() ?? "");

            await Task.Run(() => JobFile.Save(path, new JobSnapshot(info, saved, writeLog, Notes.All, Watch.Items)));
            _persistedLog = writeLog;
            _sessionLogSaved = sessionLog.Count;

            Status = $"Saved job \"{name}\": {saved.Count} device(s), {saved.Sum(d => d.Objects.Count)} object(s) to {path}.";
            if (failed.Count > 0)
                Status += $" Points NOT saved for: {string.Join(", ", failed.Select(f => $"{f.Row.Instance} ({f.Reason})"))}.";
            ShowResult(Status, path);
            RememberJob(path);
        }
        catch (JobFileException ex)
        {
            Status = ex.Message.Replace("\n", " ");
        }
        finally { IsExporting = false; }
    }

    [RelayCommand(CanExecute = nameof(CanOpenJob))]
    private async Task OpenJobAsync()
    {
        // Pick the file first: answering "leave them in place" and then cancelling the picker would forget overrides still on devices.
        var path = PickJobOpenPath();
        if (path is null) return;
        await OpenJobFileAsync(path, fromRecent: false);
    }

    /// <summary>A job from the recent list: the same way in as Open job (writes finish, overrides are offered for release, tool windows close).</summary>
    [RelayCommand(CanExecute = nameof(CanOpenJob))]
    private async Task OpenRecentJobAsync(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        await OpenJobFileAsync(path, fromRecent: true);
    }

    private void SetOpeningJob(bool value)
    {
        _openingJob = value;
        OpenJobCommand.NotifyCanExecuteChanged();
        OpenRecentJobCommand.NotifyCanExecuteChanged();
        ScanCommand.NotifyCanExecuteChanged();
        SaveJobCommand.NotifyCanExecuteChanged();
        MakeReportCommand.NotifyCanExecuteChanged();
        ExportAllCommand.NotifyCanExecuteChanged();
        ExportSelectedCommand.NotifyCanExecuteChanged();
        ConnectMstpCommand.NotifyCanExecuteChanged();
        LeaveMstpCommand.NotifyCanExecuteChanged();
    }

    private async Task OpenJobFileAsync(string path, bool fromRecent)
    {
        if (_openingJob) return;
        SetOpeningJob(true);
        try { await LoadAndShowJobAsync(path, fromRecent); }
        finally { SetOpeningJob(false); }
    }

    private async Task LoadAndShowJobAsync(string path, bool fromRecent)
    {
        Status = $"Opening {Core.Jobs.RecentJobs.FileName(path)}...";
        // One trip to the disk or share: an offline share answers each question only after a timeout, so a missing recent file is
        // explained from that same background step instead of asking File.Exists again.
        var (job, error, problem) = await Task.Run(() => ReadJob(path, fromRecent));
        if (_disposed) return; // the window closed while the file was being read
        if (job is null)
        {
            if (problem is not null) OfferToForget(path, problem);
            else Status = error!.Replace("\n", " ");
            return;
        }
        if (!await ResolveOverridesAsync()) return; // opening a job closes the connection

        // Opening a job leaves live mode: close the connection and show the saved snapshot.
        IsLive = false;
        CanUseLive = false;
        ConnectionReset?.Invoke();
        _browseCts?.Cancel();
        _svc?.Dispose();
        _svc = null;
        OnPropertyChanged(nameof(CanCheckDevice));
        _writer = null;
        SetMstp(null);
        ResetBrowsing();

        Notes.Load(job.AllNotes);
        Watch.Load(job.AllWatch);
        OnPropertyChanged(nameof(WatchButtonText));
        Note.Target(SelectedDevice, SelectedObject);
        _openedJob = job.Info;
        _baseline = job.Devices;
        _baselineName = job.Info.Name;
        ClearNetworkCheck();
        JobName = job.Info.Name;
        JobNotes = job.Info.Notes;
        if (job.Info.BbmdText is not null) BbmdText = job.Info.BbmdText;
        _jobCreated = job.Info.CreatedAt;
        _persistedLog = [.. job.WriteLog];
        _sessionLogSaved = _log.Entries.Count;
        _visitLogStart = _log.Entries.Count;
        WriteLogLines.Clear();
        foreach (var e in job.WriteLog) WriteLogLines.Add(e.Text);

        foreach (var d in job.Devices)
        {
            Devices.Add(new DeviceRow(d.ToDiscovered()));
            if (d.PointsRead) _pointCache[d.Instance] = d.ToExportDevice();
        }
        UpdateOverrideSummary();
        OfflineBanner = $"Viewing saved job \"{job.Info.Name}\" from {job.Info.SavedAt.LocalDateTime:yyyy-MM-dd HH:mm}. These values are a snapshot, not live. " +
                        "Click Scan to connect and read live values; the scan will also compare what answers with this job.";
        Status = $"Opened {job.Devices.Count} device(s) from {path}. Select one to see its saved points.";
        ExportAllCommand.NotifyCanExecuteChanged();
        RememberJob(path);
    }

    /// <summary>
    /// Reads a job file off the UI thread. For a recent job that is gone or will not open, also works out why (a missing file is
    /// explained from which part of its path is still there, without loading).
    /// </summary>
    private static (JobSnapshot? Job, string? Error, RecentJobProblem? Problem) ReadJob(string path, bool fromRecent)
    {
        if (fromRecent && !File.Exists(path)) return (null, null, Core.Jobs.RecentJobs.ExplainMissing(path, Directory.Exists));
        try { return (JobFile.Load(path), null, null); }
        catch (JobFileException ex)
        {
            if (!fromRecent) return (null, ex.Message, null);
            return (null, ex.Message, File.Exists(path)
                ? Core.Jobs.RecentJobs.ExplainUnreadable(path, ex.Message)
                : Core.Jobs.RecentJobs.ExplainMissing(path, Directory.Exists)); // gone between the check and the load
        }
    }

    /// <summary>A recent job that would not open: say why, then remove it from the list only if the tech says so.</summary>
    private void OfferToForget(string path, RecentJobProblem problem)
    {
        Status = $"Could not open {Core.Jobs.RecentJobs.FileName(path)}: {problem.Headline}. " +
                 (problem.Unreadable ? problem.Cause.Replace("\n", " ") : $"Likely cause: {problem.Cause} Next step: {problem.NextStep}");
        if (!AskRemoveRecentJob(problem)) return;
        UpdateRecentJobs(list => Core.Jobs.RecentJobs.Remove(list, path));
        Status = $"Removed {Core.Jobs.RecentJobs.FileName(path)} from the recent jobs list.";
    }

    private async Task ExportAsync(IReadOnlyList<ExportDevice> devices, string suggestedName)
    {
        var choice = PickExportFile(suggestedName);
        if (choice is null)
        {
            Status = "Export cancelled.";
            return;
        }

        IsExporting = true;
        try { await SaveExportAsync(devices, choice.Value, []); }
        finally { IsExporting = false; }
    }

    private async Task SaveExportAsync(IReadOnlyList<ExportDevice> devices, (string Path, ExportFormat Format) choice, List<string> failed)
    {
        try
        {
            await Task.Run(() => PointExporter.Write(choice.Path, choice.Format, devices));
            var points = devices.Sum(d => d.Points.Count());
            Status = $"Exported {points} point(s) from {devices.Count} device(s) to {choice.Path}.";
            if (failed.Count > 0) Status += $" NOT included: {string.Join("; ", failed)}.";
            ShowResult(Status, choice.Path);
        }
        catch (Exception ex)
        {
            // Any failure, not only the file system's: the Excel writer can throw too, and nothing here may reach the crash handler.
            Status = ExportErrors.Explain(ex, choice.Path);
        }
    }

    private void ShowResult(string message, string path)
    {
        ResultMessage = message;
        ResultPath = path;
    }

    [RelayCommand]
    private void DismissResult()
    {
        ResultMessage = "";
        ResultPath = "";
    }

    private bool HasResultFile() => ResultPath.Length > 0 && File.Exists(ResultPath);

    [RelayCommand(CanExecute = nameof(HasResultFile))]
    private void OpenResultFile()
    {
        try
        {
            Process.Start(new ProcessStartInfo(ResultPath) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Status = $"Could not open the file: {ex.Message} Likely cause: no program is set to open this file type. " +
                     "Next step: use Show in folder and open it from there.";
        }
    }

    [RelayCommand(CanExecute = nameof(HasResultFile))]
    private void ShowResultInFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{ResultPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Status = $"Could not open the folder: {ex.Message} The file is at {ResultPath}.";
        }
    }

    private static string SafeFileName(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}
