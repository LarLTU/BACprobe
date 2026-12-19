using System.Collections.ObjectModel;
using BACprobe.Core.Bbmd;
using BACprobe.Core.Discovery;
using BACprobe.Core.Networking;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BACprobe.App;

/// <summary>
/// The BBMD check: a BBMD's broadcast and foreign device tables, what each listed peer says back, and what looks wrong.
/// Read-only: nothing on the BBMD is changed. Needs no scan first; it uses its own socket on the chosen adapter.
/// </summary>
public sealed partial class BbmdCheckViewModel(AdapterInfo adapter, BbmdTarget target) : ObservableObject
{
    private AdapterInfo _adapter = adapter;
    private BbmdTarget _target = target;
    private (AdapterInfo Adapter, BbmdTarget Target)? _next; // asked for while a check was running
    private bool _closed;

    /// <summary>The window closed: a BBMD queued for after the running check is dropped.</summary>
    public void Close()
    {
        _closed = true;
        _next = null;
    }

    public string Title => $"Check BBMD - {_target}";

    public string Description =>
        $"Reading the tables of BBMD {_target} from {_adapter.Address} ({_adapter.Name}), and the broadcast table of every peer it lists. " +
        "Nothing on the BBMDs is changed.";

    /// <summary>Whether this window already checks this BBMD (address and port) from this adapter address.</summary>
    public bool Checks(AdapterInfo adapter, BbmdTarget target) =>
        _target.Address.Equals(target.Address) && _target.Port == target.Port && _adapter.Address.Equals(adapter.Address);

    /// <summary>
    /// Check BBMD pressed again with another BBMD (or adapter) while this window is open: check that one here instead of opening a
    /// second window. Its results are a one-off reading, not a live session, so nothing is lost that Check again would not redo.
    /// A check that is running is not cut short: the new BBMD is checked as soon as it has finished (the last one asked for wins).
    /// </summary>
    public void Retarget(AdapterInfo adapter, BbmdTarget target)
    {
        if (IsBusy)
        {
            _next = Checks(adapter, target) ? null : (adapter, target);
            Status = _next is null
                ? $"Reading the tables of {_target}..."
                : $"Reading {_target}; {target} is checked next, as soon as that has finished.";
            return;
        }
        if (Checks(adapter, target)) return;
        _adapter = adapter;
        _target = target;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
        _ = CheckAsync();
    }

    public ObservableCollection<FindingRow> Findings { get; } = [];
    public ObservableCollection<BdtRow> BroadcastTable { get; } = [];
    public ObservableCollection<FdtRow> ForeignDevices { get; } = [];

    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _broadcastHeader = "Broadcast distribution table";
    [ObservableProperty] private string _foreignHeader = "Foreign device table";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    private bool _isBusy;

    private bool CanCheck() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    public async Task CheckAsync()
    {
        IsBusy = true;
        Status = $"Reading the tables of {_target}...";
        Findings.Clear();
        BroadcastTable.Clear();
        ForeignDevices.Clear();
        try
        {
            var report = await BbmdChecker.CheckAsync(_target.EndPoint, _adapter);
            foreach (var f in report.Findings.OrderByDescending(f => f.Severity)) Findings.Add(new FindingRow(f));
            foreach (var r in report.BdtRows) BroadcastTable.Add(r);
            foreach (var r in report.FdtRows) ForeignDevices.Add(r);

            BroadcastHeader = report.Bdt.Ok
                ? $"Broadcast distribution table: {report.BdtRows.Count} entr{(report.BdtRows.Count == 1 ? "y" : "ies")}"
                : $"Broadcast distribution table: not read ({Describe(report.Bdt.Status)})";
            ForeignHeader = report.Fdt.Ok
                ? $"Foreign device table: {report.FdtRows.Count} registered"
                : $"Foreign device table: not read ({Describe(report.Fdt.Status)})";
            Status = $"{NetworkCheck.Summarize(report.Findings.Where(f => f.Severity != FindingSeverity.Info).ToList())}. Checked at {DateTime.Now:HH:mm:ss}.";
        }
        catch (Exception ex)
        {
            Status = $"The check failed: {ex.Message}. Likely cause: the adapter's address changed or the network dropped. " +
                     "Next step: click Re-check in the main window, then try again.";
        }
        finally { IsBusy = false; }
        if (_closed) _next = null; // the window closed during the check: nothing more goes on the wire
        if (_next is { } next)
        {
            _next = null;
            Retarget(next.Adapter, next.Target);
        }
    }

    private static string Describe(TableReadStatus s) => s switch
    {
        TableReadStatus.Refused => "the BBMD refused",
        TableReadStatus.NoAnswer => "no answer",
        TableReadStatus.SendFailed => "could not send from this PC",
        _ => "",
    };
}
