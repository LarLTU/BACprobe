using System.IO.BACnet;
using BACprobe.Core.Browsing;
using BACprobe.Core.Discovery;

namespace BACprobe.Core.Tests;

public class ObjectListTests
{
    private static BacnetObjectId Ai(uint i) => new(BacnetObjectTypes.OBJECT_ANALOG_INPUT, i);
    private static BacnetObjectId Av(uint i) => new(BacnetObjectTypes.OBJECT_ANALOG_VALUE, i);

    [Fact]
    public void Repeats_are_dropped_keeping_the_first_place_of_each()
    {
        Assert.Equal([Ai(1), Av(1), Ai(2)], BrowserList([Ai(1), Av(1), Ai(1), Ai(2), Av(1)]));
        Assert.Equal([Ai(1)], BrowserList([Ai(1)]));
        Assert.Empty(BrowserList([]));

        static IReadOnlyList<BacnetObjectId> BrowserList(IReadOnlyList<BacnetObjectId> ids) => DeviceBrowser.WithoutDuplicates(ids);
    }

    [Fact]
    public void The_note_about_repeats_gives_a_cause_and_a_next_step()
    {
        Assert.Null(DeviceBrowser.DuplicatesNote(0));
        var note = DeviceBrowser.DuplicatesNote(2)!;
        Assert.Contains("2 object(s) more than once", note);
        Assert.Contains("Likely cause:", note);
        Assert.Contains("Next step:", note);
    }

    [Fact]
    public async Task An_object_list_with_a_repeat_comes_back_with_each_object_once()
    {
        var wire = new FakeTransport();
        var device = new DiscoveredDevice
        {
            InstanceId = 5001, Address = FakeTransport.Ip("10.0.0.1:47808"), MaxApdu = 1476,
            Segmentation = BacnetSegmentations.SEGMENTATION_BOTH, VendorId = 999,
        };
        BacnetValue Id(BacnetObjectId id) => new(BacnetApplicationTags.BACNET_APPLICATION_TAG_OBJECT_ID, id);
        wire.OnSend = sent =>
        {
            if (sent is { Pdu: BacnetPduTypes.PDU_TYPE_CONFIRMED_SERVICE_REQUEST, Service: (byte)BacnetConfirmedServices.SERVICE_CONFIRMED_READ_PROPERTY })
                _ = Task.Run(() => wire.Deliver(FakeTransport.ReadPropertyAck(sent,
                    [Id(new(BacnetObjectTypes.OBJECT_DEVICE, 5001)), Id(Ai(1)), Id(Ai(2)), Id(Ai(1))]), device.Address));
        };
        using var client = new BacnetClient(wire, 500, 1);
        client.Start();
        var browser = new DeviceBrowser(client, device);

        var ids = await browser.ReadObjectListAsync();
        Assert.Equal([new(BacnetObjectTypes.OBJECT_DEVICE, 5001), Ai(1), Ai(2)], ids);
        Assert.Equal(1, browser.DuplicatesRemoved);
    }
}
