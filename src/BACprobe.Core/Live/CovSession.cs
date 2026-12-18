using System.IO.BACnet;
using BACprobe.Core.Discovery;

namespace BACprobe.Core.Live;

/// <param name="Retryable">Refused only because the device did not answer: worth asking again once it does.</param>
public sealed record CovSubscribeResult(
    IReadOnlyList<BacnetObjectId> Subscribed,
    IReadOnlyDictionary<BacnetObjectId, string> Refused,
    string? DeviceWideReason,
    IReadOnlyList<BacnetObjectId> Retryable);

/// <summary>
/// Change-of-value subscriptions to one device: the device pushes a notification when a point changes, instead of us polling.
/// Subscriptions expire, so they are renewed at half their lifetime. Notifications arrive on library threads.
/// Closing cancels a renewal that is still waiting and lets it finish before the cancellations go out, so a late renewal can
/// never re-subscribe a point after it was cancelled (and no point is reported lost once the session is closed).
/// </summary>
public sealed class CovSession : IDisposable
{
    private readonly BacnetClient _client;
    private readonly DiscoveredDevice _device;
    private readonly uint _lifetimeSeconds;
    private readonly Dictionary<BacnetObjectId, uint> _processByObject = [];
    private readonly Dictionary<uint, BacnetObjectId> _objectByProcess = [];
    // Subscribe requests that were on the wire when their caller gave up: the device may have accepted them, so closing cancels them too.
    private readonly List<KeyValuePair<BacnetObjectId, uint>> _unsure = [];
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _closing = new();
    private readonly TimeSpan _renewEvery;

    // Process-wide, not per session: the device keys a subscription on (subscriber, process id, object), so a new session
    // that reused id 1 would have its subscription deleted by an old session's cancel when the user changes the interval.
    private static uint s_nextProcess;
    private Timer? _renewTimer;
    private bool _disposed;
    private Task? _renewTask; // the renewal pass in progress: a slow pass must not overlap the next one, and closing waits for it

    /// <summary>After this many timeouts in a row the device is treated as not answering, instead of waiting out every point.</summary>
    public const int MaxTimeoutsInARow = 3;

    public const string StoppedAnswering = "the device stopped answering subscriptions";

    /// <param name="renewEvery">How often to renew; default half the lifetime (at least 5 s). For tests.</param>
    public CovSession(BacnetClient client, DiscoveredDevice device, uint lifetimeSeconds = 300, TimeSpan? renewEvery = null)
    {
        _client = client;
        _device = device;
        _lifetimeSeconds = lifetimeSeconds;
        _renewEvery = renewEvery ?? TimeSpan.FromSeconds(Math.Max(5, lifetimeSeconds / 2.0));
        _client.OnCOVNotification += OnNotification;
    }

    /// <summary>Why a subscribe after closing was refused.</summary>
    public const string Closed = "the live view was closed";

    /// <summary>A subscribed point changed. Raised on a background thread.</summary>
    public event Action<BacnetObjectId, IList<BacnetPropertyValue>>? Notified;

    /// <summary>A renewal failed, so this point is no longer being pushed to us and should be polled.</summary>
    public event Action<BacnetObjectId, string>? Lost;

    public IReadOnlyCollection<BacnetObjectId> Subscribed
    {
        get { lock (_lock) return [.. _processByObject.Keys]; }
    }

    /// <summary>
    /// Subscribe to each point (unconfirmed notifications, so a flaky network never leaves the device waiting on acknowledgements).
    /// Stops early if the device refuses for a reason that applies to all points.
    /// </summary>
    public async Task<CovSubscribeResult> SubscribeAsync(IEnumerable<BacnetObjectId> ids, CancellationToken ct = default)
    {
        var ok = new List<BacnetObjectId>();
        var refused = new Dictionary<BacnetObjectId, string>();
        var retryable = new List<BacnetObjectId>();
        string? deviceWide = null;
        var timeouts = 0;

        lock (_lock)
            if (_disposed) deviceWide = Closed;

        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            if (deviceWide is not null)
            {
                refused[id] = deviceWide;
                if (deviceWide == StoppedAnswering) retryable.Add(id);
                continue;
            }

            var process = Interlocked.Increment(ref s_nextProcess);
            // Listed as unsure until the device answers: if the caller gives up or the session closes while the request is on the
            // wire, the device may still have taken it, so closing cancels it too.
            var entry = new KeyValuePair<BacnetObjectId, uint>(id, process);
            lock (_lock) _unsure.Add(entry);
            try
            {
                using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, _closing.Token);
                await _client.SubscribeCOVAsync(_device.Address, id, process, cancel: false, issueConfirmedNotifications: false,
                    lifetime: _lifetimeSeconds, cancellationToken: both.Token);
                lock (_lock)
                {
                    if (_disposed)
                    {
                        deviceWide = Closed; // closed while it was on the wire: it stays unsure, for closing to cancel
                        refused[id] = Closed;
                        continue;
                    }
                    _unsure.Remove(entry);
                    _processByObject[id] = process;
                    _objectByProcess[process] = id;
                }
                ok.Add(id);
                timeouts = 0;
            }
            catch (OperationCanceledException) when (_closing.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                deviceWide = Closed;
                refused[id] = Closed;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                lock (_lock) _unsure.Remove(entry); // refused (or no answer at all): nothing to cancel
                var r = CovRefusal.Explain(ex);
                refused[id] = r.Reason;
                if (CovRefusal.IsTimeout(ex))
                {
                    retryable.Add(id);
                    if (++timeouts >= MaxTimeoutsInARow) deviceWide = StoppedAnswering; // do not wait out every remaining point
                }
                else
                {
                    timeouts = 0;
                    if (r.StopTrying) deviceWide = r.Reason;
                }
            }
        }

        if (ok.Count > 0) ScheduleRenewal();
        return new CovSubscribeResult(ok, refused, deviceWide, retryable);
    }

    private void ScheduleRenewal()
    {
        lock (_lock)
        {
            if (_disposed || _renewTimer is not null) return;
            _renewTimer = new Timer(_ => StartRenewal(), null, _renewEvery, _renewEvery);
        }
    }

    private void StartRenewal()
    {
        lock (_lock)
        {
            if (_disposed || _renewTask is { IsCompleted: false }) return; // closed, or the previous pass is still waiting on a slow device
            _renewTask = Task.Run(() => RenewAllAsync(_closing.Token));
        }
    }

    private async Task RenewAllAsync(CancellationToken closing)
    {
        KeyValuePair<BacnetObjectId, uint>[] active;
        lock (_lock)
        {
            if (_disposed) return;
            active = [.. _processByObject];
        }

        var timeouts = 0;
        string? gaveUp = null;
        foreach (var (id, process) in active)
        {
            if (closing.IsCancellationRequested) return;
            string? reason = gaveUp;
            if (reason is null)
            {
                try
                {
                    await _client.SubscribeCOVAsync(_device.Address, id, process, cancel: false, issueConfirmedNotifications: false,
                        lifetime: _lifetimeSeconds, cancellationToken: closing);
                    timeouts = 0;
                }
                catch (Exception) when (closing.IsCancellationRequested) { return; } // closing: it cancels every subscription itself
                catch (ObjectDisposedException) { return; } // the connection itself was closed
                catch (Exception ex)
                {
                    reason = CovRefusal.Explain(ex).Reason;
                    if (!CovRefusal.IsTimeout(ex)) timeouts = 0;
                    else if (++timeouts >= MaxTimeoutsInARow) gaveUp = StoppedAnswering; // the rest go to polling without waiting
                }
            }
            if (reason is null) continue;

            lock (_lock)
            {
                if (_disposed) return; // closed meanwhile: nothing is lost, the watch is over
                _processByObject.Remove(id);
                _objectByProcess.Remove(process);
            }
            Lost?.Invoke(id, reason);
        }
    }

    private void OnNotification(BacnetClient sender, BacnetAddress adr, byte invokeId, uint subscriberProcess,
        BacnetObjectId initiatingDevice, BacnetObjectId monitored, uint timeRemaining, bool needConfirm,
        ICollection<BacnetPropertyValue> values, BacnetMaxSegments maxSegments)
    {
        // Only notifications from this device, for a subscription we made.
        if (initiatingDevice.type != BacnetObjectTypes.OBJECT_DEVICE || initiatingDevice.instance != _device.InstanceId) return;
        lock (_lock)
        {
            if (!_objectByProcess.TryGetValue(subscriberProcess, out var expected) || expected != monitored) return;
        }

        // A confirmed notification must be acknowledged or the device keeps retrying.
        if (needConfirm)
            sender.SimpleAckResponse(adr, BacnetConfirmedServices.SERVICE_CONFIRMED_COV_NOTIFICATION, invokeId);

        Notified?.Invoke(monitored, [.. values]);
    }

    /// <summary>
    /// Stop renewing and tell the device we are leaving, so it stops sending. A renewal still waiting on the device is cancelled and
    /// allowed to finish first, so it cannot land after the cancellations. Best effort: gives up after a few seconds.
    /// </summary>
    public async Task CloseAsync()
    {
        Task? renewing;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _renewTimer?.Dispose();
            _renewTimer = null;
            renewing = _renewTask;
        }
        _closing.Cancel();
        if (renewing is not null) await Task.WhenAny(renewing, Task.Delay(TimeSpan.FromSeconds(3)));

        KeyValuePair<BacnetObjectId, uint>[] active;
        lock (_lock)
        {
            active = [.. _processByObject, .. _unsure];
            _processByObject.Clear();
            _objectByProcess.Clear();
            _unsure.Clear();
        }
        _client.OnCOVNotification -= OnNotification;

        var cancels = active.Select(async kv =>
        {
            try
            {
                await _client.SubscribeCOVAsync(_device.Address, kv.Key, kv.Value, cancel: true, issueConfirmedNotifications: false, lifetime: 0);
            }
            catch (Exception) { /* the subscription simply expires on its own */ }
        });
        await Task.WhenAny(Task.WhenAll(cancels), Task.Delay(TimeSpan.FromSeconds(3)));
    }

    /// <summary>Stop renewing at once, without telling the device (the subscriptions expire on their own). Prefer <see cref="CloseAsync"/>.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _renewTimer?.Dispose();
            _renewTimer = null;
        }
        _closing.Cancel();
        _client.OnCOVNotification -= OnNotification;
    }
}
