using BACprobe.Core.Discovery;
using BACprobe.Core.Mstp;
using CommunityToolkit.Mvvm.Input;

namespace BACprobe.App;

/// <summary>
/// Working through an MS/TP trunk instead of a BACnet/IP adapter. BACprobe joins the trunk as a master (after listening first, see
/// <see cref="MstpConnectViewModel"/>) and from then on everything else in the app (devices, points, live values, writes, export...)
/// runs over that connection exactly as it does over IP.
/// </summary>
public sealed partial class MainViewModel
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

    /// <summary>Set by the window: shows the connect dialog; returns what the tech agreed to join, or null.</summary>
    public Func<MstpConnectViewModel, MstpConnectChoice?> ShowMstpConnect { get; set; } = _ => null;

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
    }

    private bool CanConnectMstp() => !IsScanning && !IsExporting && !IsWriting && !_openingJob;

    private bool CanLeaveMstp() => IsMstpConnected && _mstpLostText is null && !IsScanning && !IsExporting && !IsWriting && !_openingJob;

    /// <summary>Listen to a trunk, then (if it is safe and the tech agrees) join it as a master and find the devices on it.</summary>
    [RelayCommand(CanExecute = nameof(CanConnectMstp))]
    private async Task ConnectMstpAsync()
    {
        if (ShowMstpConnect(new MstpConnectViewModel()) is not { } choice) return;

        // Check the range before asking about overrides: a "leave them" answer must not be spent on a join that then does not happen.
        int low = -1, high = -1;
        if (LowText.Length > 0 || HighText.Length > 0)
        {
            if (!int.TryParse(LowText, out low) || !int.TryParse(HighText, out high) || low < 0 || high < low)
            {
                Status = "Instance range (Scan options) needs two whole numbers, low then high, or leave both empty.";
                return;
            }
        }
        if (choice.Plan.IsExpired(DateTimeOffset.UtcNow))
        {
            Status = choice.Plan.ExpiredText(DateTimeOffset.UtcNow) + " (Tools > Connect to MS/TP trunk.)";
            return;
        }
        if (!await ResolveOverridesAsync()) return; // joining replaces the current connection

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
                })));
            _svc = svc;
            OnPropertyChanged(nameof(CanCheckDevice));
            _writer = AttachWriter(svc.CreateWriter(_log, _overrides, ReadOnlyMode));
            CanUseLive = true;
            BbmdStatus = "";
            _connectionBbmd = null;
            SetMstp(choice);
            await DiscoverMstpAsync(svc, low, high);
        }
        catch (MstpJoinRefusedException ex)
        {
            Status = ex.Message + " (Tools > Connect to MS/TP trunk.)"; // e.g. the override questions took longer than the listen's life
        }
        catch (Exception ex)
        {
            Status = _mstpLostText ?? $"Could not join the trunk: {ex.Message} Likely cause: another program has {choice.Port} open, or the adapter was unplugged. " +
                     "Next step: close the other program and try again.";
        }
        finally
        {
            IsScanning = false;
            ExportAllCommand.NotifyCanExecuteChanged();
        }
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
            Status = _mstpLostText ?? $"Scan failed: {ex.Message} Likely cause: the adapter was unplugged or another program took the port. Next step: Tools > Leave MS/TP trunk, then connect again.";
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
                     "the devices are slaves that need a longer wait, or the instance range excludes them. Next step: press Scan again, and check the trunk with Tools > MS/TP monitor.";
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
