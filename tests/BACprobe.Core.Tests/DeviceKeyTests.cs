using System.IO.BACnet;
using BACprobe.Core.Discovery;

namespace BACprobe.Core.Tests;

public class DeviceKeyTests
{
    private static DiscoveredDevice Dev(uint instance, string ip) => new()
    {
        InstanceId = instance, Address = new BacnetAddress(BacnetAddressTypes.IP, ip, 0), MaxApdu = 1476,
        Segmentation = BacnetSegmentations.SEGMENTATION_BOTH, VendorId = 999,
    };

    // Two devices answering with one number (simulate --dup): a scan lists one of them, and a later scan may list the other.
    private static readonly DiscoveredDevice A = Dev(5001, "10.0.0.11:47808");
    private static readonly DiscoveredDevice B = Dev(5001, "10.0.0.12:47808");
    private static readonly DiscoveredDevice C = Dev(5002, "10.0.0.13:47808");

    [Fact]
    public void Key_tells_two_devices_with_one_number_apart()
    {
        Assert.NotEqual(DeviceKey.Of(A), DeviceKey.Of(B));
        Assert.Equal(DeviceKey.Of(A), DeviceKey.Of(Dev(5001, "10.0.0.11:47808"))); // the same device read again
        Assert.Equal("device 5001 at 10.0.0.11:47808", DeviceKey.Of(A).ToString());
    }

    [Fact]
    public void Find_returns_exactly_the_device_the_key_names()
    {
        DiscoveredDevice[] list = [A, B, C];
        Assert.Same(B, DeviceLookup.Find(list, d => d, DeviceKey.Of(B)));
        Assert.Same(A, DeviceLookup.Find(list, d => d, DeviceKey.Of(A)));
        Assert.Null(DeviceLookup.Find(list, d => d, new DeviceKey(5001, "10.0.0.99:47808"))); // never "the other 5001"
        Assert.Null(DeviceLookup.Find(list, d => d, new DeviceKey(9999, "10.0.0.11:47808")));
    }
}
