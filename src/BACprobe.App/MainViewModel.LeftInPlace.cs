using BACprobe.Core.Discovery;
using BACprobe.Core.Writing;

namespace BACprobe.App;

// What this session leaves on devices is also kept on disk, so a crash, a kill or Windows shutting down never forgets it:
// the next start says so, and the next scan that finds those devices offers to release them.
public sealed partial class MainViewModel
{
    private readonly LeftInPlaceStore _leftStore = new(LeftInPlaceStore.DefaultPath);

    /// <summary>Left by an earlier session and not found again yet. Replaced, never changed in place (the tracker saves from any thread).</summary>
    private IReadOnlyList<LeftInPlace> _pendingLeft = [];

    /// <summary>Set by the window: tell the tech what an earlier session left; true = remind after the scan, false = forget them.</summary>
    public Func<IReadOnlyList<LeftInPlace>, bool> AskAboutEarlierSession { get; set; } = _ => true;

    /// <summary>Set by the window: a scan found devices an earlier session left overrides on; release, leave, or decide later.</summary>
    public Func<IReadOnlyList<TrackedOverride>, OverrideChoice> AskAboutFoundFromEarlierSession { get; set; } = _ => OverrideChoice.GoBack;

    private void StartKeepingLeftInPlace()
    {
        _pendingLeft = _leftStore.Load();
        _overrides.Changed += SaveLeftInPlace;
    }

    private void SaveLeftInPlace() => _leftStore.Save(_overrides.Active, _pendingLeft);

    /// <summary>Called by the window once it is showing: tell the tech about anything an earlier session left in place.</summary>
    public void CheckEarlierSession()
    {
        if (_pendingLeft.Count == 0) return;
        if (AskAboutEarlierSession(_pendingLeft))
        {
            Status = $"{_pendingLeft.Count} override(s) from an earlier session are waiting. Scan the network they are on to release them.";
            return;
        }
        _pendingLeft = [];
        SaveLeftInPlace();
        Status = "Forgot the overrides from the earlier session. They stay on the devices until someone releases them.";
    }

    /// <summary>After a scan: anything an earlier session left on these devices goes back on the list, and the tech is asked now.</summary>
    private async Task OfferEarlierSessionAsync(IReadOnlyList<DiscoveredDevice> found)
    {
        if (_pendingLeft.Count == 0 || _writer is null) return;
        var (back, still) = LeftInPlaceStore.Match(_pendingLeft, found);
        if (back.Count == 0) return;
        _pendingLeft = still;
        foreach (var o in back) _overrides.Record(o); // saved again with them on the tracker's side
        UpdateOverrideSummary();

        switch (AskAboutFoundFromEarlierSession(back))
        {
            case OverrideChoice.Release:
                var (released, failed) = await _writer.ReleaseAsync(back);
                UpdateOverrideSummary();
                Status = failed == 0
                    ? $"Released {released} override(s) left by an earlier session."
                    : $"Released {released}; {failed} could not be released. Likely cause: the device refused or stopped answering " +
                      "(the write log has the reason). Next step: try again from the point, or when leaving.";
                break;
            case OverrideChoice.Leave:
                foreach (var o in back) _overrides.Remove(o.Device.InstanceId, o.Point, o.Priority);
                UpdateOverrideSummary();
                Status = "Left the earlier session's overrides in place on purpose. BACprobe will not ask about them again.";
                break;
            default:
                Status = "The earlier session's overrides are on the list: release them from the point, or when leaving.";
                break;
        }
    }
}
