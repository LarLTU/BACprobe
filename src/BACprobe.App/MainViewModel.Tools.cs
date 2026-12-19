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
using BACprobe.Core.Reporting;
using BACprobe.Core.Shortcuts;
using BACprobe.Core.ToolWindows;
using BACprobe.Core.Writing;
using System.IO.BACnet;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BACprobe.App;

// The tool windows the main window opens: Find, trends, quick-copy, BBMD check, watch list, compare, alarms, MS/TP monitor.
public sealed partial class MainViewModel
{
    /// <summary>Open the Find window: search every point on every device read so far.</summary>
    [RelayCommand]
    private void OpenFind()
    {
        var key = ToolWindowKey.ForApp(ToolKind.Find);
        if (BringForward(key)) return; // its words and results stay
        ShowFind(key, NewFind());
    }

    private FindViewModel NewFind() => new(
        getIndex: () => [.. _pointCache.Values],
        deviceCount: () => Devices.Count,
        readAllDevices: async progress =>
        {
            IsExporting = true; // blocks Scan while we read every device
            try
            {
                var (collected, _) = await CollectAllAsync(progress);
                return collected.Count;
            }
            finally { IsExporting = false; }
        },
        goTo: GoToPointAsync,
        isOffline: () => _svc is null,
        askNetwork: _svc is null ? null : (name, id) => _svc.WhoHasAsync(name, id, TimeSpan.FromSeconds(3)));

    // Each Go to point gets a number: a newer one (another double-click) takes over from one still waiting for a device to load.
    private int _goToRequest;

    /// <summary>
    /// Select exactly the device a Find, Alarms or Who-Has row came from (number AND address: two devices may share a number),
    /// wait for its objects to load, then select the point. Gives up quietly if the tech picks another device meanwhile, and never
    /// looks for the point in another device's list.
    /// </summary>
    private async Task GoToPointAsync(DeviceKey key, BacnetObjectId id)
    {
        var request = ++_goToRequest;
        var label = BacnetNames.ObjectLabel(id);
        var device = DeviceLookup.Find(Devices, r => r.Device, key);
        if (device is null)
        {
            var now = Devices.Where(d => d.Instance == key.Instance).Select(d => d.Address).ToList();
            Status = now.Count > 0
                ? $"Could not go to {label}: {key} is no longer in the list; device {key.Instance} now answers from {string.Join(", ", now)}. " +
                  "Likely cause: the device moved, or two devices share the number. Next step: search again, so the result names the device as it is now."
                : $"Could not go to {label}: {key} is no longer in the list. Likely cause: a new scan did not find it, or another job was opened. " +
                  "Next step: Scan again to find it.";
            return;
        }

        if (!ReferenceEquals(SelectedDevice, device)) SelectedDevice = device; // starts loading its objects
        while (true)
        {
            if (request != _goToRequest) return;                    // a newer Go to point took over
            if (!ReferenceEquals(SelectedDevice, device)) return;   // the tech picked another device meanwhile: leave that alone
            if (ReferenceEquals(_objectsDevice, device)) break;     // this device's objects are in the list
            if (_objectsLoad.IsCompleted) return;                   // the load failed or was cancelled; its own status says why
            await Task.Delay(100);
        }

        var row = Objects.FirstOrDefault(o => o.Summary.Id.Equals(id));
        if (row is null)
        {
            Status = $"{label} is not in {device.DisplayName}'s object list. Likely cause: the object was deleted or renumbered since it was found. " +
                     "Next step: search again, or select the device to read its list again.";
            return;
        }
        // A point the filter box or the Show filter hides cannot be selected in the grid: clear them instead of selecting nothing.
        RevealPoint(row);
        SelectPoint(row); // exactly this one, even when several were selected

    }


    // Trend logs have no value to write; instead the tech can open their history.
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ViewTrendCommand))]
    private bool _isTrendSelected;

    // Any point with a live value can be trended on the spot while connected: BACprobe samples it while the window is open.
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TrendLiveCommand))]
    private bool _canTrendLive;

    [RelayCommand(CanExecute = nameof(CanTrendLive))]
    private void TrendLive()
    {
        if (_svc is null || SelectedObject is null || SelectedDevice is null) return;
        var device = SelectedDevice;
        var key = ToolWindowKey.ForPoint(ToolKind.LiveTrend, DeviceKey.Of(device.Device), SelectedObject.Summary.Id);
        if (BringForward(key)) return; // this point's samples stay; another point gets its own window
        var name = device.ExportName;
        ShowLiveTrend(key, new LiveTrendViewModel(_svc.OpenDevice(device.Device), SelectedObject.Summary, name, device.Instance, PickTrendFile));
    }

    [RelayCommand(CanExecute = nameof(IsTrendSelected))]
    private void ViewTrend()
    {
        if (_svc is null || SelectedObject is null || SelectedDevice is null) return;
        var device = SelectedDevice;
        var key = ToolWindowKey.ForPoint(ToolKind.Trend, DeviceKey.Of(device.Device), SelectedObject.Summary.Id);
        if (BringForward(key)) return; // already read; Refresh in it reads again
        var name = device.ExportName;
        ShowTrend(key, new TrendViewModel(_svc.OpenTrendLogs(device.Device), SelectedObject.Summary.Id, name, device.Instance, PickTrendFile));
    }
    // Quick-copy (right-click a device or point): things a tech pastes into a ticket, a chat or Wireshark.
    private void CopyText(string? text, string what, bool showText = true)
    {
        if (string.IsNullOrEmpty(text))
        {
            Status = $"Nothing to copy for {what}. Likely cause: this device has no IP address (it is behind a router or on MS/TP). Next step: copy the router's address instead.";
            return;
        }
        try
        {
            Clipboard.SetText(text);
            Status = showText ? $"Copied {what}: {text}" : $"Copied {what}.";
        }
        catch (Exception ex)
        {
            Status = $"Could not copy: {ex.Message} Likely cause: another program is holding the clipboard. Next step: try again.";
        }
    }

    [RelayCommand] private void CopyDeviceAddress() => CopyText(SelectedDevice?.Address, "the device address");

    [RelayCommand]
    private void CopyDeviceFilter() =>
        CopyText(SelectedDevice is { } d ? QuickCopy.WiresharkFilterForAddress(d.Address) : null, "a Wireshark filter for the device");

    // The point copies work on every selected point (one per line), or the one selected point as before.
    [RelayCommand]
    private void CopyObjectId() =>
        CopyMany(PointTable.Lines(PickedPoints.Select(o => QuickCopy.ObjectIdText(o.Summary.Id))), PickedPoints.Count, "object ID");

    [RelayCommand]
    private void CopyObjectName()
    {
        if (PickedPoints.Count == 0) Status = NothingPicked;
        else if (PickedPoints.Count == 1) CopyText(SelectedObject?.Summary.Name, "the point name");
        else CopyMany(PointTable.Lines(PickedPoints.Select(o => o.Summary.Name ?? o.Summary.Label)), PickedPoints.Count, "point name");
    }

    [RelayCommand]
    private void CopyObjectValue()
    {
        if (PickedPoints.Count == 0) Status = NothingPicked;
        else if (PickedPoints.Count == 1) CopyText(SelectedObject?.Value, "the value");
        else CopyMany(PointTable.Lines(PickedPoints.Select(o => o.Value)), PickedPoints.Count, "value");
    }

    [RelayCommand]
    private void CopyObjectFilter()
    {
        if (PickedPoints.Count == 0)
        {
            Status = NothingPicked;
            return;
        }
        CopyText(SelectedDevice is { } d && PickedPoints.Count > 0
            ? QuickCopy.WiresharkFilterForObjects(d.Address, PickedPoints.Select(o => ((uint)o.Summary.Id.type, o.Summary.Id.instance))) : null,
            PickedPoints.Count > 1 ? $"a Wireshark filter for the {PickedPoints.Count} points" : "a Wireshark filter for the point",
            showText: PickedPoints.Count == 1); // several points make a filter too long for the status bar
    }


    /// <summary>Set by the window: opens the BBMD check.</summary>
    public Action<ToolWindowKey, BbmdCheckViewModel> ShowBbmdCheck { get; set; } = (_, _) => { };

    // Watch list: points to keep an eye on across devices, saved with the job.
    public WatchList Watch { get; } = new();
    public string WatchButtonText => Watch.Count > 0 ? $"Watch list ({Watch.Count})..." : "Watch list...";

    /// <summary>Set by the window: opens the watch list.</summary>
    public Action<ToolWindowKey, WatchViewModel> ShowWatch { get; set; } = (_, _) => { };

    private bool CanWatchSelected() => SelectedDevice is not null && (SelectedObject is not null || IsMultiSelection);

    /// <summary>
    /// Put the selected point on the watch list (or take it off if it is already there). With several selected: add the ones not on
    /// it yet, or take them all off when every one is on it.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanWatchSelected))]
    private void WatchSelected()
    {
        if (SelectedDevice is { } many && IsMultiSelection)
        {
            WatchMany(many);
            return;
        }
        if (SelectedDevice is not { } d || SelectedObject is not { } o) return;
        var id = o.Summary.Id;
        var label = o.Summary.Name ?? o.Summary.Label;
        if (Watch.Contains(d.Instance, id))
        {
            Watch.Remove(d.Instance, id);
            Status = $"Took {label} off the watch list.";
        }
        else if (Watch.Add(d.Instance, id, label))
            Status = $"Added {label} on device {d.Instance} to the watch list ({Watch.Count} point(s)). Open Watch list... to see them live.";
        else
            Status = $"The watch list is full ({WatchList.MaxEntries} points). Remove some first.";
        WatchChanged();
    }

    [RelayCommand]
    private void OpenWatch()
    {
        // The open window keeps its live session; when points were added or taken off since it read the list, it says so (Refresh).
        var key = ToolWindowKey.ForApp(ToolKind.Watch);
        if (BringForward(key)) return;
        if (IsScanning)
        {
            // The device list is being rebuilt: a window opened now would hold no devices, and stay that way, since a later press
            // brings it forward instead of building a new one.
            Status = "The scan is still finding devices. Next step: open the watch list once the scan has finished.";
            return;
        }
        ShowWatch(key, new WatchViewModel(Watch, _svc, Devices.ToDictionary(r => r.Instance, r => r.Device),
            names: instance => Devices.FirstOrDefault(r => r.Instance == instance)?.Name,
            saved: (device, id) => _pointCache.TryGetValue(device, out var saved) ? saved.Objects.FirstOrDefault(s => s.Id == id) : null,
            new LiveOptions(TimeSpan.FromSeconds(LiveIntervalSeconds), UseCov),
            changed: WatchChanged));
    }

    /// <summary>Set by the window: opens "Check this device".</summary>
    public Action<ToolWindowKey, DeviceCheckViewModel> ShowDeviceCheck { get; set; } = (_, _) => { };

    /// <summary>A live connection to check through (not a saved job). Reads only, so read-only mode does not hide it.</summary>
    public bool CanCheckDevice => _svc is not null;

    /// <summary>A live connection (a scan or an MS/TP join), not a saved job or nothing yet.</summary>
    public bool HasLiveConnection => _svc is not null;

    /// <summary>
    /// "Check this device": is the selected device reachable, how fast does it answer, and if not, why. Ping, Who-Is for its number
    /// and a few timed reads, without a full rescan. Nothing is written.
    /// </summary>
    [RelayCommand]
    private void CheckDevice()
    {
        if (_svc is null)
        {
            var scan = ShortcutTable.KeysFor(ShortcutAction.Scan);
            Status = _openedJob is not null
                ? $"Checking a device needs a live connection. Likely cause: a saved job is open (offline). Next step: Scan ({scan}), then check the device."
                : $"Checking a device needs a live connection, and there is none yet. Next step: Scan ({scan}), then pick the device and check it.";
            return;
        }
        if (_mstpLostText is not null)
        {
            Status = "The MS/TP adapter is gone, so nothing can be checked through it. Next step: plug it back in and join the trunk again.";
            return;
        }
        // One window per device (number and address), one more for "no device picked"; an open one keeps its steps and verdict.
        var key = ToolWindowKey.ForDevice(ToolKind.DeviceCheck, SelectedDevice is { } d ? DeviceKey.Of(d.Device) : null);
        if (BringForward(key)) return;
        ShowDeviceCheck(key, new DeviceCheckViewModel(_svc, SelectedDevice?.Device));
    }

    /// <summary>Set by the window: opens the device comparison.</summary>
    public Action<ToolWindowKey, CompareViewModel> ShowCompare { get; set; } = (_, _) => { };

    /// <summary>Line two devices up point by point to find what is set differently. Reads only.</summary>
    [RelayCommand]
    private void OpenCompare()
    {
        if (Devices.Count < 2)
        {
            Status = "Comparing needs two devices. Scan first (or open a saved job with two or more devices).";
            return;
        }
        // An open compare keeps its pair and results: the device picked in the main window is not pushed over a finished compare.
        var key = ToolWindowKey.ForApp(ToolKind.Compare);
        if (BringForward(key)) return;
        ShowCompare(key, new CompareViewModel(Devices.ToList(), SelectedDevice,
            getPoints: async (row, progress) =>
            {
                if (_svc is null)
                {
                    // Offline (a saved job): use what was saved.
                    if (_pointCache.TryGetValue(row.Instance, out var saved)) return saved.Objects;
                    throw new InvalidOperationException($"{row.Label}'s points were not read when the job was saved.");
                }
                var read = await PointExporter.CollectAsync(_svc.OpenDevice(row.Device), row.Device, progress);
                _pointCache[row.Instance] = read;
                return read.Objects;
            },
            getProps: _svc is null ? null : (row, id) => _svc.OpenDevice(row.Device).ReadAllPropertiesAsync(id)));
    }

    /// <summary>Set by the window: opens the alarm list.</summary>
    public Action<ToolWindowKey, AlarmsViewModel> ShowAlarms { get; set; } = (_, _) => { };

    /// <summary>Set by the window: confirm acknowledging an alarm.</summary>
    public Func<AlarmAckRequest, bool> ConfirmAck { get; set; } = _ => false;

    /// <summary>Every device's active and unacknowledged alarms, read live (a saved job does not hold alarms).</summary>
    [RelayCommand]
    private void OpenAlarms()
    {
        if (_svc is null || Devices.Count == 0)
        {
            Status = "Alarms are read live from the devices. Scan first (a saved job does not store alarms).";
            return;
        }
        // One alarm list: an acknowledgement in it is the only copy, and a second list would read every device again.
        // Brought forward as it is (Refresh reads again).
        var key = ToolWindowKey.ForApp(ToolKind.Alarms);
        if (BringForward(key)) return;
        var alarms = new AlarmsViewModel([.. Devices.Select(d => d.Device)], _svc.CreateAlarmReader(), AcknowledgeAlarmAsync, GoToPointAsync,
            readOnly: () => ReadOnlyMode, live: _writer is null ? null : new AlarmLiveSession(_svc, _writer, r => ConfirmAlarmListen(r)),
            onRead: all => _lastAlarms = new AlarmSnapshot(DateTimeOffset.Now, all)); // for the handover report
        // Acknowledge follows the toolbar's Read-only switch while the window is open, not just the setting it opened with.
        Action follow = alarms.ReadOnlyChanged;
        ReadOnlyModeChanged += follow;
        alarms.Closed += () => ReadOnlyModeChanged -= follow;
        ShowAlarms(key, alarms);
    }

    /// <summary>Set by the window: confirm adding BACprobe to these devices' alarm recipient lists.</summary>
    public Func<IReadOnlyList<AlarmListenRequest>, bool> ConfirmAlarmListen { get; set; } = _ => false;


    /// <summary>Acknowledge one alarm: refused in read-only mode, confirmed in plain English, sent and logged by the writer.</summary>
    private async Task<WriteOutcome> AcknowledgeAlarmAsync(AlarmAckRequest request)
    {
        if (_writer is null)
            return new WriteOutcome(false, "Not connected, so nothing was sent. Next step: Scan again, then Refresh the alarm list.");
        if (ReadOnlyMode)
            return new WriteOutcome(false, "Read-only mode is on, so nothing was sent. Next step: untick Read-only at the top of the main window to acknowledge alarms.");
        if (!ConfirmAck(request)) return new WriteOutcome(false, "Cancelled. Nothing was sent.");
        return await _writer.AcknowledgeAsync(request);
    }

    /// <summary>Set by the window: opens the MS/TP window.</summary>
    public Action<ToolWindowKey, MstpViewModel> ShowMstp { get; set; } = (_, _) => { };

    /// <summary>
    /// The one way into MS/TP: listen to a trunk through a USB-RS485 adapter (receive-only, needs no scan and no IP network); from a
    /// clean live listen the window offers to join as a master, and while joined it shows that and Leave.
    /// </summary>
    [RelayCommand]
    private void OpenMstp()
    {
        // One MS/TP window: a second one could not open the COM port the first is listening on.
        var key = ToolWindowKey.ForApp(ToolKind.Mstp);
        if (BringForward(key)) return;
        ShowMstp(key, new MstpViewModel(this));
    }

    private bool CanCheckBbmd() => SelectedAdapter is not null && BbmdText.Trim().Length > 0;

    /// <summary>Read the BBMD's tables and its peers' and say what looks wrong. Needs no scan first; changes nothing.</summary>
    [RelayCommand(CanExecute = nameof(CanCheckBbmd))]
    private void CheckBbmd()
    {
        if (SelectedAdapter is null) return;
        if (!BbmdTarget.TryParse(BbmdText, BbmdTarget.DefaultTtlSeconds, out var target, out var error))
        {
            Status = error;
            return;
        }
        // One BBMD check: the same BBMD brings it forward; another BBMD (or adapter) is checked in the open window.
        var key = ToolWindowKey.ForApp(ToolKind.BbmdCheck);
        if (FindOpenTool(key) is BbmdCheckViewModel open)
        {
            open.Retarget(SelectedAdapter.Info, target!);
            BringForward(key);
            return;
        }
        ShowBbmdCheck(key, new BbmdCheckViewModel(SelectedAdapter.Info, target!));
    }
}
