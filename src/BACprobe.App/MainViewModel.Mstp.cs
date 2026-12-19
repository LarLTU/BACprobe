using BACprobe.Core.Discovery;
using BACprobe.Core.Mstp;
using CommunityToolkit.Mvvm.Input;

namespace BACprobe.App;

/// <summary>
/// Working through an MS/TP trunk instead of a BACnet/IP adapter. The MS/TP window (<see cref="MstpViewModel"/>) listens first and,
/// after a typed JOIN, hands its plan here (<see cref="IMstpJoinHost"/>); BACprobe joins the trunk as a master and from then on
/// everything else in the app (devices, points, live values, writes, export...) runs over that connection exactly as it does over IP.
/// The connection lives here, not in the window, so closing the window never drops a join.
/// </summary>
public sealed partial class MainViewModel : IMstpJoinHost
{
    // How long to keep asking for devices: a master only passes the token to a newcomer when it next polls for one.
    private static readonly TimeSpan MstpDiscoveryWait = TimeSpan.FromSeconds(30);

    private MstpConnectChoice? _mstp;
    private object? _mstpLink;     // this join's identity: a late "adapter lost" from a connection already left is ignored
    private string? _mstpLostText; // set when the adapter went while joined, until the dead connection has been dropped

    public bool IsMstpConnected => _mstp is not null;

    /// <summary>Shown in the status bar while joined to a trunk.</summary>
    public string MstpConnectionText => _mstp is { } m ? $"MS/TP {m.Port} · {m.Baud} baud · BACprobe is MAC {m.Plan.Mac}{(_mstpEcho ? " · adapter echo removed" : "")}" : "";

    private bool _mstpEcho; // the adapter echoes what BACprobe sends (handled by MstpSerialGuard); shown so the bench test can see it

    /// <summary>Raised when joined, left, lost, or the connection text changed (the MS/TP window follows it).</summary>
    public event Action? MstpStateChanged;

    event Action? IMstpJoinHost.JoinStateChanged
    {
        add => MstpStateChanged += value;
        remove => MstpStateChanged -= value;
    }

    bool IMstpJoinHost.IsJoined => IsMstpConnected;

    string IMstpJoinHost.JoinedText => _mstp is { } m
        ? $"BACprobe is master MAC {m.Plan.Mac} (Max_Master {m.Plan.MaxMaster}) on {m.Port} at {m.Baud} baud: it answers polls, takes and passes the token, " +
          $"and sends your requests.{(_mstpEcho ? " The adapter echoes what it sends; BACprobe removes the echo." : "")} The devices are in the main window."
        : "";

    string? IMstpJoinHost.LostText => _mstpLostText;

    IAsyncRelayCommand IMstpJoinHost.LeaveCommand => LeaveMstpCommand;

    Task<string> IMstpJoinHost.JoinAsync(MstpConnectChoice choice) => JoinMstpAsync(choice);

    string? IMstpJoinHost.WhyCannotJoinNow()
    {
        if (_mstpLostText is not null)
            return "The adapter was lost and BACprobe is still closing that connection (anything that was using it has to give up first). Nothing was sent. " +
                   "Next step: wait a few seconds, until the MS/TP window says Listening only, then listen again and join.";
        if (IsMstpConnected)
            return "BACprobe is already on an MS/TP trunk. Next step: press Leave the trunk first if you want to join another one.";
        if (!CanConnectMstp())
            return "BACprobe is busy with a scan, an export, a write or opening a job, so it cannot join now. Nothing was sent. " +
                   "Next step: wait for it to finish, then press Join the trunk again.";
        return ScanRangeProblem();
    }

    /// <summary>Null when the Scan options' instance range is empty or valid; otherwise what is wrong, with a next step.</summary>
    private string? ScanRangeProblem() => TryScanRange(out _, out _)
        ? null
        : "The instance range in Scan options needs two whole numbers, low then high, or both boxes empty. Nothing was sent. " +
          "Next step: fix the range (it limits which devices the join looks for), then press Join the trunk again.";

    private bool TryScanRange(out int low, out int high)
    {
        low = high = -1;
        if (LowText.Length == 0 && HighText.Length == 0) return true;
        return int.TryParse(LowText, out low) && int.TryParse(HighText, out high) && low >= 0 && high >= low;
    }

    private void SetMstp(MstpConnectChoice? choice)
    {
        _mstp = choice;
        if (choice is null)
        {
            // Off the trunk (left, lost, a job opened or a new connection): forget this join's state.
            _mstpLink = null;
            _mstpLostText = null;
            _mstpEcho = false;
        }
        OnPropertyChanged(nameof(IsMstpConnected));
        OnPropertyChanged(nameof(MstpConnectionText));
        ScanCommand.NotifyCanExecuteChanged();
        LeaveMstpCommand.NotifyCanExecuteChanged();
        MstpStateChanged?.Invoke();
    }

    private bool CanConnectMstp() => !IsScanning && !IsExporting && !IsWriting && !_openingJob;

    private bool CanLeaveMstp() => IsMstpConnected && _mstpLostText is null && !IsScanning && !IsExporting && !IsWriting && !_openingJob;

    /// <summary>
    /// Join the trunk with a plan the tech agreed to by typing JOIN in the MS/TP window, which has already closed its port. Asks about
    /// this session's overrides (joining replaces the current connection), checks the plan's age once more, joins, and finds the devices.
    /// Returns what happened, for the MS/TP window; the status bar says the same.
    /// </summary>
    private async Task<string> JoinMstpAsync(MstpConnectChoice choice)
    {
        // Checked before the override questions: a "leave them" answer must not be spent on a join that then does not happen.
        if (IsMstpConnected || !CanConnectMstp() || ScanRangeProblem() is not null)
            return Status = ((IMstpJoinHost)this).WhyCannotJoinNow() ?? "Not joining right now. Nothing was sent. Next step: try again.";
        TryScanRange(out var low, out var high);
        if (choice.Plan.IsExpired(DateTimeOffset.UtcNow))
            return Status = choice.Plan.ExpiredText(DateTimeOffset.UtcNow);
        if (!await ResolveOverridesAsync()) // joining replaces the current connection
            return Status = "Not joined: you chose to go back when asked about this session's overrides. Nothing was sent on the trunk. " +
                            "Next step: listen again in the MS/TP window, then join when ready.";
        // The override questions and releases take time, and the main window stays usable meanwhile: a scan, export or job open
        // started then must not have its connection replaced under it.
        if (IsMstpConnected || !CanConnectMstp())
            return Status = ((IMstpJoinHost)this).WhyCannotJoinNow() ?? "Not joining right now. Nothing was sent. Next step: try again.";
        if (choice.Plan.IsExpired(DateTimeOffset.UtcNow))
            return Status = choice.Plan.ExpiredText(DateTimeOffset.UtcNow);

        IsScanning = true;
        BeginNewConnection();
        Status = $"Joining the trunk on {choice.Port} as master MAC {choice.Plan.Mac}...";
        try
        {
            // Opening the port and starting the token state machine can take a moment: keep it off the UI thread.
            var link = _mstpLink = new object();
            var svc = await Task.Run(() => MstpActive.Join(choice.Port, choice.Baud, choice.Plan,
                linkLost: message => UiThread.Post(() => OnMstpLinkLost(link, message)),
                echoNoticed: () => UiThread.Post(() =>
                {
                    if (!ReferenceEquals(_mstpLink, link)) return;
                    _mstpEcho = true;
                    OnPropertyChanged(nameof(MstpConnectionText));
                    MstpStateChanged?.Invoke();
                })));
            _svc = svc;
            OnPropertyChanged(nameof(CanCheckDevice));
            _writer = AttachWriter(svc.CreateWriter(_log, _overrides, ReadOnlyMode));
            CanUseLive = true;
            BbmdStatus = "";
            _connectionBbmd = null;
            SetMstp(choice);
            try { await DiscoverMstpAsync(svc, low, high); }
            catch (Exception ex) when (ex is not MstpJoinRefusedException)
            {
                // Joined: BACprobe IS on the trunk, so this must not say "nothing was sent".
                Status = _mstpLostText ?? $"Joined the trunk on {choice.Port} as master MAC {choice.Plan.Mac}, but finding the devices failed: {ex.Message} " +
                         "Likely cause: the devices did not answer in time, or the adapter is struggling. BACprobe is still on the trunk. " +
                         "Next step: press Scan (F5) to ask again, or Leave the trunk (MS/TP window or Tools > Leave MS/TP trunk) before unplugging the adapter.";
            }
        }
        catch (MstpJoinRefusedException ex)
        {
            Status = ex.Message; // e.g. the override questions took longer than the listen's life
        }
        catch (Exception ex)
        {
            Status = _mstpLostText ?? $"Could not join the trunk: {ex.Message} Likely cause: another program has {choice.Port} open, or the adapter was unplugged. " +
                     "Nothing was sent, and the port has been let go. Next step: close the other program, then listen again in the MS/TP window and join.";
        }
        finally
        {
            IsScanning = false;
            ExportAllCommand.NotifyCanExecuteChanged();
        }
        return Status;
    }

    /// <summary>Scan while joined: ask the same trunk again (no new connection, so nothing about the ring changes).</summary>
    private async Task RescanMstpAsync(int low, int high)
    {
        if (_svc is not { } svc) return;
        IsScanning = true;
        BeginNewConnection(keepConnection: true);
        try { await DiscoverMstpAsync(svc, low, high); }
        catch (Exception ex)
        {
            Status = _mstpLostText ?? $"Scan failed: {ex.Message} Likely cause: the adapter was unplugged or another program took the port. " +
                     "Next step: leave the trunk (MS/TP... or Tools > Leave MS/TP trunk), then listen and join again.";
        }
        finally
        {
            IsScanning = false;
            ExportAllCommand.NotifyCanExecuteChanged();
        }
    }

    private void BeginNewConnection(bool keepConnection = false)
    {
        ClearNetworkCheck();
        _openedJob = null;
        StopLive();
        CanUseLive = keepConnection;
        ConnectionReset?.Invoke();
        ResetBrowsing();
        OfflineBanner = "";
        if (keepConnection) return;
        _svc?.Dispose();
        _svc = null;
        OnPropertyChanged(nameof(CanCheckDevice));
        _writer = null;
        SetMstp(null);
    }

    /// <summary>
    /// The adapter went while joined (unplugged, cable loose): say so, and drop the dead connection. The library's MS/TP thread
    /// has already stopped, so nothing more reaches the trunk.
    /// </summary>
    private void OnMstpLinkLost(object link, string message)
    {
        if (!ReferenceEquals(_mstpLink, link)) return; // a connection that was already left
        _mstpLink = null;
        var left = _overrides.Active.Count;
        _mstpLostText = message + (left > 0
            ? $" The {left} override{(left == 1 ? "" : "s")} this session made {(left == 1 ? "is" : "are")} still on the devices: BACprobe keeps them on its list, " +
              "so connect again and it offers to release them when you leave."
            : "");
        StopLive();
        Status = _mstpLostText;
        LeaveMstpCommand.NotifyCanExecuteChanged();
        MstpStateChanged?.Invoke();
        _ = DropLostMstpAsync();
    }

    private async Task DropLostMstpAsync()
    {
        // A scan, export or write still running on the dead link fails on its own within its timeouts. Let it finish first, so it
        // is logged and does not trip over a disposed connection. (The join itself may still be finishing: that is a scan too.)
        while (IsScanning || IsExporting || IsWriting) await Task.Delay(250);
        if (_mstpLostText is not { } text) return; // SetMstp(null) cleared it: already dropped, left, or a job was opened
        BeginNewConnection();
        Status = text;
    }

    private async Task DiscoverMstpAsync(DiscoveryService svc, int low, int high)
    {
        // The ring needs a moment to hand BACprobe its first token: keep asking until something answers or the wait runs out.
        var started = DateTime.UtcNow;
        IReadOnlyList<DiscoveredDevice> found = [];
        while (found.Count == 0 && DateTime.UtcNow - started < MstpDiscoveryWait && _mstpLostText is null)
        {
            var waited = (int)(DateTime.UtcNow - started).TotalSeconds;
            Status = $"Joined as MAC {_mstp?.Plan.Mac}. Waiting for the token, then asking every device to identify itself ({waited} of {MstpDiscoveryWait.TotalSeconds:0} s)...";
            found = await svc.WhoIsAsync(low, high, TimeSpan.FromSeconds(3));
        }
        if (_mstpLostText is not null) return; // the adapter went: its message stays on screen
        CanUseLive = true;
        if (found.Count == 0)
        {
            Status = "No devices answered on the trunk. Likely cause: BACprobe has not been given the token yet (masters only poll for new nodes now and then), " +
                     "the devices are slaves that need a longer wait, or the instance range excludes them. Next step: press Scan again; " +
                     "to look at the trunk itself, leave it and listen in the MS/TP window.";
            return;
        }
        await ShowFoundDevicesAsync(svc, found, scanWasFiltered: low >= 0);
    }

    /// <summary>Drop off the trunk (after offering to release any overrides this session left) and go back to the adapter list.</summary>
    [RelayCommand(CanExecute = nameof(CanLeaveMstp))]
    private async Task LeaveMstpAsync()
    {
        if (!await ResolveOverridesAsync()) return;
        BeginNewConnection();
        Status = "Left the trunk. The other masters notice within a few seconds and the token ring settles on its own. Pick an adapter to scan BACnet/IP again.";
    }
}
