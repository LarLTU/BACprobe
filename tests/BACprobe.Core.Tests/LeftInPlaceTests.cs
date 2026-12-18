using System.IO.BACnet;
using BACprobe.Core.Alarms;
using BACprobe.Core.Discovery;
using BACprobe.Core.Writing;

namespace BACprobe.Core.Tests;

/// <summary>What a session leaves on devices survives a crash: saved on every change, restored when a scan finds the device again.</summary>
public sealed class LeftInPlaceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bacprobe-left-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "left-in-place.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static readonly BacnetObjectId Ao1 = new(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, 1);
    private static readonly BacnetObjectId Nc1 = new(BacnetObjectTypes.OBJECT_NOTIFICATION_CLASS, 1);

    private static DiscoveredDevice Device(uint instance, byte mac) => new()
    {
        InstanceId = instance, Address = new BacnetAddress(BacnetAddressTypes.MSTP, 0, [mac]), MaxApdu = 480,
        Segmentation = BacnetSegmentations.SEGMENTATION_NONE, VendorId = 0,
    };

    [Fact]
    public void Saved_overrides_load_back_with_their_recipient()
    {
        var store = new LeftInPlaceStore(FilePath);
        var recipient = new AlarmRecipient(0, [10, 0, 0, 5, 0xD8, 0x48], AlarmRecipient.BacprobeProcessId, Confirmed: false);
        store.Save([
            new TrackedOverride(Device(1001, 5), "AHU-1", Ao1, "Damper", 8, "25", Unconfirmed: true, Password: "secret"),
            new TrackedOverride(Device(1001, 5), "AHU-1", Nc1, "Notification Class 1", TrackedOverride.AlarmRecipientPriority, "10.0.0.5:55368",
                Recipient: recipient),
        ]);

        var left = store.Load();

        Assert.Equal(2, left.Count);
        Assert.Equal((1001u, Ao1, 8, "25", true), (left[0].DeviceInstance, left[0].Point, left[0].Priority, left[0].ValueText, left[0].Unconfirmed));
        Assert.DoesNotContain("secret", File.ReadAllText(FilePath)); // a mute password is never written to disk
        var back = left[1].ToTracked(Device(1001, 5));
        Assert.True(back.Recipient!.SameAs(recipient));
        Assert.Equal("25 at priority 8 (Manual Operator)", left[0].HeldAs);
    }

    [Fact]
    public void Nothing_left_means_no_file()
    {
        var store = new LeftInPlaceStore(FilePath);
        store.Save([new TrackedOverride(Device(1001, 5), "AHU-1", Ao1, "Damper", 8, "25")]);
        Assert.True(File.Exists(FilePath));
        store.Save([]);
        Assert.False(File.Exists(FilePath));
        Assert.Empty(store.Load());
    }

    [Fact]
    public void Pending_entries_from_an_earlier_session_are_kept_until_dealt_with()
    {
        var store = new LeftInPlaceStore(FilePath);
        store.Save([new TrackedOverride(Device(1001, 5), "AHU-1", Ao1, "Damper", 8, "25")]);
        var earlier = store.Load();

        store.Save([new TrackedOverride(Device(2002, 7), "VAV-2", Ao1, "Damper", 8, "40")], earlier);

        Assert.Equal([1001u, 2002u], store.Load().Select(l => l.DeviceInstance).Order());
    }

    [Fact]
    public void A_damaged_file_reads_as_nothing_left()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{ not json");
        Assert.Empty(new LeftInPlaceStore(FilePath).Load());
    }

    [Fact]
    public void Only_the_same_device_number_at_the_same_address_is_matched()
    {
        var store = new LeftInPlaceStore(FilePath);
        store.Save([new TrackedOverride(Device(1001, 5), "AHU-1", Ao1, "Damper", 8, "25")]);
        var left = store.Load();

        var (elsewhere, missing) = LeftInPlaceStore.Match(left, [Device(1001, 9)]); // same number, another address: another controller
        Assert.Empty(elsewhere);
        Assert.Single(missing);

        var here = Device(1001, 5);
        var (found, none) = LeftInPlaceStore.Match(left, [Device(3003, 1), here]);
        Assert.Same(here, Assert.Single(found).Device);
        Assert.Empty(none);
    }

    [Fact]
    public void The_tracker_says_when_it_changes()
    {
        var tracker = new OverrideTracker();
        var changes = 0;
        tracker.Changed += () => changes++;
        tracker.Record(new TrackedOverride(Device(1001, 5), "AHU-1", Ao1, "Damper", 8, "25"));
        tracker.Remove(1001, Ao1, 16); // not there: no change
        tracker.Remove(1001, Ao1, 8);
        tracker.Clear();
        Assert.Equal(3, changes);
    }

    [Fact]
    public void The_start_up_reminder_names_each_item_with_a_cause_and_next_step()
    {
        var store = new LeftInPlaceStore(FilePath);
        store.Save([new TrackedOverride(Device(1001, 5), "AHU-1", Ao1, "Damper", 8, "25")]);

        var p = Prompts.LeftFromEarlierSession(store.Load());

        Assert.Equal("BACprobe closed with 1 override still in place", p.Headline);
        Assert.Contains("25 at priority 8", Assert.Single(p.Facts).Value);
        Assert.Contains("Likely cause", p.Body);
        Assert.Contains("Next step", p.Body);
        Assert.NotNull(p.Warning);
    }

    [Fact]
    public void A_changed_port_alone_still_matches_but_another_ip_does_not()
    {
        var store = new LeftInPlaceStore(FilePath);
        DiscoveredDevice At(string ipPort) => new()
        {
            InstanceId = 7101, Address = new BacnetAddress(BacnetAddressTypes.IP, ipPort), MaxApdu = 1476,
            Segmentation = BacnetSegmentations.SEGMENTATION_BOTH, VendorId = 0,
        };
        store.Save([new TrackedOverride(At("192.168.2.117:54832"), "SIM", Ao1, "Damper", 8, "25")]);
        var left = store.Load();

        Assert.Single(LeftInPlaceStore.Match(left, [At("192.168.2.117:61000")]).Found);
        Assert.Empty(LeftInPlaceStore.Match(left, [At("192.168.2.50:54832")]).Found);
        Assert.DoesNotContain("HeldAs", File.ReadAllText(FilePath));
    }
}
