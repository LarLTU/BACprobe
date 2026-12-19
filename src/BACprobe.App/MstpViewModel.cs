using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using BACprobe.Core.Discovery;
using BACprobe.Core.Display;
using BACprobe.Core.Mstp;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BACprobe.App;

/// <summary>What the tech agreed to: which trunk to join, and as which master (the plan already checked it is safe).</summary>
public sealed record MstpConnectChoice(string Port, int Baud, MstpJoinPlan Plan);

/// <summary>
/// The MS/TP window's way to the one MS/TP connection, which lives in the main window (so closing this window never drops a join).
/// Joining transmits on the trunk: <see cref="JoinAsync"/> is called only after the tech typed JOIN and the listen has let the port go.
/// </summary>
public interface IMstpJoinHost
{
    /// <summary>BACprobe is a master on a trunk now.</summary>
    bool IsJoined { get; }

    /// <summary>What the joined connection is, in words (port, baud, MAC, Max_Master, echo); empty when not joined.</summary>
    string JoinedText { get; }

    /// <summary>Set while joined if the adapter went away (until the dead connection has been dropped); has cause and next step.</summary>
    string? LostText { get; }

    /// <summary>Null when a join could start now; otherwise why not, with a next step (busy with a scan, a bad scan range...).</summary>
    string? WhyCannotJoinNow();

    /// <summary>Join with this plan (the port is already free). Returns what happened, for the window's status line.</summary>
    Task<string> JoinAsync(MstpConnectChoice choice);

    /// <summary>Leave the trunk (offers to release this session's overrides first).</summary>
    IAsyncRelayCommand LeaveCommand { get; }

    /// <summary>Raised on the UI thread when joined, left, lost or the connection text changed.</summary>
    event Action? JoinStateChanged;
}

/// <summary>What the window is showing, for its title and the coloured strip under the toolbar.</summary>
public enum MstpWindowMode { Listen, Demo, Recording, Joining, Joined, Lost }

/// <summary>
/// The one MS/TP window. It always starts listen-only: it hears a trunk through a USB-RS485 adapter WITHOUT transmitting, and shows who
/// is on it, how healthy it is and what is going by (or a saved capture, or the made-up demo trunk, so it works with no adapter). From a
/// live listen it offers, as a separate step, to join the trunk as a master (see <see cref="MstpJoinOffer"/>); joining happens only after
/// a typed JOIN, and only once this window has closed the port.
/// </summary>
public sealed partial class MstpViewModel : ObservableObject, IDisposable
{
    private const string AutoBaud = "Auto-detect";
    private static readonly string[] BaudNames = [AutoBaud, "9600", "19200", "38400", "57600", "76800", "115200"];

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _joinTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly IMstpJoinHost? _host;
    private MstpMonitor? _monitor;
    private MstpPortCapture? _capture;
    private CancellationTokenSource? _detectCts;
    private string? _recordPath;
    private string _recordingLabel = "";
    private MstpListenState _listen = MstpListenState.Nothing;
    private MstpSnapshot? _lastSnapshot;
    private MstpJoinOffer? _offer;

    /// <param name="host">The main window's MS/TP connection; null where joining is not offered.</param>
    public MstpViewModel(IMstpJoinHost? host = null)
    {
        _host = host;
        _timer.Tick += (_, _) => Refresh();
        _joinTimer.Tick += (_, _) => UpdateJoinOffer(); // counts the listen up to 15 s, and a stopped listen's age
        if (host is not null) host.JoinStateChanged += OnJoinStateChanged;
        RefreshPorts();
        SelectedBaud = BaudNames[0];
        UpdateMode();
        UpdateJoinOffer();
        _joinTimer.Start();
    }

    public ObservableCollection<string> Ports { get; } = [];
    public static IReadOnlyList<string> Bauds => BaudNames;
    public ObservableCollection<MstpNodeRow> Nodes { get; } = [];
    public ObservableCollection<FindingRow> Findings { get; } = [];
    public ObservableCollection<MstpLogLine> LogLines { get; } = [];

    /// <summary>The join check's notes (refusals, cautions, what joining will do), shown under "If you join".</summary>
    public ObservableCollection<FindingRow> JoinNotes { get; } = [];

    /// <summary>Set by the window: Open dialog for a capture file; null if cancelled.</summary>
    public Func<string?> PickOpenPath { get; set; } = () => null;

    /// <summary>Set by the window: Save dialog for a capture file (suggested name in); null if cancelled.</summary>
    public Func<string, string?> PickSavePath { get; set; } = _ => null;

    /// <summary>Raised after the log changed, so the window can scroll to the newest line.</summary>
    public event Action? LogChanged;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private string? _selectedPort;
    [ObservableProperty] private string _selectedBaud = AutoBaud;
    [ObservableProperty] private string _status = "Pick the adapter's COM port and press Start listening. Listening never transmits.";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLatencyWarning))]
    private string _latencyWarning = "";

    public bool HasLatencyWarning => LatencyWarning.Length > 0;
    [ObservableProperty] private string _filterText = "";
    [ObservableProperty] private bool _hideTokenAndPolls;
    [ObservableProperty] private bool _paused;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(OpenRecordingCommand), nameof(LoadDemoCommand), nameof(SaveCaptureCommand))]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isListening;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(OpenRecordingCommand), nameof(LoadDemoCommand), nameof(ExportPcapCommand))]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isDetecting;

    /// <summary>Between JOIN being typed and the connection being up (or refused): the port is changing hands.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(OpenRecordingCommand), nameof(LoadDemoCommand))]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(CanEditMac))]
    private bool _isJoining;

    /// <summary>Port and baud can be changed: not listening, detecting, joining or joined.</summary>
    public bool IsIdle => !IsListening && !IsDetecting && !IsJoining && !IsJoined;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCaptureCommand))]
    private bool _hasCapture;

    // ---- Mode: what the window shows, said in the title and the strip under the toolbar ----

    [ObservableProperty] private MstpWindowMode _mode;
    [ObservableProperty] private string _windowTitle = "MS/TP trunk";
    [ObservableProperty] private string _modeTitle = "";
    [ObservableProperty] private string _modeText = "";
    [ObservableProperty] private Meaning _modeMeaning;

    public bool IsJoined => _host?.IsJoined == true;

    /// <summary>The join bar offers Join (not joined) or Leave (joined).</summary>
    public bool IsNotJoined => !IsJoined;

    // ---- Join ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasJoinVerdict))]
    private string _joinVerdict = "";

    public bool HasJoinVerdict => JoinVerdict.Length > 0;

    [ObservableProperty] private Meaning _joinVerdictMeaning;
    [ObservableProperty] private bool _canJoin;
    [ObservableProperty] private string _macText = "Auto";

    public bool CanEditMac => !IsJoining && !IsJoined;
    public bool HasJoinNotes => JoinNotes.Count > 0;

    /// <summary>Leave the trunk: the main window's command (release overrides first, then drop off).</summary>
    public IAsyncRelayCommand? LeaveCommand => _host?.LeaveCommand;

    partial void OnMacTextChanged(string value) => UpdateJoinOffer();
    partial void OnIsDetectingChanged(bool value) => UpdateJoinOffer();

    // The adapters' latency timers come from the registry: read once, off the UI thread, and again only after Refresh (and fresh at a join).
    private IReadOnlyList<FtdiLatency>? _latencies;

    partial void OnSelectedPortChanged(string? value)
    {
        _ = UpdateLatencyWarningAsync(value);
        ForgetListenForOtherTrunk();
    }

    partial void OnSelectedBaudChanged(string value) => ForgetListenForOtherTrunk();

    /// <summary>
    /// A stopped listen is about the port and baud it was made on: once the tech picks another, Join must not go on offering the old
    /// trunk while the boxes show a different one. What was heard stays on screen; joining needs a new listen.
    /// </summary>
    private void ForgetListenForOtherTrunk()
    {
        if (_listen is not { Kind: MstpListenKind.Live, IsListening: false, Spent: false } old) return;
        if (string.Equals(old.Port, SelectedPort, StringComparison.OrdinalIgnoreCase) && old.Baud.ToString() == SelectedBaud) return;
        _listen = MstpListenState.Nothing;
        UpdateMode();
        UpdateJoinOffer();
    }

    private async Task UpdateLatencyWarningAsync(string? port)
    {
        LatencyWarning = "";
        if (port is null || !OperatingSystem.IsWindows()) return;
        _latencies ??= await Task.Run(() => FtdiLatency.ReadAll());
        if (!string.Equals(SelectedPort, port, StringComparison.Ordinal)) return; // another port was picked while the registry was read
        var bad = _latencies.FirstOrDefault(l => string.Equals(l.PortName, port, StringComparison.OrdinalIgnoreCase) && l.IsTooHigh);
        if (bad is not null) LatencyWarning = bad.Verdict;
        UpdateJoinOffer();
    }

    private int? LatencyFor(string? port) =>
        port is not null && OperatingSystem.IsWindows()
            ? _latencies?.FirstOrDefault(l => string.Equals(l.PortName, port, StringComparison.OrdinalIgnoreCase))?.LatencyMs
            : null;

    [RelayCommand]
    private void RefreshPorts()
    {
        var keep = SelectedPort;
        Ports.Clear();
        foreach (var p in MstpPortCapture.PortNames()) Ports.Add(p);
        SelectedPort = keep is not null && Ports.Contains(keep) ? keep : Ports.FirstOrDefault();
        _latencies = null; // an adapter may have been replugged or its timer changed
        _ = UpdateLatencyWarningAsync(SelectedPort);
        if (Ports.Count == 0)
            Status = "No serial ports found. Plug in the USB-RS485 adapter and install its driver, then press Refresh. You can still open a saved capture or the demo.";
    }

    private bool CanStart() => CanOpenOther() && SelectedPort is not null && !IsJoined;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        var port = SelectedPort!;
        // From here the old listen no longer counts: while the baud is found, the port is in use and Join must not be offered.
        _listen = MstpListenState.Nothing;
        UpdateJoinOffer();
        int baud;
        if (SelectedBaud == AutoBaud)
        {
            IsDetecting = true;
            _detectCts = new CancellationTokenSource();
            try
            {
                Status = $"Finding the trunk's baud rate on {port}: listening about 3 s at each common rate...";
                var progress = new Progress<string>(s => Status = $"Finding the baud rate on {port}. {s}");
                var (picked, trials, explanation) = await Task.Run(() =>
                    MstpPortCapture.DetectBaud(port, 3, s => ((IProgress<string>)progress).Report(s), _detectCts.Token));
                if (picked is null)
                {
                    Status = explanation + " Pick a baud rate yourself to listen anyway.";
                    return;
                }
                baud = picked.Value;
                SelectedBaud = baud.ToString();
                Status = explanation;
            }
            catch (OperationCanceledException) { Status = "Cancelled."; return; }
            catch (IOException ex) { Status = ex.Message; return; }
            finally { IsDetecting = false; }
            // Stop or closing the window during the last trial: that trial ends without looking at the token again, so check here.
            if (_disposed || _detectCts.IsCancellationRequested) { if (!_disposed) Status = "Cancelled."; return; }
            if (IsJoined) return; // joined from another place while detecting (not possible today, but never open a port a join holds)
        }
        else baud = int.Parse(SelectedBaud);

        BeginSession(new MstpMonitor(baud, listenerLatencyMs: LatencyFor(port))); // a slow adapter makes pickup times meaningless
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BACprobe", "mstp");
            Directory.CreateDirectory(dir);
            _recordPath = Path.Combine(dir, $"capture-{DateTime.Now:yyyyMMdd-HHmmss}.bin");
            var capture = _capture = new MstpPortCapture(port, _monitor!, _recordPath);
            capture.Failed += msg =>
            {
                // Recorded here, on the reader's thread: a stop (for a join) may be closing this capture right now and would not see
                // a failure that is still waiting for the UI thread. Posted, never Invoke: the stop waits for this thread to end.
                Volatile.Write(ref _failedCapture, capture);
                UiThread.Post(() =>
                {
                    if (!ReferenceEquals(_capture, capture)) return; // that stop already marked the listen interrupted
                    Status = msg + $" This listen is not used to join.";
                    StopListening(interrupted: true);
                });
            };
            capture.Start();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = ex.Message;
            _capture?.Dispose();
            _capture = null;
            _monitor = null;
            _listen = MstpListenState.Nothing;
            UpdateMode();
            UpdateJoinOffer();
            return;
        }
        _listen = MstpListenState.LiveFrom(port, baud, DateTimeOffset.UtcNow);
        _recent.Restart(_listen.StartedAt);
        IsListening = true;
        HasCapture = true;
        Status = $"Listening on {port} at {baud} baud. Nothing is transmitted.";
        UpdateMode();
        UpdateJoinOffer();
        _timer.Start();
    }

    private bool CanStop() => IsListening || IsDetecting;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop()
    {
        if (IsDetecting) { _detectCts?.Cancel(); return; }
        StopListening();
        Status = "Stopped. What was heard is still shown; save it, join within 2 minutes, or press Start listening to listen again.";
    }

    /// <summary>Close the port (synchronously: when this returns, the port is free) and keep what was heard on screen.</summary>
    private void StopListening(bool interrupted = false)
    {
        _timer.Stop();
        var closing = _capture;
        closing?.Dispose(); // returns once the read loop has ended (or given up waiting) and the port is closed
        _capture = null;
        if (closing is not null && ReferenceEquals(Volatile.Read(ref _failedCapture), closing)) interrupted = true;
        var now = DateTimeOffset.UtcNow;
        if (_listen.IsListening && _monitor is not null)
        {
            var last = _monitor.Snapshot();
            _recent.Add(now, last.Frames, last.Errors);
        }
        _listen = _listen.Stop(now);
        if (interrupted) _listen = _listen with { Interrupted = true };
        IsListening = false;
        Refresh(force: true);
        UpdateMode();
        UpdateJoinOffer();
    }

    // Not while joined either: the Demo or a recording would replace the picture of the trunk BACprobe is transmitting on.
    private bool CanOpenOther() => !IsListening && !IsDetecting && !IsJoining && !IsJoined;

    [RelayCommand(CanExecute = nameof(CanOpenOther))]
    private void OpenRecording()
    {
        if (PickOpenPath() is not { } path) return;
        try
        {
            var baud = SelectedBaud == AutoBaud ? 38400 : int.Parse(SelectedBaud);
            ShowRecording(File.ReadAllBytes(path), baud, Path.GetFileName(path), MstpListenKind.Recording);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Could not read the capture: {ex.Message} Likely cause: the file is in use or was moved. Next step: pick it again.";
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenOther))]
    private void LoadDemo() => ShowRecording(MstpSampleCapture.Build(), 38400, "the made-up demo trunk", MstpListenKind.Demo);

    private void ShowRecording(byte[] bytes, int baud, string label, MstpListenKind kind)
    {
        _recordPath = null;
        _recordingLabel = label;
        BeginSession(MstpMonitor.FromRecording(bytes, baud));
        var now = DateTimeOffset.UtcNow;
        _listen = new MstpListenState(kind, null, baud, now, now);
        HasCapture = false;
        Refresh(force: true);
        UpdateMode();
        UpdateJoinOffer();
        Status = kind == MstpListenKind.Demo
            ? $"Showing the made-up demo trunk ({bytes.Length} bytes at {baud} baud). None of it comes from a real trunk."
            : $"Showing {label} ({bytes.Length} bytes at {baud} baud), recorded earlier.";
    }

    private bool CanSave() => HasCapture && !IsListening && _recordPath is not null && File.Exists(_recordPath);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void SaveCapture()
    {
        if (PickSavePath(Path.GetFileName(_recordPath!)) is not { } dest) return;
        try
        {
            File.Copy(_recordPath!, dest, overwrite: true);
            Status = $"Saved the capture to {dest}. Open it later here, or with: bacprobe mstp-monitor --replay \"{dest}\"";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Could not save: {ex.Message} Likely cause: the folder is read-only or the file is open. Next step: pick another place.";
        }
    }

    /// <summary>Set by the window: Save dialog for a pcap file (suggested name in); null if cancelled.</summary>
    public Func<string, string?> PickPcapPath { get; set; } = _ => null;

    private bool CanExportPcap() => _monitor is not null && !IsDetecting;

    [RelayCommand(CanExecute = nameof(CanExportPcap))]
    private void ExportPcap()
    {
        if (_monitor is null) return;
        if (_monitor.ExportableFrames == 0)
        {
            Status = "No frames to export yet. Likely cause: nothing valid has been heard. Next step: start a listen or open a capture first.";
            return;
        }
        if (PickPcapPath($"mstp-{DateTime.Now:yyyyMMdd-HHmmss}.pcap") is not { } path) return;
        try
        {
            var n = _monitor.ExportPcap(path);
            Status = $"Saved {n} frames to {path}. Open it in Wireshark (it is a BACnet MS/TP capture). Damaged frames are not included.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Could not save: {ex.Message} Likely cause: the folder is read-only or the file is open in Wireshark. Next step: pick another place or close it.";
        }
    }

    private void BeginSession(MstpMonitor monitor)
    {
        _monitor = monitor;
        _lastSnapshot = null;
        ExportPcapCommand.NotifyCanExecuteChanged();
        Nodes.Clear();
        Findings.Clear();
        LogLines.Clear();
        _rebuildLog = true; // a new monitor starts counting its lines again
        Summary = "";
    }

    partial void OnFilterTextChanged(string value) => Refresh(force: true);
    partial void OnHideTokenAndPollsChanged(bool value) => Refresh(force: true);
    partial void OnPausedChanged(bool value) { if (!value) Refresh(force: true); }

    /// <summary>The MAC typed in the filter box, or null for everyone. Anything that is not 0-255 is ignored (shows all).</summary>
    private byte? FilterMac => byte.TryParse(FilterText.Trim(), out var m) ? m : null;

    private void Refresh(bool force = false)
    {
        if (_monitor is null) return;
        var snap = _lastSnapshot = _monitor.Snapshot();
        if (_listen.IsListening) _recent.Add(DateTimeOffset.UtcNow, snap.Frames, snap.Errors); // only while the port is open: later refreshes add no new frames
        Summary = SummaryPrefix + snap.Summary;

        SyncNodes(snap.Nodes);

        var findings = snap.Findings;
        if (Findings.Count != findings.Count || !Findings.Select(f => f.Title).SequenceEqual(findings.Select(f => f.Title)))
        {
            Findings.Clear();
            foreach (var f in findings) Findings.Add(new FindingRow(f));
        }

        if (Paused && !force) return;
        var mac = FilterMac;
        var hide = HideTokenAndPolls;
        var upTo = _monitor.LastSequence; // taken first: anything newer is fetched next tick, nothing is shown twice

        if (force || _rebuildLog || mac != _shownMac || hide != _shownHide)
        {
            // New session, new filter, or un-paused: rebuild from the monitor's recent lines.
            var lines = _monitor.Log(mac, tokenAndPollsToo: !hide, max: MaxShownLines);
            LogLines.Clear();
            foreach (var l in lines) LogLines.Add(l);
            _shownMac = mac;
            _shownHide = hide;
            _rebuildLog = false;
            _lastShown = Math.Max(upTo, lines.Count > 0 ? lines[^1].Sequence : 0);
            LogChanged?.Invoke();
            return;
        }

        // The usual tick: append only what arrived since the last one and trim the front, instead of redrawing every row.
        var fresh = _monitor.LogSince(_lastShown, mac, tokenAndPollsToo: !hide);
        _lastShown = Math.Max(upTo, fresh.Count > 0 ? fresh[^1].Sequence : 0);
        if (fresh.Count == 0) return;
        foreach (var l in fresh) LogLines.Add(l);
        while (LogLines.Count > MaxShownLines) LogLines.RemoveAt(0);
        LogChanged?.Invoke();
    }

    /// <summary>Says in the summary line itself where the numbers come from, so a screenshot of the demo cannot pass for a real trunk.</summary>
    private string SummaryPrefix => _listen.Kind switch
    {
        MstpListenKind.Demo => "DEMO (made-up data): ",
        MstpListenKind.Recording => "Saved capture: ",
        MstpListenKind.Live when IsJoined || _listen.Spent => "Last listen, before joining: ",
        _ => "",
    };

    private const int MaxShownLines = 500;
    private long _lastShown;
    private byte? _shownMac;
    private bool _shownHide, _rebuildLog = true;

    private void SyncNodes(IReadOnlyList<MstpNodeRow> rows)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            if (i >= Nodes.Count) Nodes.Add(rows[i]);
            else if (!Equals(Nodes[i], rows[i])) Nodes[i] = rows[i];
        }
        while (Nodes.Count > rows.Count) Nodes.RemoveAt(Nodes.Count - 1);
    }

    /// <summary>Show only this node's traffic (double-click a node).</summary>
    [RelayCommand]
    private void FilterToNode(MstpNodeRow? row)
    {
        if (row is not null) FilterText = row.Mac.ToString();
    }

    [RelayCommand]
    private void ClearFilter() => FilterText = "";

    // ---- Mode and join ----

    private void OnJoinStateChanged()
    {
        // The join is up (SetMstp ran before discovery): the hand-over is over even though discovery may still be running.
        if (IsJoined) IsJoining = false;
        // The strip shows the adapter-lost text while the dead connection is being dropped; once it has been, the status line keeps it.
        if (_host?.LostText is { Length: > 0 } lost) _lostText = lost;
        else if (!IsJoined && _lostText is { } gone)
        {
            Status = gone;
            _lostText = null;
        }
        OnPropertyChanged(nameof(IsJoined));
        OnPropertyChanged(nameof(IsNotJoined));
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(CanEditMac));
        StartCommand.NotifyCanExecuteChanged();
        OpenRecordingCommand.NotifyCanExecuteChanged();
        LoadDemoCommand.NotifyCanExecuteChanged();
        if (_monitor is not null) Summary = SummaryPrefix + (_lastSnapshot?.Summary ?? "");
        UpdateMode();
        UpdateJoinOffer();
    }

    private void UpdateMode()
    {
        Mode = _host?.IsJoined == true ? (_host.LostText is { Length: > 0 } ? MstpWindowMode.Lost : MstpWindowMode.Joined)
            : IsJoining ? MstpWindowMode.Joining
            : _listen.Kind switch
            {
                MstpListenKind.Demo => MstpWindowMode.Demo,
                MstpListenKind.Recording => MstpWindowMode.Recording,
                _ => MstpWindowMode.Listen,
            };
        (WindowTitle, ModeTitle, ModeText, ModeMeaning) = Mode switch
        {
            MstpWindowMode.Demo => ("MS/TP trunk – DEMO (made-up data)", "DEMO – made-up data.",
                "This is a sample trunk built into BACprobe, with a dead node and some noise. Nothing shown here comes from a real trunk. " +
                "Press Start listening to hear yours.", Meaning.Alarm),
            MstpWindowMode.Recording => ("MS/TP trunk – saved capture", "Saved capture, not live.",
                $"Showing {_recordingLabel}, recorded earlier. Joining needs a live listen on the adapter.", Meaning.Info),
            MstpWindowMode.Joining => ("MS/TP trunk – joining...", "Joining.",
                $"The listen has stopped so the join can use {_listen.Port}. Nothing is transmitted until the connection starts.", Meaning.Alarm),
            MstpWindowMode.Joined => ($"MS/TP trunk – joined (transmitting)", "Joined: BACprobe is transmitting.",
                _host!.JoinedText + " Leave the trunk before unplugging the adapter.", Meaning.Alarm),
            MstpWindowMode.Lost => ("MS/TP trunk – adapter lost", "Adapter lost.", _host!.LostText!, Meaning.Fault),
            _ => (IsListening ? "MS/TP trunk – listening only" : "MS/TP trunk – listen only", "Listening only.",
                "BACprobe sends nothing on the trunk while it listens. Joining is a separate step: Join the trunk, then type JOIN.", Meaning.Ok),
        };
    }

    private void UpdateJoinOffer()
    {
        if (IsJoined)
        {
            _offer = null;
            CanJoin = false;
            JoinVerdict = "";
            SyncJoinNotes([]);
            return;
        }
        var offer = _offer = MstpJoinOffer.Evaluate(_listen, _lastSnapshot, _recent.Latest, MacText, LatencyFor(_listen.Port), DateTimeOffset.UtcNow);
        JoinVerdict = _host is null ? "Joining is not available from here." : offer.Verdict;
        JoinVerdictMeaning = offer.CanJoin ? Meaning.Ok
            : offer.Plan is { CanJoin: false } ? Meaning.Fault
            : offer.Plan is not null ? Meaning.Alarm // safe, but the stopped listen is too old
            : Meaning.None;
        CanJoin = offer.CanJoin && _host is not null && !IsJoining && !IsDetecting;
        SyncJoinNotes(offer.Plan?.Notes ?? []);
    }

    private IReadOnlyList<NetworkFinding> _shownJoinNotes = [];

    private void SyncJoinNotes(IReadOnlyList<NetworkFinding> notes)
    {
        // Whole findings compared: a note's detail (the first-turn poll count, for one) can change while its title stays.
        if (_shownJoinNotes.SequenceEqual(notes)) return;
        _shownJoinNotes = notes;
        JoinNotes.Clear();
        foreach (var n in notes) JoinNotes.Add(new FindingRow(n));
        OnPropertyChanged(nameof(HasJoinNotes));
    }

    private byte? _agreedMac;
    private MstpPortCapture? _failedCapture;
    private bool _disposed;
    private readonly MstpRecentTraffic _recent = new();
    private string? _lostText;

    /// <summary>
    /// Before the JOIN prompt: the plan to show, or null with <see cref="Status"/> saying why not (nothing changes, the listen goes on).
    /// </summary>
    public MstpConnectChoice? PrepareJoin()
    {
        UpdateJoinOffer();
        if (_host is null) return null;
        if (IsDetecting || IsJoining)
        {
            Status = "Not now: the adapter's port is busy (finding the baud rate, or a join is starting). Nothing was sent.";
            return null;
        }
        if (_host.WhyCannotJoinNow() is { } why)
        {
            Status = why;
            return null;
        }
        if (_offer is not { CanJoin: true, Plan: { } plan } || _listen.Port is not { } port)
        {
            Status = _offer?.Verdict ?? "Listen first.";
            return null;
        }
        if (!MstpJoinOffer.TryParseMac(MacText, out _agreedMac, out var macError))
        {
            Status = macError!; // the offer already checked it; kept so the MAC asked for is never a guess
            return null;
        }
        return new MstpConnectChoice(port, _listen.Baud, plan);
    }

    /// <summary>
    /// After the tech typed JOIN for <paramref name="agreed"/>: let the port go, re-check the trunk from everything heard up to that
    /// moment, and join only if that still gives the same join (<see cref="MstpJoinOffer.ConfirmHandover"/>). Never throws: every way
    /// out leaves the port closed and says what happened, with a likely cause and next step.
    /// </summary>
    public async Task HandOverAsync(MstpConnectChoice agreed)
    {
        if (_host is null) return;
        if (IsDetecting || IsJoining || _listen.Kind != MstpListenKind.Live || _listen.Spent || _listen.Interrupted || _listen.Port != agreed.Port || _listen.Baud != agreed.Baud)
        {
            Status = "Not joining: the listen ended or changed while you were confirming. Nothing was sent. Next step: press Start listening, then join again.";
            UpdateJoinOffer();
            return;
        }
        IsJoining = true;
        UpdateMode();
        var port = agreed.Port;
        try
        {
            // 1. Let the port go. StopListening returns once the read loop has ended and the port is closed.
            if (_listen.IsListening) StopListening();
            if (_listen.Interrupted)
            {
                Status = $"Not joining: the adapter stopped answering just as the listen was handed over. Nothing was sent, and {port} is closed. " +
                         "Likely cause: it was unplugged or its cable came loose. Next step: plug it back in, press Refresh, then Start listening again.";
                return;
            }
            _listen = _listen with { Spent = true }; // from here on BACprobe may be on the trunk: this listen says nothing about it any more
            UpdateMode();
            Status = $"Stopped listening to free {port}. Checking the trunk once more before joining...";

            // 2. The final plan, from everything heard, with the latency timer read again (the adapter may have been replugged).
            var latency = await Task.Run(() => OperatingSystem.IsWindows()
                ? FtdiLatency.ReadAll().FirstOrDefault(l => string.Equals(l.PortName, port, StringComparison.OrdinalIgnoreCase))?.LatencyMs
                : null);
            if (_monitor is null) throw new InvalidOperationException("The listen's results are gone.");
            var now = DateTimeOffset.UtcNow;
            var final = MstpJoinPlanner.Plan(_monitor.Snapshot(), agreed.Baud, _agreedMac, latency, _listen.SurveyedAt(now));
            if (MstpJoinOffer.ConfirmHandover(agreed.Plan, final, _recent.Latest, port, now) is { } no)
            {
                Status = no;
                return;
            }

            // 3. Join through the main window, which asks about overrides, checks the plan's age again and opens the port.
            Status = $"Stopped listening to free {port}. Joining as master MAC {final.Mac}...";
            Status = await _host.JoinAsync(agreed with { Plan = final });
        }
        catch (Exception ex)
        {
            Status = $"Not joined: {ex.Message} Likely cause: the adapter or its driver failed while the listen was handing it over. " +
                     $"Next step: check {port} in Device Manager, then press Start listening and try again. The port is closed.";
        }
        finally
        {
            IsJoining = false;
            UpdateMode();
            UpdateJoinOffer();
            StartCommand.NotifyCanExecuteChanged();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _joinTimer.Stop();
        _detectCts?.Cancel();
        _capture?.Dispose();
        _capture = null;
        if (_host is not null) _host.JoinStateChanged -= OnJoinStateChanged;
    }
}
