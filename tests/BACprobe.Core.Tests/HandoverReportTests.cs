using System.IO.BACnet;
using System.Text.RegularExpressions;
using BACprobe.Core.Alarms;
using BACprobe.Core.Browsing;
using BACprobe.Core.Discovery;
using BACprobe.Core.Jobs;
using BACprobe.Core.Reporting;
using BACprobe.Core.Writing;

namespace BACprobe.Core.Tests;

public class HandoverReportTests
{
    private static readonly BacnetObjectId Ao1 = new(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, 1);
    private static readonly BacnetObjectId Bv1 = new(BacnetObjectTypes.OBJECT_BINARY_VALUE, 1);
    private static readonly BacnetObjectId Ai2 = new(BacnetObjectTypes.OBJECT_ANALOG_INPUT, 2);
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 14, 30, 0, TimeSpan.Zero);

    private static DiscoveredDevice Device(uint instance = 5001, string? name = "AHU-1", string ip = "10.0.0.5:47808") => new()
    {
        InstanceId = instance, Address = new BacnetAddress(BacnetAddressTypes.IP, ip), MaxApdu = 1476,
        Segmentation = BacnetSegmentations.SEGMENTATION_BOTH, VendorId = 5, ObjectName = name, VendorName = "Acme",
    };

    private static ObjectSummary Damper(params PrioritySlot[] slots) => new()
    {
        Id = Ao1, Name = "Damper", PresentValue = slots.Length > 0 ? slots.MinBy(s => s.Priority)!.ValueText : "0", Units = "%",
        PrioritySlots = slots, PriorityArrayRead = true,
    };

    private static ObjectSummary FaultySensor() => new()
    {
        Id = Ai2, Name = "Zone Temp", PresentValue = "-40", Units = "°F",
        StatusFlags = BacnetStatusFlags.STATUS_FLAG_FAULT, Reliability = 7, // open loop
    };

    private static TrackedOverride Mine(DiscoveredDevice d, int priority = 8) => new(d, "AHU-1", Ao1, "Damper", priority, "25");

    private static WriteLogEntry Log(string action, bool ok, string result, int priority = 8, string point = "Damper (Analog Output 1)") =>
        new(Now, 5001, "AHU-1", point, action, priority, ok, result);

    private static HandoverInput Live(IReadOnlyList<ReportDevice> devices, IReadOnlyList<TrackedOverride>? left = null) => new()
    {
        JobName = "Riverside school", MadeAt = Now, AppVersion = "1.0", Connection = "Ethernet 10.0.0.9/24", Devices = devices,
        Findings = [], Alarms = new AlarmSnapshot(Now, []), LeftInPlace = left ?? [],
    };

    [Fact]
    public void This_sessions_override_is_flagged_and_not_listed_again_as_someone_elses()
    {
        var d = Device();
        var report = HandoverReport.Build(Live([new ReportDevice(d, "AHU-1", [Damper(new PrioritySlot(8, "25"))])], [Mine(d)]));

        var left = Assert.Single(report.LeftByThisSession);
        Assert.Equal("25 %", left.CurrentValue);
        Assert.Empty(report.OverriddenByOthers);
        Assert.Single(report.Problems); // still overridden, so still a point to look at
    }

    [Fact]
    public void A_slot_this_session_did_not_write_is_someone_elses_even_on_a_point_it_also_overrode()
    {
        var d = Device();
        var point = Damper(new PrioritySlot(5, "100"), new PrioritySlot(8, "25"), new PrioritySlot(16, "50"));
        var report = HandoverReport.Build(Live([new ReportDevice(d, "AHU-1", [point])], [Mine(d)]));

        var other = Assert.Single(report.OverriddenByOthers);
        Assert.Equal([5], other.Slots.Select(s => s.Priority)); // 16 is a program's normal slot, not an override
    }

    [Fact]
    public void An_override_tracked_for_another_device_with_the_same_number_does_not_count_as_this_devices()
    {
        var here = Device(ip: "10.0.0.5:47808");
        var twin = Device(ip: "10.0.0.6:47808");
        var report = HandoverReport.Build(Live([new ReportDevice(here, "AHU-1", [Damper(new PrioritySlot(8, "25"))])], [Mine(twin)]));

        Assert.Single(report.OverriddenByOthers);
        Assert.Null(Assert.Single(report.LeftByThisSession).CurrentValue); // its own device is not in the report
    }

    [Fact]
    public void Problem_points_carry_their_likely_cause_and_next_step()
    {
        var report = HandoverReport.Build(Live([new ReportDevice(Device(), "AHU-1", [FaultySensor(), Damper()])]));

        var p = Assert.Single(report.Problems);
        Assert.Contains("Fault", p.Problems);
        Assert.Contains("Likely cause", p.Explanation);
    }

    [Fact]
    public void A_live_report_says_what_was_not_read()
    {
        var input = Live([new ReportDevice(Device(), "AHU-1", null, "timed out"), new ReportDevice(Device(5002, "VAV-2"), "VAV-2", [])])
            with { Findings = null, Alarms = null };
        var gaps = HandoverReport.Build(input).NotIncluded;

        Assert.Contains(gaps, g => g.StartsWith("The network check") && g.Contains("Next step"));
        Assert.Contains(gaps, g => g.StartsWith("Alarms") && g.Contains("Next step"));
        Assert.Contains(gaps, g => g.Contains("5001") && g.Contains("timed out"));
        Assert.DoesNotContain(gaps, g => g.Contains("5002"));
    }

    [Fact]
    public void A_report_from_a_saved_job_lists_what_a_job_does_not_keep()
    {
        var d = Device();
        var job = new JobSnapshot(
            new JobInfo("Riverside", "Left AHU-1 damper at 25 on purpose", Now, Now.AddHours(-2), AdapterCidr: "10.0.0.0/24"),
            [SavedDevice.From(d, "AHU-1", [Damper(new PrioritySlot(8, "25"))]), SavedDevice.From(Device(5002, "VAV-2"), "VAV-2", null)],
            [Log("write 25", true, "accepted")],
            [new NoteEntry(5001, Ao1, "Belt slipping")]);

        var input = HandoverInput.FromJob(job, Now, "1.0");
        var report = HandoverReport.Build(input);

        Assert.True(input.IsFromSavedJob);
        Assert.Null(input.LeftInPlace);
        Assert.Empty(report.LeftByThisSession);
        Assert.Single(report.OverriddenByOthers); // as saved: BACprobe cannot tell whose it is
        Assert.Contains(report.NotIncluded, g => g.Contains("does not record"));
        Assert.Contains(report.NotIncluded, g => g.StartsWith("The network check"));
        Assert.Contains(report.NotIncluded, g => g.StartsWith("Alarms"));
        Assert.Contains(report.NotIncluded, g => g.Contains("5002") && g.Contains("not read when the job was saved"));
        Assert.Equal(["The job", "Analog Output 1 \"Damper\" on device 5001 \"AHU-1\""], report.Notes.Select(n => n.About));

        var html = HandoverHtml.Render(report);
        Assert.Contains("Made from a saved job", html);
        Assert.Contains("10.0.0.0/24", html);
        Assert.Contains("Belt slipping", html);
        Assert.Contains("Overridden points, as saved", html);
        Assert.DoesNotContain("someone else", html);
    }

    [Fact]
    public void Device_and_typed_text_is_html_encoded_everywhere()
    {
        const string evil = "<script>alert('x')</script> & \"quoted\"";
        var d = Device(name: evil);
        var point = new ObjectSummary
        {
            Id = Ao1, Name = evil, PresentValue = "25", PrioritySlots = [new PrioritySlot(8, "25")], PriorityArrayRead = true,
            Description = evil,
        };
        var input = Live([new ReportDevice(d, evil, [point])], [new TrackedOverride(d, evil, Ao1, evil, 8, "25")]) with
        {
            JobName = evil, JobNotes = evil, Connection = evil, Bbmd = evil,
            SessionWrites = [new WriteLogEntry(Now, 5001, evil, evil, evil, 8, false, evil)],
            Notes = [new NoteEntry(5001, null, evil), new NoteEntry(5001, Ao1, evil)],
            Findings = [new NetworkFinding(FindingSeverity.Problem, evil, evil, evil, evil)],
        };

        var html = HandoverHtml.Render(HandoverReport.Build(input));

        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"quoted\"", html);
        Assert.Contains("&lt;script&gt;alert(&#39;x&#39;)&lt;/script&gt; &amp; &quot;quoted&quot;", html);
    }

    [Fact]
    public void Characters_that_could_disguise_a_line_are_shown_not_obeyed()
    {
        Assert.Equal("Zone\\nTemp\\u0007", HandoverHtml.Text("Zone\nTemp\a"));
        Assert.Equal("abc\\u202Edef", HandoverHtml.Text("abc\u202Edef")); // a right-to-left override would reverse "def"
        Assert.Equal("line one<br>line two", HandoverHtml.Text("line one\r\nline two", multiline: true));
        Assert.Equal("", HandoverHtml.Text(null));
    }

    [Fact]
    public void The_page_loads_nothing_and_runs_nothing()
    {
        var d = Device();
        var html = HandoverHtml.Render(HandoverReport.Build(Live([new ReportDevice(d, "AHU-1", [Damper(new PrioritySlot(8, "25")), FaultySensor()])], [Mine(d)])));

        Assert.Contains("Content-Security-Policy", html);
        Assert.Contains("default-src 'none'", html);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(new Regex(@"\b(src|href)\s*=", RegexOptions.IgnoreCase), html);
        Assert.DoesNotContain("url(", html);
        Assert.DoesNotContain("@import", html);
    }

    [Fact]
    public void Every_section_is_there_with_its_heading()
    {
        var d = Device();
        var html = HandoverHtml.Render(HandoverReport.Build(Live([new ReportDevice(d, "AHU-1", [Damper(new PrioritySlot(8, "25"))])], [Mine(d)])));

        foreach (var heading in new[] { "Still in place", "Changes made", "Points to look at", "Active alarms", "Network check and device health",
                     "Devices found", "Notes", "Connection", "Not included, and why" })
            Assert.Contains($"<h2>{heading}</h2>", html);
        Assert.Contains("Riverside school", html);
        Assert.Contains("Ethernet 10.0.0.9/24", html);
        Assert.Contains("BACprobe left these in place", html);
    }

    [Fact]
    public void Blocked_and_failed_writes_are_shown_as_such()
    {
        Assert.Equal("OK", HandoverHtml.ResultWord(Log("write 25", true, "accepted")));
        Assert.Equal("Blocked", HandoverHtml.ResultWord(Log("write 25", false, "blocked: read-only mode")));
        Assert.Equal("Failed", HandoverHtml.ResultWord(Log("write 25", false, "Error from device: WRITE_ACCESS_DENIED")));

        var input = Live([]) with
        {
            SessionWrites = [Log("write 25", false, "blocked: read-only mode"), Log("write 30", false, "timed out")],
            EarlierWrites = [Log("release", true, "released")],
        };
        var html = HandoverHtml.Render(HandoverReport.Build(input));
        Assert.Contains("<td class=\"res blocked\">Blocked: read-only mode</td>", html);
        Assert.Contains("<td class=\"res failed\">Failed: timed out</td>", html);
        Assert.Contains("Earlier, from the job file", html);
        Assert.Contains("8 (Manual Operator)", html);
    }

    [Fact]
    public void Nothing_left_in_place_reads_as_good_news_and_alarms_as_read_are_listed()
    {
        var d = Device();
        var alarm = new ActiveEvent
        {
            Device = d, Point = Ai2, State = BacnetEventStates.EVENT_STATE_HIGH_LIMIT, Acked = [false, true, true],
            TimeStamps = [new BacnetGenericTime(new DateTime(2026, 12, 18, 9, 5, 0), BacnetTimestampTags.TIME_STAMP_DATETIME), EventText.Never, EventText.Never],
            Name = "Zone Temp",
        };
        var input = Live([new ReportDevice(d, "AHU-1", [])]) with { Alarms = new AlarmSnapshot(Now, [new DeviceAlarms(d, [alarm], AlarmSource.EventInformation)]) };
        var report = HandoverReport.Build(input);
        var html = HandoverHtml.Render(report);

        Assert.Single(report.ActiveAlarms);
        Assert.Contains("every override was released", html);
        Assert.Contains("Zone Temp", html);
    }

    [Fact]
    public void A_tab_is_shown_as_a_space_not_as_an_escape()
    {
        Assert.Equal("AHU-1 Supply fan", HandoverHtml.Text("AHU-1\tSupply fan", multiline: true));
        Assert.Equal("a\\u0007b", HandoverHtml.Text("a\u0007b")); // other control characters are still shown
    }

}
