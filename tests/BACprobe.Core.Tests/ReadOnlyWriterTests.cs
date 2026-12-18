using System.IO.BACnet;
using BACprobe.Core.Discovery;
using BACprobe.Core.Writing;

namespace BACprobe.Core.Tests;

/// <summary>Read-only mode is enforced by the writer itself, so no caller can write around a hidden button.</summary>
public class ReadOnlyWriterTests
{
    private static readonly BacnetObjectId Ao1 = new(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, 1);

    private static DiscoveredDevice Device() => new()
    {
        InstanceId = 1001, Address = new BacnetAddress(BacnetAddressTypes.MSTP, 0, [1]), MaxApdu = 480,
        Segmentation = BacnetSegmentations.SEGMENTATION_NONE, VendorId = 0,
    };

    private static (DeviceWriter Writer, WriteLog Log, OverrideTracker Tracker, IDisposable Cleanup) Make()
    {
        var (wire, _) = LoopbackSerial.Pair();
        var transport = new BacnetMstpProtocolTransport(wire, 5, 127, 1); // never started: a blocked write must not need the network
        var client = new BacnetClient(transport, 100, 0);
        var log = new WriteLog();
        var tracker = new OverrideTracker();
        return (new DeviceWriter(client, log, tracker) { ReadOnly = true }, log, tracker, client);
    }

    [Fact]
    public async Task A_write_is_refused_with_cause_and_next_step_and_leaves_a_log_line()
    {
        var (writer, log, tracker, cleanup) = Make();
        using var _ = cleanup;
        var request = new WriteRequest(Device(), "AHU-1", Ao1, "Damper", new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_REAL, 25f), "25", 8);

        var outcome = await writer.ExecuteAsync(request);

        Assert.False(outcome.Success);
        Assert.Contains("Read-only", outcome.Message);
        Assert.Contains("Likely cause", outcome.Message);
        Assert.Contains("Next step", outcome.Message);
        Assert.Empty(tracker.Active); // nothing was left in place
        var entry = Assert.Single(log.Entries);
        Assert.False(entry.Success);
        Assert.Contains("read-only", entry.Result);
    }

    [Fact]
    public async Task Taking_a_point_out_of_service_is_refused_too()
    {
        var (writer, log, tracker, cleanup) = Make();
        using var _ = cleanup;
        var outcome = await writer.SetOutOfServiceAsync(new OutOfServiceRequest(Device(), "AHU-1", Ao1, "Damper", TurnOn: true));

        Assert.False(outcome.Success);
        Assert.Empty(tracker.Active);
        Assert.Contains("read-only", Assert.Single(log.Entries).Result);
    }

    [Fact]
    public async Task Restarting_muting_and_setting_the_clock_are_refused_too()
    {
        var (writer, log, tracker, cleanup) = Make();
        using var _ = cleanup;
        foreach (var kind in new[] { DeviceActionKind.WarmStart, DeviceActionKind.Mute, DeviceActionKind.SyncTime })
        {
            var outcome = await writer.RunDeviceActionAsync(new DeviceActionRequest(Device(), "AHU-1", kind, 10));
            Assert.False(outcome.Success);
            Assert.Contains("Read-only", outcome.Message);
        }
        Assert.Empty(tracker.Active);
        Assert.All(log.Entries, e => Assert.Contains("read-only", e.Result));
    }

    [Fact]
    public async Task Changing_a_setting_is_refused_too()
    {
        var (writer, log, _, cleanup) = Make();
        using var _ = cleanup;
        var outcome = await writer.WritePropertyAsync(new PropertyWriteRequest(Device(), "AHU-1", Ao1, "Damper", BacnetPropertyIds.PROP_DESCRIPTION,
            new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_CHARACTER_STRING, "x"), "x", "Supply damper"));
        Assert.False(outcome.Success);
        Assert.Contains("read-only", Assert.Single(log.Entries).Result);
    }

    [Fact]
    public async Task Acknowledging_an_alarm_is_refused_too()
    {
        var (writer, log, _, cleanup) = Make();
        using var _ = cleanup;
        var e = new Alarms.ActiveEvent
        {
            Device = Device(), Point = Ao1, State = BacnetEventStates.EVENT_STATE_HIGH_LIMIT, Acked = [false, true, true],
            TimeStamps = [new BacnetGenericTime(new DateTime(2026, 10, 5, 14, 2, 11), BacnetTimestampTags.TIME_STAMP_DATETIME),
                Alarms.EventText.Never, Alarms.EventText.Never],
        };

        var outcome = await writer.AcknowledgeAsync(new Alarms.AlarmAckRequest(e, "AHU-1", "BACprobe (test)"));

        Assert.False(outcome.Success);
        Assert.Contains("Next step", outcome.Message);
        var entry = Assert.Single(log.Entries);
        Assert.Contains("acknowledge", entry.Action);
        Assert.Contains("read-only", entry.Result);
    }

    [Fact]
    public async Task Releasing_a_priority_this_session_did_not_write_is_refused()
    {
        var (writer, log, tracker, cleanup) = Make();
        using var _ = cleanup;
        var release = new WriteRequest(Device(), "AHU-1", Ao1, "Damper", null, "release", 16, NotMine: true);

        var outcome = await writer.ExecuteAsync(release);

        Assert.False(outcome.Success);
        Assert.Contains("did not leave that in place", outcome.Message);
        Assert.Contains("Next step", outcome.Message);
        Assert.Contains("not this session's", Assert.Single(log.Entries).Result);
        Assert.Empty(tracker.Active);
    }

    [Fact]
    public async Task Releasing_an_untracked_priority_is_refused_even_if_the_caller_says_it_is_mine()
    {
        var (writer, _, tracker, cleanup) = Make();
        using var _ = cleanup;
        tracker.Record(new TrackedOverride(Device(), "AHU-1", Ao1, "Damper", 8, "25"));
        var outcome = await writer.ExecuteAsync(new WriteRequest(Device(), "AHU-1", Ao1, "Damper", null, "release", 16));
        Assert.False(outcome.Success);
        Assert.Contains("Read-only", outcome.Message);
        Assert.Single(tracker.Active); // the priority-8 override is still tracked
    }

    [Fact]
    public async Task Releasing_a_recipient_entry_with_no_address_counts_as_failed_instead_of_throwing()
    {
        var (writer, _, tracker, cleanup) = Make(); // MS/TP: BACprobe has no IP address of its own here
        using var _ = cleanup;
        var nc = new BacnetObjectId(BacnetObjectTypes.OBJECT_NOTIFICATION_CLASS, 1);
        tracker.Record(new TrackedOverride(Device(), "AHU-1", nc, "Notification Class 1", TrackedOverride.AlarmRecipientPriority, "10.0.0.5:55368"));

        var (released, failed) = await writer.ReleaseAllAsync();

        Assert.Equal((0, 1), (released, failed));
        Assert.Single(tracker.Active); // still listed, so leaving still mentions it
    }

    [Fact]
    public async Task Every_write_marks_the_writer_busy_until_it_ends()
    {
        var (writer, _, _, cleanup) = Make();
        using var _ = cleanup;
        var changes = new List<bool>();
        writer.BusyChanged += () => changes.Add(writer.IsBusy);

        await writer.ExecuteAsync(new WriteRequest(Device(), "AHU-1", Ao1, "Damper",
            new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_REAL, 25f), "25", 8));
        await writer.SetOutOfServiceAsync(new OutOfServiceRequest(Device(), "AHU-1", Ao1, "Damper", TurnOn: true));
        await writer.ReleaseAllAsync();

        Assert.Equal([true, false, true, false, true, false], changes); // busy while each ran, idle after
        Assert.False(writer.IsBusy);
        Assert.True(writer.WhenIdleAsync().IsCompleted);
    }

    [Fact]
    public async Task Putting_back_in_service_or_unmuting_something_this_session_did_not_do_is_refused()
    {
        var (writer, log, _, cleanup) = Make();
        using var _ = cleanup;

        var inService = await writer.SetOutOfServiceAsync(new OutOfServiceRequest(Device(), "AHU-1", Ao1, "Damper", TurnOn: false));
        var unmute = await writer.RunDeviceActionAsync(new DeviceActionRequest(Device(), "AHU-1", DeviceActionKind.Unmute));

        Assert.False(inService.Success);
        Assert.False(unmute.Success);
        Assert.All(log.Entries, e => Assert.Contains("not", e.Result));
        Assert.Contains("did not leave that in place", inService.Message);
    }
}
