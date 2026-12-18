using System.IO;
using System.Text;
using BACprobe.Core.Discovery;
using BACprobe.Core.Export;
using BACprobe.Core.Jobs;
using BACprobe.Core.Reporting;
using CommunityToolkit.Mvvm.Input;

namespace BACprobe.App;

// The handover report: what was found and what was changed, as an HTML file for the next tech or the customer.
public sealed partial class MainViewModel
{
    /// <summary>The last network check and device health findings on this connection (null before the first scan).</summary>
    private IReadOnlyList<NetworkFinding>? _lastFindings;

    /// <summary>The Alarms window's last complete read on this connection (null if it was not opened).</summary>
    private AlarmSnapshot? _lastAlarms;

    /// <summary>How the current IP connection was made, set when the scan opened it (the adapter box may have changed since).</summary>
    private string? _connectionText;

    /// <summary>The BBMD the current IP connection registered with, as typed when the scan started (null: none, or MS/TP).</summary>
    private string? _connectionBbmd;

    /// <summary>Where this visit's write log starts: entries before it belong to an earlier job (set when a job is opened).</summary>
    private int _visitLogStart;

    /// <summary>The job being viewed offline (opened, not scanned since); null once a scan or MS/TP join made a live connection.</summary>
    private JobInfo? _openedJob;

    /// <summary>Set by the window: where to save the report (null = cancelled).</summary>
    public Func<string, string?> PickReportPath { get; set; } = _ => null;

    [RelayCommand(CanExecute = nameof(CanSaveJob))]
    private async Task MakeReportAsync()
    {
        if (Devices.Count == 0)
        {
            Status = "There is nothing to report yet. Scan for devices first, or open a saved job.";
            return;
        }
        var name = JobName.Trim().Length > 0 ? JobName.Trim() : "BACprobe visit";
        var path = PickReportPath($"{SafeFileName(name)}-handover-{DateTime.Now:yyyy-MM-dd}");
        if (path is null)
        {
            Status = "Report cancelled.";
            return;
        }

        IsExporting = true; // reading every device: no scan or export meanwhile
        try
        {
            // Live, read every device again so problem points and overrides are as they are now, at handover; offline, the saved points.
            var (collected, failed) = await CollectAllAsync(new Progress<string>(m => Status = $"Making the report: {m}"));
            var devices = collected.Select(c => new ReportDevice(c.Device, c.Name, c.Objects))
                .Concat(failed.Select(f => new ReportDevice(f.Row.Device, f.Row.ExportName, null, f.Reason)))
                .OrderBy(d => d.Device.InstanceId).ToList();

            // Only this visit's writes: entries from before a job was opened belong to another site.
            var session = _log.Entries.Skip(_visitLogStart).ToList();
            var offline = _svc is null ? _openedJob : null;
            var input = new HandoverInput
            {
                JobName = name,
                JobNotes = JobNotes,
                MadeAt = DateTimeOffset.Now,
                AppVersion = typeof(MainViewModel).Assembly.GetName().Version?.ToString() ?? "",
                SavedJobAt = offline?.SavedAt,
                Connection = offline is not null
                    ? offline.AdapterCidr is { Length: > 0 } cidr ? $"BACnet/IP on {cidr} (as saved in the job)" : null
                    : IsMstpConnected ? MstpConnectionText : _connectionText,
                // Offline the job's own BBMD; live the one this connection used, not whatever the box says now.
                Bbmd = offline is not null ? (string.IsNullOrWhiteSpace(offline.BbmdText) ? null : offline.BbmdText.Trim())
                    : _connectionBbmd is null ? null : BbmdStatus.Length > 0 ? $"{_connectionBbmd} - {BbmdStatus}" : _connectionBbmd,
                Devices = devices,
                Findings = offline is null ? _lastFindings : null,
                Alarms = offline is null ? _lastAlarms : null,
                // A saved job's own entries are already in _persistedLog; this session's entries are listed on their own.
                SessionWrites = offline is null ? session : [],
                EarlierWrites = offline is null ? [.. _persistedLog.Where(e => !session.Contains(e))] : _persistedLog,
                LeftInPlace = offline is null ? _overrides.Active : null,
                Notes = Notes.All,
            };

            var html = HandoverHtml.Render(HandoverReport.Build(input));
            await Task.Run(() => File.WriteAllText(path, html, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)));

            Status = $"Saved the handover report for \"{name}\" ({devices.Count} device(s)) to {path}.";
            if (failed.Count > 0)
                Status += $" Points NOT read for: {string.Join(", ", failed.Select(f => $"{f.Row.Instance} ({f.Reason})"))}; the report says so.";
            ShowResult(Status, path);
        }
        catch (Exception ex) when (ExportFailure.IsFileProblem(ex))
        {
            Status = ExportErrors.Explain(ex, path);
        }
        catch (Exception ex)
        {
            // A bug, not the file: never let it reach the crash handler without saying what to do.
            var details = CrashLog.Write(ex, $"handover report to {path}");
            Status = $"Could not make the report: {ex.Message} Likely cause: a bug in BACprobe, or the connection dropped while reading the devices. " +
                     "Next step: Scan again and make the report again; if it keeps failing, report it" + (details is null ? "." : $" with the details file {details}.");
        }
        finally { IsExporting = false; }
    }
}
