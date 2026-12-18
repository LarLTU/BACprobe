namespace BACprobe.Core.Discovery;

/// <summary>
/// Which device a row, a point or an override came from: its device number AND where it answered from
/// (<see cref="DiscoveredDevice.AddressText"/>, which for a routed device names its own network and MAC). A scan lists one device per
/// number, but which one can change: when two devices answer with the same number (<c>simulate --dup</c>), a later scan may list the
/// other, and a device can move. By number alone, BACprobe would then act on a different controller than the one it meant.
/// </summary>
public readonly record struct DeviceKey(uint Instance, string Address)
{
    public static DeviceKey Of(DiscoveredDevice device) => new(device.InstanceId, device.AddressText);

    public override string ToString() => $"device {Instance} at {Address}";
}

public static class DeviceLookup
{
    /// <summary>Exactly the device the key names (number and address), or null when it is not in the list.</summary>
    public static T? Find<T>(IEnumerable<T> items, Func<T, DiscoveredDevice> device, DeviceKey key) where T : class =>
        items.FirstOrDefault(i => DeviceKey.Of(device(i)) == key);
}
