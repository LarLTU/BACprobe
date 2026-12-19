using BACprobe.Core.Accessibility;
using System.Collections.ObjectModel;
using System.IO.BACnet;
using System.Windows;
using BACprobe.Core.Discovery;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BACprobe.App;

/// <summary>One line of the step list: what is being tried, and what came of it. Updated in place while the check runs.</summary>
public sealed partial class CheckStepRow(int index, string title) : ObservableObject
{
    public int Index { get; } = index;
    [ObservableProperty] private string _title = title;
    [ObservableProperty] private string _detail = "waiting";
    [ObservableProperty] private CheckStepState _state = CheckStepState.Waiting;

    /// <summary>A plain mark for the state: · waiting, … running, ✔ done, – skipped.</summary>
    public string Mark => State switch
    {
        CheckStepState.Running => "…",
        CheckStepState.Done => "✔",
        CheckStepState.Skipped => "–",
        _ => "·",
    };

    /// <summary>"waiting", "running", "done" or "skipped": the words for <see cref="Mark"/>.</summary>
    public string StateWord => State switch
    {
        CheckStepState.Running => "running",
        CheckStepState.Done => "done",
        CheckStepState.Skipped => "skipped",
        _ => "waiting",
    };

    /// <summary>What screen readers say for the step: "Ping 192.168.1.20: done, 3 of 3 replied".</summary>
    // "waiting" is the detail a step starts with: once it runs, it would contradict the state.
    // A detail that starts with the state word ("skipped: MS/TP has no ping") is not said twice.
    public string AccessibleName => AccessibleText.Join($"{AccessibleText.Clean(Title)}: {StateWord}",
        Detail == StateWord || Detail == "waiting" ? null
        : Detail.StartsWith(StateWord + ":", StringComparison.Ordinal) ? Detail[(StateWord.Length + 1)..] : Detail);

    public override string ToString() => AccessibleName;

    partial void OnStateChanged(CheckStepState value)
    {
        OnPropertyChanged(nameof(Mark));
        OnPropertyChanged(nameof(StateWord));
        OnPropertyChanged(nameof(AccessibleName));
    }

    partial void OnTitleChanged(string value) => OnPropertyChanged(nameof(AccessibleName));

    partial void OnDetailChanged(string value) => OnPropertyChanged(nameof(AccessibleName));
}

/// <summary>
/// "Check this device": is one device reachable, how fast does it answer, and if not, why. Ping, Who-Is for its number (sent to it,
/// then broadcast), a few timed reads, then findings with likely cause and next step. Reads only, so it works in read-only mode.
/// Bound to one connection: the main window closes it when the connection is replaced.
/// </summary>
public sealed partial class DeviceCheckViewModel : ObservableObject, IDisposable
{
    private readonly DiscoveryService _svc;
    private readonly DiscoveredDevice? _device;
    private CancellationTokenSource? _cts;
    private DeviceCheckResult? _result;

    /// <param name="device">The device picked in the main window (its exact address, routed ones included), or null to type one in.</param>
    public DeviceCheckViewModel(DiscoveryService svc, DiscoveredDevice? device)
    {
        _svc = svc;
        _device = device;
        _deviceNumber = device?.InstanceId.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        _address = device?.AddressText ?? "";
        IsMstp = svc.IsSharedMedium;
        if (device is not null) _title = TitleFor(device.InstanceId, device.ObjectName);
        ResetSteps();
    }

    public bool IsMstp { get; }

    /// <summary>Raised when a run starts, with the device it checks (number and address): the window is then keyed by that device.</summary>
    public event Action<DeviceKey>? TargetChanged;

    /// <summary>Names the device being checked (the number typed may differ from the one picked), with its name once read.</summary>
    [ObservableProperty] private string _title = "Check device";

    private static string TitleFor(uint instance, string? name) =>
        name is { Length: > 0 } ? $"Check device - {name} ({instance})" : $"Check device - device {instance}";

    public string Description => IsMstp
        ? "Checks one device without a full scan: a Who-Is for its number (sent to it, then to the whole trunk) and a few small reads, " +
          "one at a time to keep the trunk quiet. Nothing is written, so it also works in read-only mode."
        : "Checks one device without a full scan: ping, a Who-Is for its number (sent to it, then broadcast), and a few small timed reads. " +
          "Nothing is written, so it also works in read-only mode.";

    public string AddressLabel => IsMstp ? "MAC" : "Address";

    public string AddressHint => IsMstp
        ? "The device's MAC on this trunk (0-254). Leave empty to find it by broadcast."
        : "IP or IP:port (47808 if no port). Leave empty to find it by broadcast. A device behind a router keeps the address the scan found.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    private string _deviceNumber;

    [ObservableProperty] private string _address;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _status = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(CopyCommand))]
    private bool _isBusy;

    public ObservableCollection<CheckStepRow> Steps { get; } = [];
    public ObservableCollection<FindingRow> Findings { get; } = [];

    public string RunText => _result is null && !IsBusy ? "Run check" : "Run again";

    private void ResetSteps()
    {
        Steps.Clear();
        for (var i = 0; i < DeviceCheckText.StepCount; i++) Steps.Add(new CheckStepRow(i, DeviceCheckText.StepTitle(i)));
        if (IsMstp) { Steps[DeviceCheckText.PingStep].State = CheckStepState.Skipped; Steps[DeviceCheckText.PingStep].Detail = "skipped: MS/TP has no ping"; }
    }

    private bool CanRun() => !IsBusy && DeviceNumber.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(CanRun))]
    public async Task RunAsync()
    {
        if (!uint.TryParse(DeviceNumber.Trim(), out var instance) || instance > 4194302)
        {
            Status = $"'{DeviceNumber.Trim()}' is not a device number. Likely cause: a typo. Next step: type the device instance (0-4194302) as the scan lists it.";
            return;
        }
        // The picked device's own address when it is unchanged (a routed device's network and MAC cannot be typed); otherwise what was typed.
        BacnetAddress? address;
        if (_device is { } d && d.InstanceId == instance && Address.Trim() == d.AddressText) address = d.Address;
        else if (!DeviceCheckTarget.TryParseAddress(Address, IsMstp, out address, out var error))
        {
            Status = $"{error} Next step: correct the address, or clear it to find the device by broadcast.";
            return;
        }

        Title = TitleFor(instance, _device?.InstanceId == instance ? _device.ObjectName : null);
        // Which device this window now checks: a press of Check device for that device brings this window forward, and one for
        // the device it was opened on (when the boxes were retyped) opens a fresh window instead of this other device's verdict.
        TargetChanged?.Invoke(_device is { } picked && ReferenceEquals(address, picked.Address)
            ? DeviceKey.Of(picked)
            : new DeviceKey(instance, address is null ? "" : AddressInfo.Describe(address))); // as a scan writes it ("ip:47808", "5")
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsBusy = true;
        OnPropertyChanged(nameof(RunText));
        _result = null;
        ResetSteps();
        Findings.Clear();
        Summary = "";
        var options = DeviceCheckOptions.For(IsMstp);
        Status = $"Checking device {instance}... ({(IsMstp ? "" : "ping, ")}Who-Is and {options.ReadCount} reads, one at a time)";
        // Progress<T> made here posts each step to this (UI) thread, in order.
        var progress = new Progress<DeviceCheckStep>(step =>
        {
            if (ct.IsCancellationRequested || step.Index >= Steps.Count) return;
            var row = Steps[step.Index];
            row.Title = step.Title;
            row.State = step.State;
            row.Detail = step.Detail;
        });
        try
        {
            var result = await _svc.CreateDeviceChecker().RunAsync(new DeviceCheckTarget(instance, address), options, progress, ct);
            if (ct.IsCancellationRequested) return;
            _result = result;
            Title = TitleFor(instance, result.Facts.Name ?? (_device?.InstanceId == instance ? _device.ObjectName : null));
            // The final words for every step (the live ones can trail behind on the dispatcher).
            foreach (var s in DeviceCheckText.StepLines(result.Facts))
            {
                Steps[s.Index].Title = s.Title;
                Steps[s.Index].State = s.State;
                Steps[s.Index].Detail = s.Detail;
            }
            foreach (var f in result.Findings) Findings.Add(new FindingRow(f));
            Summary = result.Summary;
            Status = $"Checked at {result.CheckedAt:HH:mm:ss}. Nothing was written to the device.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // A step that was under way when it failed would otherwise keep saying it is running.
            foreach (var row in Steps.Where(r => r.State == CheckStepState.Running))
            {
                row.State = CheckStepState.Skipped;
                row.Detail = "stopped: the check could not finish";
            }
            Status = $"The check stopped: {ex.Message}. Likely cause: the connection closed or the adapter went away. " +
                     "Next step: scan again from the main window, then run the check again.";
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                IsBusy = false;
                OnPropertyChanged(nameof(RunText));
            }
        }
    }

    private bool CanCopy() => !IsBusy && _result is not null;

    [RelayCommand(CanExecute = nameof(CanCopy))]
    private void Copy()
    {
        if (_result is null) return;
        try
        {
            Clipboard.SetText(_result.ToText());
            Status = "Copied the check as text: paste it into a ticket, an email or the job notes.";
        }
        catch (Exception ex)
        {
            Status = $"Could not copy: {ex.Message}. Likely cause: another program is holding the clipboard. Next step: try again in a moment.";
        }
    }

    /// <summary>The window closed (or the connection went): stop, and send nothing more.</summary>
    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }
}
