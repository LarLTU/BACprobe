using System.IO.BACnet;
using System.Text.Json;
using System.Text.Json.Serialization;
using BACprobe.Core.Discovery;

namespace BACprobe.Core.Writing;

/// <summary>
/// One thing a session left on a device, as kept on disk: enough to name it to the tech and, once a scan finds the same device
/// again (same device number at the same address), to release it. A mute's password is never saved.
/// </summary>
public sealed record LeftInPlace(
    uint DeviceInstance, string DeviceName, string DeviceAddress,
    int ObjectType, uint ObjectInstance, string ObjectName,
    int Priority, string ValueText, bool Unconfirmed,
    ushort? RecipientNetwork = null, string? RecipientMac = null, uint? RecipientProcessId = null)
{
    [JsonIgnore] public BacnetObjectId Point => new((BacnetObjectTypes)ObjectType, ObjectInstance);

    public static LeftInPlace From(TrackedOverride o) => new(
        o.Device.InstanceId, o.DeviceName, o.Device.AddressText, (int)o.Point.type, o.Point.instance, o.ObjectName,
        o.Priority, o.ValueText, o.Unconfirmed,
        o.Recipient?.Network, o.Recipient is { } r ? Convert.ToHexString(r.Mac) : null, o.Recipient?.ProcessId);

    /// <summary>Back to a tracked override on a device a scan found again.</summary>
    public TrackedOverride ToTracked(DiscoveredDevice device) => new(device, DeviceName, Point, ObjectName, Priority, ValueText, Unconfirmed,
        Recipient: RecipientMac is { } mac
            ? new Alarms.AlarmRecipient(RecipientNetwork ?? 0, Convert.FromHexString(mac), RecipientProcessId ?? Alarms.AlarmRecipient.BacprobeProcessId, Confirmed: false)
            : null);

    /// <summary>The same words the leave prompt uses: "22.5 at priority 8 (Manual Operator)", "out of service"...</summary>
    [JsonIgnore] public string HeldAs => ToTracked(Placeholder).HeldAs;

    private DiscoveredDevice Placeholder => new()
    {
        InstanceId = DeviceInstance, Address = new BacnetAddress(BacnetAddressTypes.None, 0, []), MaxApdu = 0,
        Segmentation = BacnetSegmentations.SEGMENTATION_NONE, VendorId = 0,
    };
}

/// <summary>
/// Keeps the overrides, out-of-service points, mutes and recipient entries this session left in place in a small file, rewritten
/// on every change. A clean exit leaves it empty (released, or left in place on purpose); if BACprobe crashes or is killed, the
/// next start finds the list and offers to give them back. Local only, like the write log.
/// </summary>
public sealed class LeftInPlaceStore(string path)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly Lock _lock = new();

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BACprobe", "left-in-place.json");

    public string FilePath => path;

    /// <summary>
    /// Write the tracker's list (or delete the file when there is nothing). Never throws: the in-memory tracker still has it.
    /// </summary>
    /// <param name="pending">Left by an earlier session and not found again yet: kept in the file until released or forgotten.</param>
    public bool Save(IReadOnlyList<TrackedOverride> active, IReadOnlyList<LeftInPlace>? pending = null)
    {
        lock (_lock)
        {
            try
            {
                var all = active.Select(LeftInPlace.From).Concat(pending ?? []).ToList();
                if (all.Count == 0)
                {
                    File.Delete(path);
                    return true;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(all, Json));
                File.Move(temp, path, overwrite: true); // never leave a half-written file behind
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>What an earlier session left in place; empty when there is nothing (or the file cannot be read).</summary>
    public IReadOnlyList<LeftInPlace> Load()
    {
        lock (_lock)
        {
            try
            {
                return File.Exists(path) ? JsonSerializer.Deserialize<List<LeftInPlace>>(File.ReadAllText(path)) ?? [] : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
        }
    }

    /// <summary>
    /// Match what an earlier session left against the devices a scan just found: same device number at the same address (a device
    /// number at another address is a different controller). A changed UDP port alone still matches, as in the network check: software
    /// devices (and the simulator) get a new port when restarted. Returns the ones that can be released now, and the rest.
    /// </summary>
    public static (IReadOnlyList<TrackedOverride> Found, IReadOnlyList<LeftInPlace> NotFound) Match(
        IReadOnlyList<LeftInPlace> left, IReadOnlyList<DiscoveredDevice> devices)
    {
        var found = new List<TrackedOverride>();
        var notFound = new List<LeftInPlace>();
        foreach (var l in left)
        {
            var host = NetworkCheck.HostOf(l.DeviceAddress);
            if (devices.FirstOrDefault(d => d.InstanceId == l.DeviceInstance && NetworkCheck.HostOf(d.AddressText) == host) is { } device)
                found.Add(l.ToTracked(device));
            else notFound.Add(l);
        }
        return (found, notFound);
    }
}
