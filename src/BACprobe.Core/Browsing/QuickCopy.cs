using System.Text.RegularExpressions;

namespace BACprobe.Core.Browsing;

/// <summary>Text a tech pastes into a ticket, a chat or Wireshark. Pure, so it can be tested.</summary>
public static partial class QuickCopy
{
    [GeneratedRegex(@"\b(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)\b")]
    private static partial Regex Ipv4();

    /// <summary>
    /// A Wireshark display filter for traffic with this device. The first IPv4 address in the text is used, which for a
    /// device behind a router is the router's (that is where the packets go). Null when the text holds no IPv4 address.
    /// </summary>
    public static string? WiresharkFilterForAddress(string addressText)
    {
        var m = Ipv4().Match(addressText);
        return m.Success ? $"bacnet && ip.addr == {m.Value}" : null;
    }

    /// <summary>The same filter narrowed to one object: its type number and instance.</summary>
    public static string? WiresharkFilterForObject(string addressText, uint objectType, uint instance) =>
        WiresharkFilterForAddress(addressText) is { } device
            ? $"{device} && bacapp.objectType == {objectType} && bacapp.instance_number == {instance}"
            : null;

    /// <summary>
    /// The same filter for several objects of one device: their (type, instance) pairs OR'd together. One object gives exactly
    /// <see cref="WiresharkFilterForObject"/>; repeats are dropped. Null when the text holds no IPv4 address or no object is given.
    /// </summary>
    public static string? WiresharkFilterForObjects(string addressText, IEnumerable<(uint ObjectType, uint Instance)> objects)
    {
        var list = objects.Distinct().ToList();
        if (list.Count == 0 || WiresharkFilterForAddress(addressText) is not { } device) return null;
        if (list.Count == 1) return WiresharkFilterForObject(addressText, list[0].ObjectType, list[0].Instance);
        var any = string.Join(" || ", list.Select(o => $"(bacapp.objectType == {o.ObjectType} && bacapp.instance_number == {o.Instance})"));
        return $"{device} && ({any})";
    }

    /// <summary>An object as the CLI takes it: "AV:3" (the short type name, a colon, the instance).</summary>
    public static string ObjectIdText(System.IO.BACnet.BacnetObjectId id) => $"{BacnetNames.ObjectTypeShort(id.type)}:{id.instance}";
}
