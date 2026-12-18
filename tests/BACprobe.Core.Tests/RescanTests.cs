using System.IO.BACnet;
using BACprobe.Core.Discovery;

namespace BACprobe.Core.Tests;

/// <summary>One connection scanned twice (an MS/TP trunk stays joined between scans): the second scan shows only what answered it.</summary>
public class RescanTests
{
    private static (DiscoveryService Svc, FakeTransport Wire) Connect(Func<IEnumerable<(uint Device, string From)>> answering)
    {
        var wire = new FakeTransport();
        // The devices answer while the Who-Is is being sent, not from a Task.Run: WhoIsAsync starts the new scan's set before it sends,
        // so the answers land in it, and no answer can arrive after the scan's wait is over. A Task.Run delivery depended on the
        // thread pool starting the task within that wait, which a busy CI runner did not always do.
        wire.OnSend = sent =>
        {
            if (sent is { Pdu: BacnetPduTypes.PDU_TYPE_UNCONFIRMED_SERVICE_REQUEST, Service: (byte)BacnetUnconfirmedServices.SERVICE_UNCONFIRMED_WHO_IS })
                foreach (var (device, from) in answering().ToList())
                    wire.Deliver(FakeTransport.IAm(device), FakeTransport.Ip(from));
        };
        var svc = DiscoveryService.ForTransport(wire);
        svc.Start();
        return (svc, wire);
    }

    [Fact]
    public async Task A_device_that_stopped_answering_is_not_listed_by_the_next_scan()
    {
        List<(uint, string)> on = [(5001, "10.0.0.1:47808"), (5002, "10.0.0.2:47808")];
        var (svc, _) = Connect(() => on);
        using var _ = svc;

        var first = await svc.WhoIsAsync(-1, -1, TimeSpan.FromMilliseconds(300));
        Assert.Equal([5001u, 5002u], first.Select(d => d.InstanceId));

        on = [(5001, "10.0.0.1:47808")]; // 5002 unplugged
        var second = await svc.WhoIsAsync(-1, -1, TimeSpan.FromMilliseconds(300));
        Assert.Equal([5001u], second.Select(d => d.InstanceId));
        Assert.Equal([5001u], svc.Heard.Select(h => h.Instance));
    }

    [Fact]
    public async Task A_device_that_moved_is_listed_at_its_new_address_and_the_old_duplicate_is_gone()
    {
        List<(uint, string)> on = [(5001, "10.0.0.1:47808"), (5001, "10.0.0.9:47808")]; // a duplicate device number
        var (svc, _) = Connect(() => on);
        using var _ = svc;

        await svc.WhoIsAsync(-1, -1, TimeSpan.FromMilliseconds(300));
        Assert.Contains(svc.CheckNetwork(), f => f.Title.Contains("5001"));

        on = [(5001, "10.0.0.7:47808")]; // the tech renumbered one and readdressed the other
        var second = await svc.WhoIsAsync(-1, -1, TimeSpan.FromMilliseconds(300));
        Assert.Equal("10.0.0.7:47808", Assert.Single(second).Address.ToString());
        Assert.DoesNotContain(svc.CheckNetwork(), f => f.Title.Contains("5001"));
    }
}
