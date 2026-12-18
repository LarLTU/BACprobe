using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.BACnet;
using System.IO.BACnet.Serialize;
using BACprobe.Core.Discovery;
using BACprobe.Core.Live;

namespace BACprobe.Core.Tests;

/// <summary>Closing a COV session while a renewal is still waiting on the device.</summary>
public class CovCloseTests
{
    private static readonly BacnetObjectId Ai1 = new(BacnetObjectTypes.OBJECT_ANALOG_INPUT, 1);

    private sealed record Subscribe(bool Cancel, uint Process, TimeSpan At);

    /// <summary>A device that accepts the first subscription and every cancellation, but never answers a renewal.</summary>
    private static (FakeTransport Wire, ConcurrentQueue<Subscribe> Log, TaskCompletionSource RenewalSent) SilentOnRenewal()
    {
        var wire = new FakeTransport();
        var log = new ConcurrentQueue<Subscribe>();
        var renewal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = Stopwatch.StartNew();
        var subscribed = 0;
        wire.OnSend = sent =>
        {
            if (sent is not { Pdu: BacnetPduTypes.PDU_TYPE_CONFIRMED_SERVICE_REQUEST, Service: (byte)BacnetConfirmedServices.SERVICE_CONFIRMED_SUBSCRIBE_COV })
                return;
            Services.DecodeSubscribeCOV(sent.Apdu, sent.ServiceOffset, sent.Apdu.Length - sent.ServiceOffset, out var process, out _, out var cancel, out _, out _);
            log.Enqueue(new Subscribe(cancel, process, clock.Elapsed));
            if (cancel || Interlocked.Increment(ref subscribed) == 1)
                _ = Task.Run(() => wire.Deliver(FakeTransport.SimpleAck(BacnetConfirmedServices.SERVICE_CONFIRMED_SUBSCRIBE_COV, sent.InvokeId), sent.To));
            else renewal.TrySetResult(); // a renewal: say nothing, so it is still waiting when the session closes
        };
        return (wire, log, renewal);
    }

    private static DiscoveredDevice Device() => new()
    {
        InstanceId = 5001, Address = FakeTransport.Ip("10.0.0.1:47808"), MaxApdu = 1476,
        Segmentation = BacnetSegmentations.SEGMENTATION_BOTH, VendorId = 999,
    };

    [Fact]
    public async Task A_renewal_in_flight_is_cancelled_and_never_lands_after_the_unsubscribe()
    {
        var (wire, log, renewalSent) = SilentOnRenewal();
        // 1 s per try, 3 tries: left alone, the renewal would be resent twice after the session closes, then reported lost.
        using var client = new BacnetClient(wire, 1000, 3);
        client.Start();
        var session = new CovSession(client, Device(), lifetimeSeconds: 300, renewEvery: TimeSpan.FromMilliseconds(200));
        var lostAfterClose = false;
        var closed = false;
        session.Lost += (_, _) => { if (Volatile.Read(ref closed)) lostAfterClose = true; };

        var result = await session.SubscribeAsync([Ai1]);
        Assert.Equal([Ai1], result.Subscribed);
        await renewalSent.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var closing = Stopwatch.StartNew();
        await session.CloseAsync();
        Volatile.Write(ref closed, true);
        Assert.True(closing.Elapsed < TimeSpan.FromSeconds(2), $"closing waited {closing.Elapsed} for the renewal");

        await Task.Delay(TimeSpan.FromSeconds(3.5)); // longer than the renewal's remaining tries
        var all = log.ToList();
        var cancelAt = Assert.Single(all, s => s.Cancel).At;
        Assert.DoesNotContain(all, s => !s.Cancel && s.At > cancelAt); // nothing re-subscribed the point after it was cancelled
        Assert.False(lostAfterClose);
    }

    [Fact]
    public async Task Subscribing_after_close_sends_nothing()
    {
        var (wire, log, _) = SilentOnRenewal();
        using var client = new BacnetClient(wire, 500, 1);
        client.Start();
        var session = new CovSession(client, Device());
        await session.CloseAsync();

        var result = await session.SubscribeAsync([Ai1]);
        Assert.Empty(result.Subscribed);
        Assert.Equal(CovSession.Closed, result.DeviceWideReason);
        Assert.Empty(log);
    }
}
