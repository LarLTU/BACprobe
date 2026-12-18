using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.BACnet;
using System.IO.BACnet.Serialize;
using System.Net;
using System.Net.NetworkInformation;

namespace BACprobe.Core.Discovery;

/// <summary>
/// "Check this device": ping, a Who-Is for exactly its number (sent to it, then broadcast), and a few small timed reads, one after
/// another. Reads and Who-Is only, so it is allowed in read-only mode. Made by <see cref="DiscoveryService.CreateDeviceChecker"/>.
/// </summary>
public sealed class DeviceChecker
{
    private readonly BacnetClient _client;
    private readonly bool _sharedMedium;
    private readonly Bbmd.ForeignDeviceRegistration? _bbmd;

    internal DeviceChecker(BacnetClient client, bool sharedMedium, Bbmd.ForeignDeviceRegistration? bbmd)
    {
        _client = client;
        _sharedMedium = sharedMedium;
        _bbmd = bbmd;
    }

    /// <summary>Ping timeout per try. Kept short: a controller that answers ping does so in milliseconds.</summary>
    public static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The IP to ping for a BACnet address: the device's own, or for a device behind a router the router's (IsRouter). Null when the
    /// address is not BACnet/IP (MS/TP).
    /// </summary>
    public static (IPAddress Ip, bool IsRouter)? PingTargetFor(BacnetAddress? address)
    {
        if (address is not { type: BacnetAddressTypes.IP, adr.Length: >= 4 } a) return null;
        return (new IPAddress(a.adr.AsSpan(0, 4)), AddressInfo.IsRouted(a));
    }

    public async Task<DeviceCheckResult> RunAsync(DeviceCheckTarget target, DeviceCheckOptions options,
        IProgress<DeviceCheckStep>? progress = null, CancellationToken ct = default)
    {
        var n = target.Instance;
        var expected = target.AddressText;
        var facts = new DeviceCheckFacts
        {
            Instance = n, ExpectedAddress = expected, SharedMedium = _sharedMedium,
            Routed = target.Address is { } ta && AddressInfo.IsRouted(ta),
            Broadcast = new(TimeSpan.Zero, []),
        };
        void Report(int step, CheckStepState state, string detail) =>
            progress?.Report(new DeviceCheckStep(step, DeviceCheckText.StepTitle(step, facts), state, detail));

        // 3. (first, when no address is known) Who-Is broadcast, the way a scan asks, and through the BBMD when registered, so a second
        // device on the number shows up too. With no address known it goes first, so ping can use the address that answered.
        var via = _bbmd is { IsRegistered: true } r ? r.Target.ToString() : null;
        facts = facts with { Broadcast = new(TimeSpan.Zero, [], Via: via) };
        async Task BroadcastAsync()
        {
            Report(DeviceCheckText.BroadcastStep, CheckStepState.Running, $"waiting up to {options.BroadcastWait.TotalSeconds:0} s for I-Am...");
            var broadcast = await WhoIsAsync(n, () =>
            {
                _client.WhoIs((int)n, (int)n);
                if (_bbmd is { IsRegistered: true } bbmd) bbmd.RemoteWhoIs((int)n, (int)n);
            }, options.BroadcastWait, options.Grace, via, ct);
            facts = facts with { Broadcast = broadcast };
            Report(DeviceCheckText.BroadcastStep, CheckStepState.Done, DeviceCheckText.WhoIsDetail(broadcast, expected, directed: false));
        }
        if (target.Address is null) await BroadcastAsync();

        // 1. Ping: does the network reach its IP at all?
        var pingAddress = target.Address ?? (facts.Broadcast.Answers.Count > 0 ? AddressHeard(n, facts.Broadcast.Answers[0].Address) : null);
        if (target.Address is null && pingAddress is not null) facts = facts with { Routed = AddressInfo.IsRouted(pingAddress) };
        PingFacts? ping = null;
        if (!_sharedMedium && options.PingCount > 0 && PingTargetFor(pingAddress) is { } pt)
        {
            facts = facts with { Ping = new PingFacts(pt.Ip.ToString(), pt.IsRouter, []) };
            Report(DeviceCheckText.PingStep, CheckStepState.Running, $"sending {options.PingCount} pings...");
            ping = await PingAsync(pt.Ip, pt.IsRouter, options.PingCount, ct);
        }
        facts = facts with { Ping = ping };
        Report(DeviceCheckText.PingStep, ping is null ? CheckStepState.Skipped : CheckStepState.Done, DeviceCheckText.PingDetail(facts));

        // 2. Who-Is sent straight to where it should be.
        WhoIsFacts? directed = null;
        if (target.Address is { } addr)
        {
            Report(DeviceCheckText.DirectedStep, CheckStepState.Running, $"waiting up to {options.DirectedWait.TotalSeconds:0} s for an I-Am...");
            directed = await WhoIsAsync(n, () => SendDirectedWhoIs(addr, n), options.DirectedWait, options.Grace, null, ct);
        }
        facts = facts with { Directed = directed };
        Report(DeviceCheckText.DirectedStep, directed is null ? CheckStepState.Skipped : CheckStepState.Done,
            DeviceCheckText.WhoIsDetail(directed, expected, directed: true));

        if (target.Address is not null) await BroadcastAsync();

        // 4. Timed reads, one at a time (a trunk is shared; parallel requests would only queue behind the token and skew the times).
        var readAt = DeviceCheckVerdict.ReadTarget(expected, facts.HeardFrom);
        var readAddress = readAt is null ? null : readAt == expected ? target.Address : AddressHeard(n, readAt);
        facts = facts with { ReadAddress = readAddress is null ? null : readAt };
        // Routed or not is decided by where the reads go: a router's own IP typed for a device behind it (only the I-Am shows it is routed;
        // then ping reached the router), or a device that used to sit behind a router and now answers directly.
        if (readAddress is not null)
        {
            facts = facts with { Routed = AddressInfo.IsRouted(readAddress) };
            if (facts.Routed && facts.Ping is { IsRouter: false } p && PingTargetFor(readAddress) is { } router && router.Ip.ToString() == p.Target)
                facts = facts with { Ping = p with { IsRouter = true } };
        }
        if (readAddress is null)
            Report(DeviceCheckText.ReadStep, CheckStepState.Skipped, DeviceCheckText.ReadDetail(facts));
        else
        {
            var oid = new BacnetObjectId(BacnetObjectTypes.OBJECT_DEVICE, n);
            var tries = new List<ReadTry>();
            string? name = null;
            var inARow = 0;
            var stopped = false;
            for (var i = 0; i < options.ReadCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                Report(DeviceCheckText.ReadStep, CheckStepState.Running, $"read {i + 1} of {options.ReadCount}...");
                var (attempt, value) = await TimedReadAsync(readAddress, oid, BacnetPropertyIds.PROP_OBJECT_NAME, ct);
                tries.Add(attempt);
                if (value?.Value is string s) name ??= s;
                inARow = attempt.Outcome == ReadOutcome.Timeout ? inARow + 1 : 0;
                if (inARow >= BacnetFailure.MaxTimeoutsInARow && i < options.ReadCount - 1) { stopped = true; break; }
            }
            BacnetDeviceStatus? status = null;
            if (tries.Any(t => t.Outcome == ReadOutcome.Answered))
            {
                var (attempt, value) = await TimedReadAsync(readAddress, oid, BacnetPropertyIds.PROP_SYSTEM_STATUS, ct);
                if (attempt.Outcome == ReadOutcome.Answered && value?.Value is { } v)
                    try { status = (BacnetDeviceStatus)Convert.ToUInt32(v, System.Globalization.CultureInfo.InvariantCulture); }
                    catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) { }
            }
            facts = facts with { Reads = tries, ReadsStoppedEarly = stopped, Name = name, SystemStatus = status };
            Report(DeviceCheckText.ReadStep, CheckStepState.Done, DeviceCheckText.ReadDetail(facts));
        }

        return DeviceCheckVerdict.Judge(facts);
    }

    private static async Task<PingFacts> PingAsync(IPAddress ip, bool isRouter, int count, CancellationToken ct)
    {
        var replies = new List<TimeSpan?>();
        string? error = null;
        using var pinger = new Ping();
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var reply = await pinger.SendPingAsync(ip, PingTimeout, null, null, ct);
                replies.Add(reply.Status == IPStatus.Success ? TimeSpan.FromMilliseconds(reply.RoundtripTime) : null);
            }
            catch (PingException ex)
            {
                // No route, no network, or ICMP not allowed on this PC: say why, once, and stop trying.
                error = (ex.InnerException ?? ex).Message;
                replies.Add(null);
                break;
            }
        }
        return new PingFacts(ip.ToString(), isRouter, replies, error);
    }

    // The I-Ams heard while a Who-Is of this check is out, keyed by address: kept so the reads can use exactly the address heard.
    private readonly ConcurrentDictionary<string, BacnetAddress> _heardAddresses = new();

    private BacnetAddress? AddressHeard(uint n, string text) => _heardAddresses.TryGetValue($"{n}|{text}", out var a) ? a : null;

    /// <summary>
    /// Send one Who-Is and collect the I-Ams for this number: up to <paramref name="wait"/>, but only <paramref name="grace"/> more after
    /// the first one (long enough for a second device on the same number to answer too).
    /// </summary>
    private async Task<WhoIsFacts> WhoIsAsync(uint n, Action send, TimeSpan wait, TimeSpan grace, string? via, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); // the window closed: send nothing more
        var answers = new ConcurrentDictionary<string, IAmHeard>(StringComparer.Ordinal);
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new Stopwatch();
        void OnIam(BacnetClient sender, BacnetAddress adr, uint deviceId, uint maxApdu, BacnetSegmentations seg, ushort vendorId)
        {
            if (deviceId != n || !clock.IsRunning) return;
            var text = AddressInfo.Describe(adr);
            _heardAddresses[$"{n}|{text}"] = adr;
            answers.TryAdd(text, new IAmHeard(text, clock.Elapsed));
            first.TrySetResult();
        }

        _client.OnIam += OnIam;
        try
        {
            clock.Start();
            try { send(); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new WhoIsFacts(TimeSpan.Zero, [], ex.Message, via);
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var waitTask = Task.Delay(wait, timeout.Token);
            if (await Task.WhenAny(first.Task, waitTask) == first.Task)
            {
                var left = wait - clock.Elapsed;
                if (left > TimeSpan.Zero) await Task.Delay(left < grace ? left : grace, ct);
                timeout.Cancel();
            }
            else ct.ThrowIfCancellationRequested();
            return new WhoIsFacts(wait, [.. answers.Values.OrderBy(a => a.After)], null, via);
        }
        finally
        {
            clock.Stop();
            _client.OnIam -= OnIam;
        }
    }

    /// <summary>
    /// A Who-Is for one number, sent to one address. Encoded here because the library's <c>WhoIs(receiver)</c> puts no network number in
    /// front: for a device behind a router it would reach only the router. The NPDU carries the device's own network and MAC, as reads do.
    /// </summary>
    private void SendDirectedWhoIs(BacnetAddress to, uint n)
    {
        var transport = _client.Transport;
        var buffer = _client.GetEncodeBuffer(transport.HeaderLength);
        NPDU.Encode(buffer, BacnetNpduControls.PriorityNormalMessage, to.RoutedSource, to.RoutedDestination);
        APDU.EncodeUnconfirmedServiceRequest(buffer, BacnetPduTypes.PDU_TYPE_UNCONFIRMED_SERVICE_REQUEST, BacnetUnconfirmedServices.SERVICE_UNCONFIRMED_WHO_IS);
        Services.EncodeWhoIsBroadcast(buffer, (int)n, (int)n);
        transport.Send(buffer.buffer, transport.HeaderLength, buffer.offset - transport.HeaderLength, to, false, 0);
    }

    private async Task<(ReadTry, BacnetValue?)> TimedReadAsync(BacnetAddress address, BacnetObjectId oid, BacnetPropertyIds prop, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var clock = Stopwatch.StartNew();
        try
        {
            var values = await _client.ReadPropertyAsync(address, oid, prop, cancellationToken: ct);
            clock.Stop();
            var v = values.FirstOrDefault();
            return v.Tag == BacnetApplicationTags.BACNET_APPLICATION_TAG_ERROR
                ? (new ReadTry(ReadOutcome.Refused, clock.Elapsed, v.Value?.ToString()), null)
                : (new ReadTry(ReadOutcome.Answered, clock.Elapsed), v);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            clock.Stop();
            return (ReadTry.Failed(ex, clock.Elapsed), null);
        }
    }
}
