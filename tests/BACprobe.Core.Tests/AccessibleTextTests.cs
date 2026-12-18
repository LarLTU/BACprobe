using System.IO.BACnet;
using System.Net;
using BACprobe.Core.Accessibility;
using BACprobe.Core.Alarms;
using BACprobe.Core.Bbmd;
using BACprobe.Core.Browsing;
using BACprobe.Core.Discovery;
using BACprobe.Core.Learning;
using BACprobe.Core.Mstp;
using BACprobe.Core.Networking;
using BACprobe.Core.Writing;

namespace BACprobe.Core.Tests;

public class AccessibleTextTests
{
    private static ObjectSummary Av(uint instance, string? name, string? value, string? units = null, params PrioritySlot[] slots) =>
        new()
        {
            Id = new BacnetObjectId(BacnetObjectTypes.OBJECT_ANALOG_VALUE, instance), Name = name, PresentValue = value, Units = units,
            PrioritySlots = slots, PriorityArrayRead = true,
        };

    private static DiscoveredDevice Device(uint instance = 1001, string? name = "AHU-1") => new()
    {
        InstanceId = instance, Address = new BacnetAddress(BacnetAddressTypes.IP, "192.168.1.20:47808", 0),
        MaxApdu = 1476, Segmentation = BacnetSegmentations.SEGMENTATION_BOTH, VendorId = 999, ObjectName = name, VendorName = "Acme",
    };

    [Fact]
    public void Clean_keeps_a_name_on_one_line_without_hidden_characters()
    {
        Assert.Equal("Zone Temp floor 2", AccessibleText.Clean("Zone Temp\r\n\tfloor  2 "));
        Assert.Equal("AHU-1 abc", AccessibleText.Clean("AHU-1\u2028\u202Eabc\u0007"));
        Assert.Equal("ab", AccessibleText.Clean("a\u200Bb\uFEFF"));
        Assert.Equal("", AccessibleText.Clean(null));
        Assert.Equal("", AccessibleText.Clean(" \n\t "));
        // A name's own punctuation stays: unlike the write log, nothing here is a field separator.
        Assert.Equal("Fan \"A\" | B \\ C", AccessibleText.Clean("Fan \"A\" | B \\ C"));
    }

    [Fact]
    public void Clean_cuts_a_long_name_and_never_splits_a_character()
    {
        var cut = AccessibleText.Clean(new string('x', 500));
        Assert.Equal(AccessibleText.MaxLength, cut.Length);
        Assert.EndsWith("…", cut);

        var emoji = new string('x', AccessibleText.MaxLength - 2) + "😀😀😀"; // a surrogate pair straddles the cut
        var cutEmoji = AccessibleText.Clean(emoji);
        Assert.True(cutEmoji.Length <= AccessibleText.MaxLength);
        Assert.False(char.IsHighSurrogate(cutEmoji[^2]));
    }

    [Fact]
    public void A_long_device_name_cannot_push_the_value_override_or_alarm_out_of_the_name()
    {
        var point = Av(3, new string('N', 400), "72", "°F", new PrioritySlot(8, "72"));
        point.StatusFlags = BacnetStatusFlags.STATUS_FLAG_IN_ALARM;
        var name = AccessibleText.Point(point);
        Assert.EndsWith("…, 72 °F, overridden at priority 8 (Manual Operator), in alarm", name);
        Assert.True(name.Length <= AccessibleText.MaxLength);
    }

    [Fact]
    public void Clean_refuses_a_limit_with_no_room()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AccessibleText.Clean("ab", 1));
        Assert.Equal("a…", AccessibleText.Clean("abc", 2));
    }

    [Fact]
    public void Line_cleans_a_shown_string_but_never_cuts_it()
    {
        var log = "10:02:03  device 1001 AI 1: " + new string('x', 400) + "\r\n\u202Eend";
        var line = AccessibleText.Line(log);
        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain('\u202E', line);
        Assert.EndsWith(" end", line);
        Assert.True(line.Length > AccessibleText.MaxLength);
    }

    [Fact]
    public void Join_skips_empty_parts_and_dashes()
    {
        Assert.Equal("AV 3, Zone Setpoint", AccessibleText.Join("AV 3", null, "", " ", "-", "Zone Setpoint"));
        Assert.Equal("", AccessibleText.Join());
    }

    [Fact]
    public void A_point_reads_object_name_value_override_and_problems_in_that_order()
    {
        var point = Av(3, "Zone Setpoint", "72.5", "°F", new PrioritySlot(8, "72.5"), new PrioritySlot(16, "70"));
        point.StatusFlags = BacnetStatusFlags.STATUS_FLAG_IN_ALARM;

        Assert.Equal("AV 3, Zone Setpoint, 72.5 °F, overridden at priority 8 (Manual Operator), in alarm", AccessibleText.Point(point));
    }

    [Fact]
    public void A_healthy_point_is_just_its_object_name_and_rounded_value()
    {
        Assert.Equal("AV 1, Zone Setpoint, 72.13 °F", AccessibleText.Point(Av(1, "Zone Setpoint", "72.125", "°F", new PrioritySlot(16, "72"))));
        Assert.Equal("AV 2", AccessibleText.Point(Av(2, null, null))); // nothing else known
        Assert.Equal("AV 4, Zone Setpoint", AccessibleText.Point(Av(4, "Zone Setpoint", null, "°F"))); // no value yet: not a bare unit
    }

    [Fact]
    public void A_point_names_its_state_and_every_problem_in_words()
    {
        var fan = new ObjectSummary
        {
            Id = new BacnetObjectId(BacnetObjectTypes.OBJECT_BINARY_VALUE, 1), Name = "Fan", PresentValue = "Active", StateNames = ["Off", "On"],
            StatusFlags = BacnetStatusFlags.STATUS_FLAG_FAULT | BacnetStatusFlags.STATUS_FLAG_OUT_OF_SERVICE,
        };

        var name = AccessibleText.Point(fan);

        Assert.StartsWith("BV 1, Fan, On (Active), ", name);
        Assert.Contains("fault", name);
        Assert.Contains("out of service", name);
        Assert.DoesNotContain(";", name); // the Status column's separator becomes a comma
    }

    [Fact]
    public void A_device_name_from_the_device_cannot_break_the_line_or_read_backwards()
    {
        var point = Av(1, "Zone\r\nTemp\u202E", "70");
        Assert.Equal("AV 1, Zone Temp, 70", AccessibleText.Point(point));
        Assert.Equal("Device 1001, AHU-1 east, 192.168.1.20:47808, Acme", AccessibleText.Device(Device(name: "AHU-1\neast")));
    }

    [Fact]
    public void A_device_reads_number_name_address_and_vendor()
    {
        Assert.Equal("Device 1001, AHU-1, 192.168.1.20:47808, Acme", AccessibleText.Device(Device()));
        var unnamed = Device(name: null);
        unnamed.VendorName = null;
        Assert.Equal("Device 1001, 192.168.1.20:47808, vendor 999", AccessibleText.Device(unnamed));
    }

    [Fact]
    public void A_finding_says_its_severity_in_words_and_only_the_first_sentence_of_the_detail()
    {
        var f = new NetworkFinding(FindingSeverity.Warning, "Duplicate device number 1001",
            "Two devices answered as 1001. Reads may go to either one.", "cause", "next");
        Assert.Equal("Warning: Duplicate device number 1001. Two devices answered as 1001.", AccessibleText.Finding(f));

        var quoted = f with { Detail = "Devices \"Bldg. 2 AHU\" and Bldg. 3 AHU share a name. Rename one." };
        Assert.Equal("Warning: Duplicate device number 1001. Devices \"Bldg. 2 AHU\" and Bldg. 3 AHU share a name.", AccessibleText.Finding(quoted));

        var ok = new NetworkFinding(FindingSeverity.Info, "Device 1001 is answering normally.", "", "", "");
        Assert.Equal("Info: Device 1001 is answering normally.", AccessibleText.Finding(ok));
        Assert.StartsWith("Problem: ", AccessibleText.Finding(f with { Severity = FindingSeverity.Problem }));
    }

    [Fact]
    public void A_preflight_line_says_pass_warning_or_fail()
    {
        Assert.Equal("Pass: UDP port 47808. Free.", AccessibleText.Preflight(new PreflightResult("UDP port 47808", PreflightSeverity.Pass, "Free.")));
        Assert.StartsWith("Fail: Adapter. ", AccessibleText.Preflight(new PreflightResult("Adapter", PreflightSeverity.Fail, "Down.", "c", "n")));
    }

    [Fact]
    public void An_alarm_reads_state_point_value_device_time_and_what_waits_for_acknowledgement()
    {
        var alarm = new ActiveEvent
        {
            Device = Device(), Point = new BacnetObjectId(BacnetObjectTypes.OBJECT_ANALOG_INPUT, 1), State = BacnetEventStates.EVENT_STATE_HIGH_LIMIT,
            Acked = [false, true, true],
            TimeStamps = [new BacnetGenericTime(new DateTime(2026, 12, 18, 9, 5, 0), BacnetTimestampTags.TIME_STAMP_DATETIME), EventText.Never, EventText.Never],
            Name = "Zone Temp", ValueText = "85 °F",
        };

        var name = AccessibleText.Alarm(alarm);

        Assert.StartsWith($"{EventText.StateName(BacnetEventStates.EVENT_STATE_HIGH_LIMIT)}, AI 1, Zone Temp, 85 °F, device 1001 AHU-1, since 2026-12-18 09:05:00, not acknowledged: ", name);
        Assert.EndsWith(alarm.UnackedText, name);
        // Nothing waiting can also mean the device did not say: the name then makes no claim either way.
        var noneWaiting = AccessibleText.Alarm(new ActiveEvent
        {
            Device = Device(), Point = alarm.Point, State = alarm.State, Acked = [true, true, true], TimeStamps = alarm.TimeStamps,
        });
        Assert.DoesNotContain("acknowledged", noneWaiting);
        Assert.EndsWith("since 2026-12-18 09:05:00", noneWaiting);
    }

    [Fact]
    public void Core_rows_read_as_words_not_as_record_dumps()
    {
        var prop = new PropertyRow(85, "Present Value", "72.5 °F", false, false);
        Assert.Equal("Present Value, 72.5 °F", prop.ToString());

        var compare = new PointCompareRow(new BacnetObjectId(BacnetObjectTypes.OBJECT_ANALOG_VALUE, 1), "Zone Setpoint", "72 °F", "Zone SP", "68 °F", CompareKind.Different);
        Assert.Equal("AV 1, Zone Setpoint, A 72 °F, B 68 °F, different, named Zone SP on B", compare.ToString());
        var onlyB = new PointCompareRow(new BacnetObjectId(BacnetObjectTypes.OBJECT_ANALOG_VALUE, 900), null, null, "Night Setback", "4", CompareKind.OnlyInB);
        Assert.Equal("AV 900, Night Setback, B 4, only on B", onlyB.ToString());
        Assert.Equal("High Limit, A 80, B 85, different", new PropertyCompareRow("High Limit", "80", "85", CompareKind.Different).ToString());
        var unnamedB = compare with { NameB = null };
        Assert.Equal("AV 1, Zone Setpoint, A 72 °F, B 68 °F, different", unnamedB.ToString()); // no "named  on B"
        var unnamedA = compare with { NameA = null };
        Assert.Equal("AV 1, Zone SP, A 72 °F, B 68 °F, different", unnamedA.ToString()); // B's name once

        Assert.Equal("12.345 s, Token 5 -> 6, damaged", new MstpLogLine(1, 12.345, "Token 5 -> 6", 5, 6, true, 0).ToString());
        Assert.Equal("0.817 s, Damaged frame: bad header CRC", new MstpLogLine(2, 0.817, "Damaged frame: bad header CRC", null, null, true, null).ToString());
        Assert.Equal("MAC 5, master, 120 frames, 40 tokens in, 2 missed, 10 polls, 60 data, token loop 45 ms",
            new MstpNodeRow(5, "master", 120, 40, 2, 10, 60, "45 ms").ToString());

        var bdt = new BdtRow(new BdtEntry(new IPEndPoint(IPAddress.Parse("192.168.1.10"), 47808), IPAddress.Broadcast), true, "");
        Assert.Equal($"192.168.1.10:47808, mask 255.255.255.255, {bdt.Distribution}, this BBMD", bdt.ToString());
        Assert.Equal($"192.168.1.10:47808, mask 255.255.255.255, {bdt.Distribution}, this BBMD", (bdt with { Note = "this BBMD" }).ToString()); // said once
        var fdt = new FdtRow(new FdtEntry(new IPEndPoint(IPAddress.Parse("192.168.1.50"), 47808), 60, 30), true);
        Assert.Equal("192.168.1.50:47808, registered for 60 s, 30 s left, this PC", fdt.ToString());

        Assert.Equal("Priority: 8 - Manual Operator", new ConfirmFact("Priority", "8 - Manual Operator").ToString());
        Assert.Equal("8 - Manual Operator", PriorityChoice.Default.ToString());
        var lesson = Lessons.All[0];
        Assert.Equal(lesson.Title, lesson.ToString());
    }

    [Fact]
    public void Folder_tree_items_say_folder_point_or_other_device()
    {
        var point = Av(1, "Zone Setpoint", "72", "°F");
        var folder = new StructureNode { Id = new BacnetObjectId(BacnetObjectTypes.OBJECT_STRUCTURED_VIEW, 1), Label = "Floor 1" };
        folder.Children.Add(new StructureNode { Id = point.Id, Label = "Zone SP", Point = point });
        folder.Children.Add(new StructureNode { Id = new BacnetObjectId(BacnetObjectTypes.OBJECT_ANALOG_INPUT, 4), Label = "OA Temp", OtherDevice = 2001 });

        Assert.Equal("Folder Floor 1, 2 items", folder.ToString());
        Assert.Equal("AV 1, Zone SP, 72 °F", folder.Children[0].ToString());
        Assert.Equal("AI 4 on device 2001", folder.Children[1].ToString());
    }

    [Fact]
    public void A_built_tree_names_a_point_on_another_device_once()
    {
        var view = new BacnetObjectId(BacnetObjectTypes.OBJECT_STRUCTURED_VIEW, 1);
        var views = new Dictionary<BacnetObjectId, IReadOnlyList<SubordinateRef>>
        {
            [view] = [new SubordinateRef(new BacnetObjectId(BacnetObjectTypes.OBJECT_ANALOG_INPUT, 4), 2001)],
        };
        var tree = StructureTree.Build([new ObjectSummary { Id = view, Name = "Floor 1" }], views);
        var remote = tree[0].Children.Single();
        Assert.Equal("AI 4 on device 2001", remote.ToString());
    }

    [Fact]
    public void A_priority_line_names_a_life_safety_slot_in_words()
    {
        var line = new PriorityPanelLine(1, 1, new PrioritySlotRow(1, "Manual Life Safety", "Active", InControl: true, IsMine: false));
        Assert.Equal("1 Manual Life Safety = Active, in control, life-safety slot", line.Description);
        var odd = new PriorityPanelLine(8, 8, new PrioritySlotRow(8, "Manual Operator", "Open\r\n\u202Enow", InControl: true, IsMine: true));
        Assert.Equal("8 Manual Operator = Open now, in control, written by you", odd.Description);
    }
}
