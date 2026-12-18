using System.IO.BACnet;
using System.Net;

namespace BACprobe.Core.Bbmd;

/// <summary>The few BVLC operations registration needs, so the state machine can be tested without a network.</summary>
public interface IBvlcLink
{
    /// <summary>Raised for every BVLC-Result message received.</summary>
    event Action<IPEndPoint, BacnetBvlcResults>? ResultReceived;

    /// <summary>Send Register-Foreign-Device. False if the packet could not be sent.</summary>
    bool SendRegister(IPEndPoint bbmd, short ttlSeconds);

    void SendRemoteWhoIs(IPEndPoint bbmd, int low, int high);

    /// <summary>Send Delete-Foreign-Device-Table-Entry for <paramref name="entry"/>. False if the packet could not be sent.</summary>
    bool SendDeleteEntry(IPEndPoint bbmd, IPEndPoint entry);

    /// <summary>The address registrations are sent from, which is the address the BBMD lists; null if it cannot be told (socket closed).</summary>
    IPEndPoint? LocalEndPoint { get; }
}

/// <summary>Adapts the BACnet library's transport and client to <see cref="IBvlcLink"/>.</summary>
public sealed class LibraryBvlcLink : IBvlcLink, IDisposable
{
    private readonly BacnetIpUdpProtocolTransport _transport;
    private readonly BacnetClient _client;

    public LibraryBvlcLink(BacnetIpUdpProtocolTransport transport, BacnetClient client)
    {
        _transport = transport;
        _client = client;
        _transport.Bvlc.MessageReceived += OnMessage;
    }

    public event Action<IPEndPoint, BacnetBvlcResults>? ResultReceived;

    private void OnMessage(IPEndPoint sender, BacnetBvlcFunctions function, BacnetBvlcResults result, object? data)
    {
        if (function == BacnetBvlcFunctions.BVLC_RESULT) ResultReceived?.Invoke(sender, result);
    }

    public bool SendRegister(IPEndPoint bbmd, short ttlSeconds) => _transport.SendRegisterAsForeignDevice(bbmd, ttlSeconds);

    public void SendRemoteWhoIs(IPEndPoint bbmd, int low, int high) =>
        _client.RemoteWhoIs(bbmd.Address.ToString(), bbmd.Port, low, high);

    // The same socket the registration went out on (the library's unicast socket), so the BBMD's answer comes back to our handler.
    public bool SendDeleteEntry(IPEndPoint bbmd, IPEndPoint entry)
    {
        var frame = BvlcTables.DeleteFdtEntryRequest(entry);
        return _transport.Send(frame, frame.Length, bbmd) == frame.Length;
    }

    public IPEndPoint? LocalEndPoint
    {
        get
        {
            try { return _transport.LocalEndPoint; }
            catch (Exception) { return null; } // already closed
        }
    }

    public void Dispose() => _transport.Bvlc.MessageReceived -= OnMessage;
}

public enum BbmdState { NotRegistered, Registering, Registered, Refused, NoAnswer, SendFailed }

/// <summary>What became of taking BACprobe out of the BBMD's foreign device table when the connection closed.</summary>
public enum BbmdUnregisterResult
{
    /// <summary>Never registered: nothing to remove, nothing sent.</summary>
    NotRegistered,
    /// <summary>The BBMD removed the entry.</summary>
    Deleted,
    /// <summary>The BBMD said no (it does not allow deletes, or no longer had the entry). The entry times out by itself.</summary>
    Refused,
    /// <summary>No answer in time. The entry times out by itself.</summary>
    NoAnswer,
    /// <summary>The request could not be sent.</summary>
    NotSent,
}

/// <summary>
/// Registers this PC as a foreign device with a BBMD, reports the outcome in plain English, and renews
/// the registration before the TTL runs out.
/// </summary>
public sealed class ForeignDeviceRegistration : IDisposable
{
    private readonly IBvlcLink _link;
    private readonly Lock _lock = new();
    private TaskCompletionSource<BbmdState>? _pending;
    private TaskCompletionSource<BbmdUnregisterResult>? _pendingDelete;
    private Timer? _renewTimer;
    private bool _disposed;
    private bool _everRegistered;

    public ForeignDeviceRegistration(IBvlcLink link, BbmdTarget target)
    {
        _link = link;
        Target = target;
        RenewEvery = target.RenewInterval;
        _link.ResultReceived += OnResult;
    }

    public BbmdTarget Target { get; }
    public BbmdState State { get; private set; } = BbmdState.NotRegistered;
    public bool IsRegistered => State == BbmdState.Registered;

    /// <summary>Plain-English status, with a likely cause and next step whenever something went wrong.</summary>
    public string Message { get; private set; } = "Not registered.";

    /// <summary>Raised when the state changes after the first attempt, e.g. a renewal that failed.</summary>
    public event Action? Changed;

    /// <summary>How often to renew while registered (half the TTL by default).</summary>
    public TimeSpan RenewEvery { get; set; }

    /// <summary>After a renewal fails, how long to wait before trying again. Retries continue until it works or this is disposed.</summary>
    public TimeSpan RetryEvery { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a renewal waits for the BBMD's answer.</summary>
    public TimeSpan RenewReplyTimeout { get; set; } = TimeSpan.FromSeconds(3);

    public async Task<BbmdState> RegisterAsync(TimeSpan? timeout = null, int attempts = 2, CancellationToken ct = default)
    {
        var wait = timeout ?? TimeSpan.FromSeconds(3);
        Set(BbmdState.Registering, $"Registering with BBMD {Target}...");
        var state = BbmdState.NoAnswer;
        for (var i = 0; i < attempts && state == BbmdState.NoAnswer; i++)
            state = await SendAndWaitAsync(wait, ct);

        Set(state, Describe(state, wait, attempts));
        if (state == BbmdState.Registered)
        {
            lock (_lock) _everRegistered = true;
            ScheduleRenewal(RenewEvery);
        }
        return state;
    }

    /// <summary>
    /// Take this PC out of the BBMD's foreign device table (Delete-Foreign-Device-Table-Entry for the address the registration came
    /// from), stop renewing, and wait up to <paramref name="wait"/> for the answer. Best effort and never throws: a BBMD that refuses
    /// or does not answer drops the entry by itself when its time-to-live runs out. Sent only if a registration ever succeeded.
    /// Without it, every closed connection left an entry behind (each connection's socket has a new port), which forwarded
    /// broadcasts to a dead address until it expired.
    /// </summary>
    public BbmdUnregisterResult Unregister(TimeSpan wait)
    {
        lock (_lock)
        {
            if (_disposed) return BbmdUnregisterResult.NotRegistered;
            _renewTimer?.Dispose();
            _renewTimer = null;
            _disposed = true; // no renewal starts after this
            if (!_everRegistered) return BbmdUnregisterResult.NotRegistered;
        }

        var tcs = new TaskCompletionSource<BbmdUnregisterResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock) _pendingDelete = tcs;
        try
        {
            bool sent = false;
            if (_link.LocalEndPoint is { } me)
            {
                try { sent = _link.SendDeleteEntry(Target.EndPoint, me); }
                catch (Exception) { sent = false; }
            }
            if (!sent)
            {
                Set(BbmdState.NotRegistered, $"Stopped renewing with BBMD {Target}; it drops this PC after the {Target.TtlSeconds}s time-to-live.");
                return BbmdUnregisterResult.NotSent;
            }
            var result = tcs.Task.Wait(wait) ? tcs.Task.Result : BbmdUnregisterResult.NoAnswer;
            Set(BbmdState.NotRegistered, result == BbmdUnregisterResult.Deleted
                ? $"Removed from BBMD {Target}'s foreign device table."
                : $"Stopped renewing with BBMD {Target}; it drops this PC after the {Target.TtlSeconds}s time-to-live.");
            return result;
        }
        finally
        {
            lock (_lock) _pendingDelete = null;
        }
    }

    public void RemoteWhoIs(int low, int high) => _link.SendRemoteWhoIs(Target.EndPoint, low, high);

    private async Task<BbmdState> SendAndWaitAsync(TimeSpan wait, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<BbmdState>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool sent;
        // Sent under the lock, after checking _disposed: Unregister sets _disposed under the same lock before it sends the delete, so
        // a renewal (or its retry) can never put a registration on the wire AFTER the delete, which would re-create the entry.
        lock (_lock)
        {
            if (_disposed) return BbmdState.SendFailed;
            _pending = tcs;
            try { sent = _link.SendRegister(Target.EndPoint, (short)Target.TtlSeconds); }
            catch (Exception) { sent = false; }
            if (!sent) _pending = null;
        }
        if (!sent) return BbmdState.SendFailed;

        try
        {
            var done = await Task.WhenAny(tcs.Task, Task.Delay(wait, ct));
            return done == tcs.Task ? tcs.Task.Result : BbmdState.NoAnswer;
        }
        catch (OperationCanceledException)
        {
            return BbmdState.NoAnswer;
        }
        finally
        {
            lock (_lock) _pending = null;
        }
    }

    private void OnResult(IPEndPoint sender, BacnetBvlcResults result)
    {
        if (!sender.Address.Equals(Target.Address)) return; // a different BBMD/peer, not our answer
        TaskCompletionSource<BbmdState>? pending;
        TaskCompletionSource<BbmdUnregisterResult>? pendingDelete;
        lock (_lock)
        {
            pending = _pending;
            pendingDelete = _pendingDelete;
        }
        switch (result)
        {
            // While a delete is waiting, no new registration is sent (SendAndWaitAsync checks _disposed under the lock), so a success
            // is the delete's (a renewal sent just before it could answer first; its success then counts as the delete's, which only
            // matters for the status text: the BBMD handles the delete after it, so the entry still goes).
            case BacnetBvlcResults.BVLC_RESULT_SUCCESSFUL_COMPLETION when pendingDelete is not null:
                pendingDelete.TrySetResult(BbmdUnregisterResult.Deleted);
                break;
            case BacnetBvlcResults.BVLC_RESULT_SUCCESSFUL_COMPLETION:
                pending?.TrySetResult(BbmdState.Registered);
                break;
            case BacnetBvlcResults.BVLC_RESULT_REGISTER_FOREIGN_DEVICE_NAK:
                pending?.TrySetResult(BbmdState.Refused);
                break;
            case BacnetBvlcResults.BVLC_RESULT_DELETE_FOREIGN_DEVICE_TABLE_ENTRY_NAK:
                pendingDelete?.TrySetResult(BbmdUnregisterResult.Refused);
                break;
        }
    }

    private void ScheduleRenewal(TimeSpan after)
    {
        lock (_lock)
        {
            if (_disposed) return;
            _renewTimer?.Dispose();
            _renewTimer = new Timer(_ => _ = RenewAsync(), null, after, Timeout.InfiniteTimeSpan);
        }
    }

    private async Task RenewAsync()
    {
        if (_disposed) return;
        var wait = RenewReplyTimeout;
        var state = BbmdState.NoAnswer;
        for (var i = 0; i < 2 && state == BbmdState.NoAnswer; i++) state = await SendAndWaitAsync(wait, default);
        if (_disposed) return;

        if (state == BbmdState.Registered)
        {
            // Back after a failed renewal: say so. A routine renewal changes nothing the user can see.
            if (State != BbmdState.Registered)
                Set(state, $"Registration with BBMD {Target} restored. " + Describe(state, wait, 2));
            ScheduleRenewal(RenewEvery);
        }
        else
        {
            // Keep trying: a VPN reconnect or a short network drop should not cost the remote subnets for the rest of the visit.
            Set(state, "Lost the BBMD registration while renewing. " + Describe(state, wait, 2) +
                       $"\n  BACprobe keeps retrying every {RetryEvery.TotalSeconds:0} s.");
            ScheduleRenewal(RetryEvery);
        }
    }

    private string Describe(BbmdState state, TimeSpan wait, int attempts) => state switch
    {
        BbmdState.Registered =>
            $"Registered with BBMD {Target} for {Target.TtlSeconds}s (renews automatically).",
        BbmdState.Refused =>
            $"The BBMD {Target} refused the registration.\n" +
            "  Likely cause: foreign-device registration is switched off on that BBMD, or it only accepts certain addresses.\n" +
            "  Next step:    ask whoever runs the BBMD to allow your PC's IP (or enable foreign devices).",
        BbmdState.NoAnswer =>
            $"The BBMD {Target} did not answer ({attempts} tries, {wait.TotalSeconds:0}s each).\n" +
            $"  Likely cause: wrong IP or port, a firewall or VPN blocking UDP {Target.Port}, or that address is not a BBMD.\n" +
            "  Next step:    confirm the address with the site contact and that your PC can reach it (try ping).",
        BbmdState.SendFailed =>
            $"Could not send to the BBMD {Target}.\n" +
            "  Likely cause: no route to that network from the selected adapter.\n" +
            "  Next step:    check the adapter's gateway setting and that you are connected to the right network or VPN.",
        _ => Message,
    };

    private void Set(BbmdState state, string message)
    {
        State = state;
        Message = message;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _renewTimer?.Dispose();
            _renewTimer = null;
        }
        _link.ResultReceived -= OnResult;
        (_link as IDisposable)?.Dispose();
    }
}
