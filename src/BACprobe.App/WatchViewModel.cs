using BACprobe.Core.Accessibility;
using System.Collections.ObjectModel;
using System.IO.BACnet;
using System.Windows;
using BACprobe.Core.Browsing;
using BACprobe.Core.Discovery;
using BACprobe.Core.Display;
using BACprobe.Core.Live;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BACprobe.App;

/// <summary>One watched point as the list shows it.</summary>
public sealed partial class WatchRow : ObservableObject
{
    public WatchRow(WatchEntry entry, string deviceName)
    {
        Entry = entry;
        Device = $"{entry.Device} - {deviceName}"; // these never change: built once, not on every live update
        ObjectId = $"{BacnetNames.ObjectTypeShort(entry.Point.type)} {entry.Point.instance}";
        // The list's name for an unnamed device is already "device 1001": not "device 1001 - device 1001".
        _deviceWords = deviceName == $"device {entry.Device}" ? deviceName : $"device {entry.Device} - {deviceName}";
    }

    public WatchEntry Entry { get; }
    public string Device { get; }
    public string ObjectId { get; }
    public ObjectSummary? Summary { get; private set; }
    private readonly string _deviceWords;

    [ObservableProperty] private string _problem = "";
    [ObservableProperty] private string _updated = "";

    public string Name => Summary?.Name ?? Entry.Label;
    public string Value => Summary is null ? "-" : Summary.ValueText;
    /// <summary>
    /// A read that failed; else the point's problems, then its override ("Fault: open loop; P8 Manual Operator"). The problem comes first
    /// because it decides the colour, and a narrow column cuts the end off (the whole text is the cell's tooltip).
    /// </summary>
    public string Status => Problem.Length > 0 ? Problem : Summary is null ? ""
        : string.Join("; ", new[] { Summary.ProblemText, Summary.IsOverridden ? Summary.OverrideText : "" }.Where(t => t.Length > 0));

    /// <summary>
    /// The colour of <see cref="Status"/>: a read that failed is a fault; a problem's colour wins over an override's, since a fault behind
    /// an override is the one that needs looking at (the words name both).
    /// </summary>
    public Meaning StatusMeaning => Problem.Length > 0 ? Meaning.Fault
        : Summary is null ? Meaning.None
        : Meanings.ForPoint(Summary);

    /// <summary>
    /// What screen readers say for the row: "AV 3, Zone Setpoint, 72.5 °F, overridden at priority 8 (Manual Operator), device 1001 - AHU-1",
    /// with a read problem ("no answer") before the device. Raised with every live update.
    /// </summary>
    public string AccessibleName => Summary is { } s
        ? AccessibleText.Join(AccessibleText.Point(s, Name), Problem, _deviceWords)
        : AccessibleText.Join(ObjectId, Name, Problem, _deviceWords);

    public override string ToString() => AccessibleName;

    public void Set(ObjectSummary? summary, string? problem, bool stamp)
    {
        Summary = summary;
        Problem = problem ?? "";
        if (stamp) Updated = DateTime.Now.ToString("HH:mm:ss");
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(StatusMeaning));
        OnPropertyChanged(nameof(AccessibleName));
    }
}

/// <summary>
/// The watch list window: the points a tech is keeping an eye on, across devices, kept current with COV where the device
/// supports it and polling for the rest. Reads only. Offline (a saved job) it shows the saved list with the saved values.
/// </summary>
public sealed partial class WatchViewModel : ObservableObject, IDisposable
{
    private readonly WatchList _list;
    private readonly DiscoveryService? _svc;
    private readonly IReadOnlyDictionary<uint, DiscoveredDevice> _devices;
    private readonly Func<uint, string?> _names;
    private readonly Func<uint, BacnetObjectId, ObjectSummary?> _saved;
    private readonly LiveOptions _options;
    private readonly Action _changed;
    private CancellationTokenSource? _cts;

    public WatchViewModel(WatchList list, DiscoveryService? svc, IReadOnlyDictionary<uint, DiscoveredDevice> devices,
        Func<uint, string?> names, Func<uint, BacnetObjectId, ObjectSummary?> saved, LiveOptions options, Action changed)
    {
        _list = list;
        _svc = svc;
        _devices = devices;
        _names = names;
        _saved = saved;
        _options = options;
        _changed = changed;
        Filter = new(Rows, r => [r.Device, r.ObjectId, r.Name]);
    }

    public ObservableCollection<WatchRow> Rows { get; } = [];

    /// <summary>The filter box over the list: device, object and name (never the live value).</summary>
    public ListFilter<WatchRow> Filter { get; }
    public ObservableCollection<string> DeviceStatuses { get; } = [];

    [ObservableProperty] private string _status = "";
    [ObservableProperty] private WatchRow? _selectedRow;

    /// <summary>The line over the list when no point is on it (Core EmptyListText); the filter box speaks for itself.</summary>
    [ObservableProperty] private string _emptyText = "";

    // Looked up each time, not copied when the window opened: a window opened while the scan was still reading device names, and
    // kept open (a second Watch list press brings it forward), picks the names up on Refresh.
    private string NameOf(uint device) => _names(device) is { } n && n != "-" ? n : $"device {device}";

    /// <summary>Build the rows and, when connected, read them once and keep them live.</summary>
    public async Task StartAsync()
    {
        Stop();
        Rows.Clear();
        DeviceStatuses.Clear();
        foreach (var e in _list.Items) Rows.Add(new WatchRow(e, NameOf(e.Device)));
        EmptyText = EmptyListText.Watch(Rows.Count);
        if (Rows.Count == 0)
        {
            Status = ""; // the line over the empty list says what to do
            return;
        }

        if (_svc is null)
        {
            foreach (var row in Rows) row.Set(_saved(row.Entry.Device, row.Entry.Point), null, stamp: false);
            Status = $"{Rows.Count} point(s) from the saved job. These are the saved values, not live; Scan to connect and watch them live.";
            NoteListChanges();
            return;
        }

        var cts = _cts = new CancellationTokenSource();
        Status = $"Reading {Rows.Count} point(s) across {_list.ByDevice().Count} device(s)...";
        var session = new WatchSession(_svc, _devices, _options);
        try
        {
            var readings = await session.ReadAsync(_list.Items, cts.Token);
            if (cts.IsCancellationRequested) return;
            var byEntry = Rows.ToDictionary(r => r.Entry);
            foreach (var r in readings)
                if (byEntry.TryGetValue(r.Entry, out var row)) row.Set(r.Summary, r.Problem, stamp: r.Summary is not null);

            var summaries = Rows.Where(r => r.Summary is not null).ToDictionary(r => r.Summary!);
            var bad = readings.Count(r => r.Summary is null);
            Status = bad == 0 ? $"Watching {summaries.Count} point(s) live." : $"Watching {summaries.Count} point(s); {bad} could not be read (see the Status column).";
            NoteListChanges(); // points added or taken off while the first reads went out (a press brought this window forward meanwhile)

            session.PointChanged += (_, s) => UiThread.Post(() =>
            {
                if (cts.IsCancellationRequested || !summaries.TryGetValue(s, out var row)) return;
                row.Set(s, null, stamp: true);
            });
            session.DeviceStatus += (device, text) => UiThread.Post(() => SetDeviceStatus(cts, device, text));
            _ = Task.Run(() => session.RunAsync(readings, cts.Token));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Status = $"Could not start the watch: {ex.Message} Likely cause: the network dropped. Next step: Scan again, then reopen the list.";
        }
    }

    private void SetDeviceStatus(CancellationTokenSource cts, uint device, string text)
    {
        if (cts.IsCancellationRequested) return;
        // The device's name and the status text (which can quote an error) kept on one line: the string is also its screen-reader name.
        var prefix = $"{device} {AccessibleText.Line(NameOf(device))}: ";
        var line = prefix + AccessibleText.Line(text);
        for (var i = 0; i < DeviceStatuses.Count; i++)
            if (DeviceStatuses[i].StartsWith(prefix, StringComparison.Ordinal)) { DeviceStatuses[i] = line; return; }
        DeviceStatuses.Add(line);
    }

    private void Stop()
    {
        _cts?.Cancel();
        _cts = null;
    }

    [RelayCommand]
    private async Task RemoveSelectedAsync()
    {
        if (SelectedRow is not { } row) return;
        _list.Remove(row.Entry.Device, row.Entry.Point);
        _changed();
        await StartAsync();
    }

    [RelayCommand]
    private async Task ClearAsync()
    {
        _list.Clear();
        _changed();
        await StartAsync();
    }

    [RelayCommand]
    private Task RefreshAsync() => StartAsync();

    /// <summary>
    /// Watch list pressed again while this window is open: it keeps its live session (restarting it would read every point again),
    /// and when points were added or taken off since it read the list, the status says so and names Refresh.
    /// </summary>
    public void NoteListChanges()
    {
        if (_list.ChangedSince(Rows.Select(r => r.Entry)) is { } changed) Status = changed;
        // Opened empty and points added since: the status says press Refresh, so the empty-list line must not say "no points".
        if (Rows.Count == 0)
        {
            EmptyText = EmptyListText.Watch(_list.Items.Count);
            if (_list.Items.Count == 0) Status = ""; // added and taken off again: no "press Refresh" left under "no points"
        }
    }

    public void Dispose() => Stop();
}
