using System.IO.BACnet;
using BACprobe.Core.Discovery;
using BACprobe.Core.Learning;

namespace BACprobe.Core.Tests;

/// <summary>"Check this device": the verdict from measured facts (pure), the timing maths, and the checker against a fake wire.</summary>
public class DeviceCheckTests
{
    private const string Here = "10.0.0.5:47808";
    private static readonly TimeSpan Ms12 = TimeSpan.FromMilliseconds(12);

    private static WhoIsFacts Heard(params string[] from) => new(TimeSpan.FromSeconds(2), [.. from.Select(a => new IAmHeard(a, Ms12))]);
    private static WhoIsFacts Silent => new(TimeSpan.FromSeconds(2), []);
    private static PingFacts PingOk => new("10.0.0.5", false, [TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(2)]);
    private static PingFacts PingNone => new("10.0.0.5", false, [null, null, null]);
    private static IReadOnlyList<ReadTry> Reads(int ms, int count = 5) => [.. Enumerable.Range(0, count).Select(_ => new ReadTry(ReadOutcome.Answered, TimeSpan.FromMilliseconds(ms)))];
    private static IReadOnlyList<ReadTry> Timeouts(int count = 3) => [.. Enumerable.Range(0, count).Select(_ => new ReadTry(ReadOutcome.Timeout, TimeSpan.FromSeconds(3), "Failed to read property"))];

    private static DeviceCheckFacts Facts(PingFacts? ping = null, WhoIsFacts? directed = null, WhoIsFacts? broadcast = null,
        IReadOnlyList<ReadTry>? reads = null, string? expected = Here, string? readAt = Here, bool mstp = false, bool routed = false,
        BacnetDeviceStatus? status = null) => new()
    {
        Instance = 5001, ExpectedAddress = expected, Ping = ping, Directed = directed, Broadcast = broadcast ?? Silent,
        Reads = reads ?? [], ReadAddress = readAt, SharedMedium = mstp, Routed = routed, Name = reads?.Any(r => r.Outcome == ReadOutcome.Answered) == true ? "AHU-1" : null,
        SystemStatus = status,
    };

    private static DeviceCheckResult Judge(DeviceCheckFacts f) => DeviceCheckVerdict.Judge(f, new DateTime(2026, 12, 18, 9, 0, 0));

    private static NetworkFinding Worst(DeviceCheckResult r) => r.Findings[0];

    [Fact]
    public void A_device_that_answers_everything_quickly_is_healthy()
    {
        var r = Judge(Facts(PingOk, Heard(Here), Heard(Here), Reads(12)));
        Assert.True(r.Healthy);
        var f = Assert.Single(r.Findings);
        Assert.Equal("Device 5001 is answering normally", f.Title);
        Assert.Contains("12 ms on average", f.Detail);
        Assert.StartsWith("AHU-1 (device 5001) is reachable and answering normally (12 ms average over 5 reads)", r.Summary);
    }

    [Fact]
    public void Nothing_answering_and_no_ping_is_not_there_at_all()
    {
        var r = Judge(Facts(PingNone, Silent, Silent, Timeouts()));
        Assert.False(r.Healthy);
        var f = Assert.Single(r.Findings);
        Assert.Equal(FindingSeverity.Problem, f.Severity);
        Assert.Equal("Device 5001 did not answer at all", f.Title);
        Assert.Contains("did not answer ping either", f.Detail);
        Assert.Equal("device-not-answering", Lessons.ForFinding(f)?.Id);
    }

    [Fact]
    public void Ping_but_no_BACnet_names_port_firewall_and_mute()
    {
        var r = Judge(Facts(PingOk, Silent, Silent, Timeouts()));
        var f = Assert.Single(r.Findings);
        Assert.Equal("Device 5001 answers ping but not BACnet", f.Title);
        Assert.Contains("47808", f.LikelyCause);
        Assert.Contains("muted", f.LikelyCause);
        Assert.Contains("bacprobe unmute --device 5001 --address 10.0.0.5:47808", f.NextStep);
    }

    [Fact]
    public void A_routed_device_says_it_was_the_router_that_answered_ping()
    {
        var ping = new PingFacts("10.0.0.9", true, [TimeSpan.FromMilliseconds(1)]);
        var f = Assert.Single(Judge(Facts(ping, Silent, Silent, Timeouts(), routed: true)).Findings);
        Assert.Equal("Device 5001 does not answer BACnet, though its router answers ping", f.Title);
        Assert.Contains("10.0.0.9", f.Detail);
    }

    [Fact]
    public void Over_MSTP_the_advice_is_about_the_trunk()
    {
        var f = Assert.Single(Judge(Facts(null, Silent, Silent, Timeouts(), expected: "7", readAt: "7", mstp: true)).Findings);
        Assert.Equal("Device 5001 did not answer at all", f.Title);
        Assert.Contains("MS/TP monitor", f.NextStep);
    }

    [Fact]
    public void Reads_without_any_IAm_mean_broadcasts_do_not_reach_it()
    {
        var r = Judge(Facts(PingOk, Silent, Silent, Reads(20)));
        var f = Worst(r);
        Assert.Equal("Device 5001 answers reads but not Who-Is", f.Title);
        Assert.Equal(FindingSeverity.Warning, f.Severity);
        Assert.Contains("BBMD", f.LikelyCause);
        Assert.Equal("bbmd", Lessons.ForFinding(f)?.Id);
        Assert.Single(r.Findings, x => x.Severity == FindingSeverity.Warning);
    }

    [Fact]
    public void A_directed_answer_without_a_broadcast_one_is_a_broadcast_problem()
    {
        var f = Worst(Judge(Facts(PingOk, Heard(Here), Silent, Reads(15))));
        Assert.Equal("Device 5001 answers a Who-Is sent to it, but not a broadcast one", f.Title);
        Assert.Equal("bbmd", Lessons.ForFinding(f)?.Id);
    }

    [Fact]
    public void Ignoring_a_directed_WhoIs_alone_is_only_a_note()
    {
        var r = Judge(Facts(PingOk, Silent, Heard(Here), Reads(15)));
        Assert.True(r.Healthy);
        Assert.Contains(r.Findings, f => f.Title == "Device 5001 did not answer a Who-Is sent to its address");
    }

    [Fact]
    public void WhoIs_answers_but_reads_time_out_through_a_router()
    {
        const string routed = "network 1001, MAC 3 (via 10.0.0.9:47808)";
        var f = Worst(Judge(Facts(null, Heard(routed), Heard(routed), Timeouts(), expected: routed, readAt: routed, routed: true) with { ReadsStoppedEarly = true }));
        Assert.Equal("Device 5001 answers Who-Is, but its reads time out", f.Title);
        Assert.Equal(FindingSeverity.Problem, f.Severity);
        Assert.Contains("router", f.LikelyCause);
        Assert.Contains("stopped after 3 in a row", f.Detail);
    }

    [Fact]
    public void Two_addresses_for_one_number_is_the_duplicate_finding_with_its_lesson()
    {
        var r = Judge(Facts(PingOk, Heard(Here), Heard(Here, "10.0.0.6:47808"), Reads(10)));
        var f = Worst(r);
        Assert.Equal("Device number 5001 is used by 2 devices", f.Title);
        Assert.Contains("10.0.0.6:47808", f.Detail);
        Assert.Equal("device-numbers", Lessons.ForFinding(f)?.Id);
    }

    [Fact]
    public void A_device_heard_only_somewhere_else_has_moved_and_is_read_there()
    {
        Assert.Equal("10.0.0.7:47808", DeviceCheckVerdict.ReadTarget(Here, ["10.0.0.7:47808"]));
        Assert.Equal(Here, DeviceCheckVerdict.ReadTarget(Here, []));
        Assert.Equal(Here, DeviceCheckVerdict.ReadTarget(Here, ["10.0.0.7:47808", Here]));
        Assert.Equal("10.0.0.7:47808", DeviceCheckVerdict.ReadTarget(null, ["10.0.0.7:47808"]));
        Assert.Null(DeviceCheckVerdict.ReadTarget(null, []));

        var r = Judge(Facts(PingOk, Silent, Heard("10.0.0.7:47808"), Reads(10), readAt: "10.0.0.7:47808"));
        var f = Worst(r);
        Assert.Equal("Device 5001 now answers from 10.0.0.7:47808", f.Title);
        Assert.DoesNotContain(r.Findings, x => x.Title.Contains("did not answer a Who-Is sent")); // the move explains it

        // The router's own address typed for a device behind it: the I-Am came through that router, so nothing moved.
        const string behind = "network 1793, MAC 1 (via 10.0.0.9:47808)";
        var viaRouter = Judge(Facts(null, Heard(behind), Heard(behind), Reads(10), expected: "10.0.0.9:47808", readAt: behind, routed: true));
        Assert.DoesNotContain(viaRouter.Findings, x => x.Title.Contains("now answers from"));
    }

    [Fact]
    public void One_answer_direct_and_one_through_a_router_is_not_called_a_duplicate()
    {
        const string behind = "network 5, MAC 0A000005BAC0 (via 10.0.0.1:47808)";
        var r = Judge(Facts(PingOk, Heard(Here), Heard(Here, behind), Reads(10)));
        var f = Worst(r);
        Assert.Equal(FindingSeverity.Warning, f.Severity);
        Assert.Equal("Device 5001 answers from 2 places", f.Title);
        Assert.Equal("device-numbers", Lessons.ForFinding(f)?.Id);
        Assert.DoesNotContain(r.Findings, x => x.Title.StartsWith("Device number", StringComparison.Ordinal));
    }

    [Fact]
    public void A_device_name_never_picks_the_lesson()
    {
        // Lessons match on the title; a name such as "CRC-1" would otherwise point a healthy device at the MS/TP wiring lesson.
        var f = Judge(Facts(PingOk, Heard(Here), Heard(Here), Reads(10)) with { Name = "CRC-1 token damaged" }).Findings[0];
        Assert.Equal("Device 5001 is answering normally", f.Title);
        Assert.Null(Lessons.ForFinding(f));
    }

    [Fact]
    public void An_IAm_through_the_typed_router_is_not_flagged_as_unexpected()
    {
        var detail = DeviceCheckText.WhoIsDetail(Heard("network 1793, MAC 1 (via 10.0.0.9:47808)"), "10.0.0.9:47808", directed: false);
        Assert.DoesNotContain("not where it was expected", detail);
        Assert.Contains("not where it was expected", DeviceCheckText.WhoIsDetail(Heard("10.0.0.7:47808"), Here, directed: false));
    }

    [Fact]
    public void Some_lost_reads_are_a_warning_and_the_stats_leave_timeouts_out()
    {
        IReadOnlyList<ReadTry> reads = [.. Reads(10, 3), .. Timeouts(1), new ReadTry(ReadOutcome.Answered, TimeSpan.FromMilliseconds(30))];
        var t = ReadTimings.From(reads);
        Assert.Equal((5, 4, 0, 1), (t.Tried, t.Answered, t.Refused, t.Timeouts));
        Assert.Equal(TimeSpan.FromMilliseconds(10), t.Min);
        Assert.Equal(TimeSpan.FromMilliseconds(15), t.Average);
        Assert.Equal(TimeSpan.FromMilliseconds(30), t.Max);

        var f = Worst(Judge(Facts(PingOk, Heard(Here), Heard(Here), reads)));
        Assert.Equal("Device 5001 missed 1 of 5 reads", f.Title);
    }

    [Fact]
    public void A_device_errors_are_answers_and_unknown_object_means_another_device()
    {
        var refused = new ReadTry(ReadOutcome.Refused, Ms12, "Error from device: ERROR_CLASS_OBJECT - ERROR_CODE_UNKNOWN_OBJECT");
        var r = Judge(Facts(PingOk, Silent, Silent, [refused, refused]));
        var f = Worst(r);
        Assert.Equal("The device at 10.0.0.5:47808 is not device 5001", f.Title);
        Assert.Equal("device-numbers", Lessons.ForFinding(f)?.Id);
        Assert.DoesNotContain(r.Findings, x => x.Title.Contains("did not answer at all"));
    }

    [Fact]
    public void Another_device_at_the_address_and_no_IAm_is_one_finding_not_two()
    {
        var refused = new ReadTry(ReadOutcome.Refused, Ms12, "Error from device: ERROR_CLASS_OBJECT - ERROR_CODE_UNKNOWN_OBJECT");
        var r = Judge(Facts(PingOk, Silent, Silent, [refused, refused]));
        var f = Assert.Single(r.Findings);
        Assert.Contains("No I-Am for that number came back", f.Detail);
    }

    [Fact]
    public void A_router_that_rejects_reads_for_a_device_behind_it_is_named()
    {
        const string routed = "network 1793, MAC 1 (via 10.0.0.9:47808)";
        var reject = new ReadTry(ReadOutcome.Refused, Ms12, "Reject from device, reason: UNRECOGNIZED_SERVICE");
        var f = Worst(Judge(Facts(null, null, Heard(routed), [reject, reject], expected: null, readAt: routed, routed: true)));
        Assert.Equal("The router rejects reads for device 5001", f.Title);
        Assert.Contains("network 1793", f.NextStep);
        Assert.Equal("routers", Lessons.ForFinding(f)?.Id);

        var plain = Worst(Judge(Facts(PingOk, Heard(Here), Heard(Here), [reject])));
        Assert.Equal("Device 5001 rejects reads as an unknown service", plain.Title);
    }

    [Fact]
    public void ReadTry_tells_silence_from_a_refusal_with_BacnetFailure()
    {
        Assert.Equal(ReadOutcome.Timeout, ReadTry.Failed(new InvalidOperationException("Failed to read property PROP_OBJECT_NAME"), Ms12).Outcome);
        Assert.Equal(ReadOutcome.Timeout, ReadTry.Failed(new TimeoutException("x"), Ms12).Outcome);
        // A device's own "timeout" error is an answer, not silence.
        Assert.Equal(ReadOutcome.Refused, ReadTry.Failed(new InvalidOperationException("Error from device: ERROR_CLASS_DEVICE - ERROR_CODE_TIMEOUT"), Ms12).Outcome);
    }

    [Theory]
    [InlineData(1200, false, FindingSeverity.Warning, "Device 5001 is slow to answer", "slow-device")]
    [InlineData(1200, true, FindingSeverity.Warning, "Device 5001 is slow to answer", "slow-device")]
    [InlineData(300, false, FindingSeverity.Info, "Device 5001 answers more slowly than usual for BACnet/IP", "slow-device")]
    [InlineData(300, true, FindingSeverity.Info, "Device 5001 is answering normally", null)]
    public void Slow_is_judged_against_the_medium(int ms, bool mstp, FindingSeverity severity, string title, string? lesson)
    {
        var addr = mstp ? "7" : Here;
        var r = Judge(Facts(mstp ? null : PingOk, Heard(addr), Heard(addr), Reads(ms), expected: addr, readAt: addr, mstp: mstp));
        var f = Assert.Single(r.Findings, x => x.Title == title);
        Assert.Equal(severity, f.Severity);
        Assert.Equal(lesson, Lessons.ForFinding(f)?.Id);
        if (mstp && ms < 1000) Assert.Contains("normal for MS/TP", f.Detail);
        if (ms >= 1000 && mstp) Assert.Contains("slow even for MS/TP", f.Detail);
    }

    [Fact]
    public void One_slow_answer_among_quick_ones_is_a_note()
    {
        IReadOnlyList<ReadTry> reads = [.. Reads(10, 4), new ReadTry(ReadOutcome.Answered, TimeSpan.FromMilliseconds(1500))];
        var r = Judge(Facts(PingOk, Heard(Here), Heard(Here), reads));
        Assert.True(r.Healthy);
        Assert.Contains(r.Findings, f => f.Title == "Device 5001 is sometimes slow to answer");
    }

    [Theory]
    [InlineData(BacnetDeviceStatus.NON_OPERATIONAL, FindingSeverity.Problem)]
    [InlineData(BacnetDeviceStatus.DOWNLOAD_REQUIRED, FindingSeverity.Problem)]
    [InlineData(BacnetDeviceStatus.DOWNLOAD_IN_PROGRESS, FindingSeverity.Warning)]
    [InlineData(BacnetDeviceStatus.OPERATIONAL_READONLY, FindingSeverity.Info)]
    public void System_status_other_than_operational_is_reported(BacnetDeviceStatus status, FindingSeverity severity)
    {
        var r = Judge(Facts(PingOk, Heard(Here), Heard(Here), Reads(10), status: status));
        var f = Assert.Single(r.Findings, x => x.Title.Contains("reports its status as"));
        Assert.Equal(severity, f.Severity);
        Assert.Equal("device-not-answering", Lessons.ForFinding(f)?.Id);
    }

    [Fact]
    public void No_ping_reply_with_BACnet_working_is_only_a_note()
    {
        var r = Judge(Facts(PingNone, Heard(Here), Heard(Here), Reads(10)));
        Assert.True(r.Healthy);
        Assert.Contains(r.Findings, f => f.Title == "Device 5001 does not answer ping" && f.Severity == FindingSeverity.Info);
        Assert.Equal("Device 5001 is answering normally", r.Findings[0].Title);
    }

    [Fact]
    public void A_moved_device_pinged_at_its_old_address_is_not_said_to_ignore_ping()
    {
        // Ping went to 10.0.0.5 (where it was); BACnet answered from 10.0.0.7. Nothing is known about ping at the new address.
        var r = Judge(Facts(PingNone, Silent, Heard("10.0.0.7:47808"), Reads(10), readAt: "10.0.0.7:47808"));
        Assert.Contains(r.Findings, f => f.Title == "Device 5001 now answers from 10.0.0.7:47808");
        Assert.DoesNotContain(r.Findings, f => f.Title.Contains("does not answer ping"));

        // The router pinged is the one the reads went through: then the note holds.
        const string behind = "network 1793, MAC 1 (via 10.0.0.9:47808)";
        var routerPing = new PingFacts("10.0.0.9", true, [null, null]);
        var viaRouter = Judge(Facts(routerPing, Heard(behind), Heard(behind), Reads(10), expected: behind, readAt: behind, routed: true));
        Assert.Contains(viaRouter.Findings, f => f.Title == "The router 10.0.0.9 does not answer ping");
    }

    [Fact]
    public void A_routed_device_with_a_silent_router_names_the_router_not_its_IP()
    {
        const string behind = "network 1001, MAC 3 (via 10.0.0.9:47808)";
        var routerPing = new PingFacts("10.0.0.9", true, [null, null, null]);
        var f = Assert.Single(Judge(Facts(routerPing, Silent, Silent, Timeouts(), expected: behind, readAt: behind, routed: true)).Findings);
        Assert.Equal("Device 5001 did not answer at all", f.Title);
        Assert.Contains("Its router 10.0.0.9", f.Detail);
        Assert.DoesNotContain("Its IP", f.Detail);
        Assert.Contains("router's power", f.NextStep);
    }

    [Fact]
    public void A_typed_router_address_that_ignores_the_directed_WhoIs_is_not_a_note()
    {
        // A real router answers a Who-Is with no network number only for itself: silence there says nothing about the device.
        const string behind = "network 1793, MAC 1 (via 10.0.0.9:47808)";
        var r = Judge(Facts(PingOk with { Target = "10.0.0.9" }, Silent, Heard(behind), Reads(10), expected: "10.0.0.9:47808", readAt: behind, routed: true));
        Assert.True(r.Healthy);
        Assert.DoesNotContain(r.Findings, f => f.Title.Contains("did not answer a Who-Is sent"));
    }

    [Fact]
    public void A_vendor_specific_status_is_not_called_read_only()
    {
        var r = Judge(Facts(PingOk, Heard(Here), Heard(Here), Reads(10), status: (BacnetDeviceStatus)64));
        var f = Assert.Single(r.Findings, x => x.Title.Contains("reports its status as"));
        Assert.Contains("vendor-specific", f.LikelyCause);
        Assert.DoesNotContain("will not accept changes", f.LikelyCause);
    }

    [Fact]
    public void Options_send_less_over_MSTP_and_keep_counts_sane()
    {
        var ip = DeviceCheckOptions.For(sharedMedium: false);
        var mstp = DeviceCheckOptions.For(sharedMedium: true);
        Assert.Equal((5, 3), (ip.ReadCount, ip.PingCount));
        Assert.Equal((3, 0), (mstp.ReadCount, mstp.PingCount));
        Assert.Equal(1, DeviceCheckOptions.For(false, 0).ReadCount);
        Assert.Equal(DeviceCheckOptions.MaxReads, DeviceCheckOptions.For(false, 500).ReadCount);
    }

    [Theory]
    [InlineData("10.0.0.5", false, "10.0.0.5:47808")]
    [InlineData("10.0.0.5:47809", false, "10.0.0.5:47809")]
    [InlineData(" 7 ", true, "7")]
    [InlineData("", false, null)]
    public void Typed_addresses_parse_for_the_medium(string text, bool mstp, string? expected)
    {
        Assert.True(DeviceCheckTarget.TryParseAddress(text, mstp, out var address, out _));
        Assert.Equal(expected, address is null ? null : AddressInfo.Describe(address));
    }

    [Theory]
    [InlineData("10.0.0", false)]
    [InlineData("fe80::1", false)]
    [InlineData("10.0.0.5", true)]
    [InlineData("255", true)]
    public void Bad_addresses_are_refused_with_a_sentence(string text, bool mstp)
    {
        Assert.False(DeviceCheckTarget.TryParseAddress(text, mstp, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void The_text_lists_steps_findings_and_lessons()
    {
        var text = Judge(Facts(PingOk, Silent, Silent, Timeouts())).ToText();
        Assert.Contains("Check of device 5001 at 10.0.0.5:47808, 2026-12-18 09:00:00", text);
        Assert.Contains("Ping 10.0.0.5: 2 of 2 replied", text);
        Assert.Contains("Who-Is sent to its address: no I-Am in 2 s", text);
        Assert.Contains("Reads (Object_Name): 0 of 3 answered, 3 timed out", text);
        Assert.Contains("[PROBLEM] Device 5001 answers ping but not BACnet", text);
        Assert.Contains("Lesson:       bacprobe lesson device-not-answering", text);
    }

    [Fact]
    public void Ping_targets_the_router_for_a_routed_device_and_nothing_on_MSTP()
    {
        Assert.Equal(("10.0.0.5", false), Target(new BacnetAddress(BacnetAddressTypes.IP, Here)));
        var routed = AddressInfo.Restore(BacnetAddressTypes.IP, 0, new BacnetAddress(BacnetAddressTypes.IP, "10.0.0.9:47808").adr, 1001, [3]);
        Assert.Equal(("10.0.0.9", true), Target(routed));
        Assert.Null(DeviceChecker.PingTargetFor(new BacnetAddress(BacnetAddressTypes.MSTP, 0, [7])));
        Assert.Null(DeviceChecker.PingTargetFor(null));

        static (string, bool)? Target(BacnetAddress a) => DeviceChecker.PingTargetFor(a) is { } t ? (t.Ip.ToString(), t.IsRouter) : null;
    }

    // --- The checker against an in-memory wire (no UDP, no ping) ---

    private static readonly DeviceCheckOptions Quick = new(3, 0, TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(100));

    [Fact]
    public async Task The_checker_times_the_IAm_and_the_reads_and_finds_a_healthy_device()
    {
        var wire = new FakeTransport();
        var from = FakeTransport.Ip(Here);
        wire.OnSend = sent =>
        {
            if (sent is { Pdu: BacnetPduTypes.PDU_TYPE_UNCONFIRMED_SERVICE_REQUEST, Service: (byte)BacnetUnconfirmedServices.SERVICE_UNCONFIRMED_WHO_IS })
                wire.Deliver(FakeTransport.IAm(5001), from);
            else if (sent.Pdu == BacnetPduTypes.PDU_TYPE_CONFIRMED_SERVICE_REQUEST)
            {
                System.IO.BACnet.Serialize.Services.DecodeReadProperty(sent.Apdu, sent.ServiceOffset, sent.Apdu.Length - sent.ServiceOffset, out _, out var property);
                var objectName = property.propertyIdentifier == (uint)BacnetPropertyIds.PROP_OBJECT_NAME;
                Task.Run(() => wire.Deliver(FakeTransport.ReadPropertyAck(sent,
                    [objectName ? new BacnetValue("AHU-1") : new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_ENUMERATED, 0u)]), from));
            }
        };
        using var svc = DiscoveryService.ForTransport(wire, timeoutMs: 500);
        svc.Start();
        var steps = new List<DeviceCheckStep>();
        var result = await svc.CreateDeviceChecker().RunAsync(new DeviceCheckTarget(5001, from), Quick, new SyncProgress(steps.Add));

        Assert.True(result.Healthy, result.ToText());
        Assert.Equal("AHU-1", result.Facts.Name);
        Assert.Equal(BacnetDeviceStatus.OPERATIONAL, result.Facts.SystemStatus);
        Assert.Equal(Here, Assert.Single(result.Facts.Directed!.Answers).Address);
        Assert.Equal(Here, Assert.Single(result.Facts.Broadcast.Answers).Address);
        Assert.Equal(3, result.Facts.Timings.Answered);
        Assert.Contains(steps, s => s is { Index: DeviceCheckText.ReadStep, State: CheckStepState.Done });
        Assert.Contains(steps, s => s is { Index: DeviceCheckText.PingStep, State: CheckStepState.Skipped });
        // The Who-Is asked for exactly that number: once to the device, once broadcast.
        var whoIs = wire.Outbox.Where(s => s.Service == (byte)BacnetUnconfirmedServices.SERVICE_UNCONFIRMED_WHO_IS).ToList();
        Assert.Equal(2, whoIs.Count);
        Assert.Equal(Here, whoIs[0].To.ToString());
        System.IO.BACnet.Serialize.Services.DecodeWhoIsBroadcast(whoIs[0].Apdu, 2, whoIs[0].Apdu.Length - 2, out var low, out var high);
        Assert.Equal((5001, 5001), (low, high));
    }

    [Fact]
    public async Task A_silent_device_stops_after_three_timeouts_in_a_row()
    {
        var wire = new FakeTransport();
        using var svc = DiscoveryService.ForTransport(wire, timeoutMs: 100);
        svc.Start();
        var result = await svc.CreateDeviceChecker().RunAsync(new DeviceCheckTarget(5001, FakeTransport.Ip(Here)), Quick with { ReadCount = 5 });

        Assert.Equal(3, result.Facts.Reads.Count);
        Assert.True(result.Facts.ReadsStoppedEarly);
        Assert.All(result.Facts.Reads, r => Assert.Equal(ReadOutcome.Timeout, r.Outcome));
        Assert.Equal("Device 5001 did not answer at all", result.Findings[0].Title);
    }

    [Fact]
    public async Task A_directed_WhoIs_to_a_routed_device_carries_its_network_and_MAC()
    {
        var wire = new FakeTransport();
        using var svc = DiscoveryService.ForTransport(wire, timeoutMs: 100);
        svc.Start();
        var router = new BacnetAddress(BacnetAddressTypes.IP, "10.0.0.9:47808");
        var routed = AddressInfo.Restore(BacnetAddressTypes.IP, 0, router.adr, 1001, [3]);
        await svc.CreateDeviceChecker().RunAsync(new DeviceCheckTarget(5001, routed), Quick with { ReadCount = 1 });

        var directed = wire.Outbox.First(s => s.Service == (byte)BacnetUnconfirmedServices.SERVICE_UNCONFIRMED_WHO_IS);
        Assert.Equal("10.0.0.9:47808", directed.To.ToString());
        Assert.Equal((ushort)1001, directed.NpduDestination?.net);
        Assert.Equal([(byte)3], directed.NpduDestination!.adr);
    }

    [Fact]
    public async Task A_typed_router_address_is_recognised_as_routed_from_the_IAm()
    {
        var wire = new FakeTransport();
        var router = FakeTransport.Ip("10.0.0.9:47808");
        // The router passes on the device's I-Am with the device's own network and MAC as its source.
        var b = new System.IO.BACnet.Serialize.EncodeBuffer();
        System.IO.BACnet.Serialize.NPDU.Encode(b, BacnetNpduControls.PriorityNormalMessage, null, new BacnetAddress(BacnetAddressTypes.MSTP, 1793, [1]));
        System.IO.BACnet.Serialize.APDU.EncodeUnconfirmedServiceRequest(b, BacnetPduTypes.PDU_TYPE_UNCONFIRMED_SERVICE_REQUEST, BacnetUnconfirmedServices.SERVICE_UNCONFIRMED_I_AM);
        System.IO.BACnet.Serialize.Services.EncodeIamBroadcast(b, 5001, 480, BacnetSegmentations.SEGMENTATION_NONE, 260);
        var iAm = b.buffer.AsSpan(0, b.offset).ToArray();
        wire.OnSend = sent =>
        {
            if (sent.Service == (byte)BacnetUnconfirmedServices.SERVICE_UNCONFIRMED_WHO_IS && sent.Pdu == BacnetPduTypes.PDU_TYPE_UNCONFIRMED_SERVICE_REQUEST)
                wire.Deliver(iAm, router);
        };
        using var svc = DiscoveryService.ForTransport(wire, timeoutMs: 100);
        svc.Start();
        var result = await svc.CreateDeviceChecker().RunAsync(new DeviceCheckTarget(5001, router), Quick with { ReadCount = 1 });

        Assert.True(result.Facts.Routed);
        Assert.StartsWith("network 1793, MAC 1", result.Facts.ReadAddress);
        Assert.DoesNotContain(result.Findings, f => f.Title.Contains("now answers from"));
        Assert.Contains("router", result.Findings.First(f => f.Title.Contains("reads time out")).LikelyCause);
    }

    [Fact]
    public async Task A_device_that_left_its_router_and_answers_directly_is_no_longer_routed()
    {
        var wire = new FakeTransport();
        var now = FakeTransport.Ip("10.0.0.7:47808");
        wire.OnSend = sent =>
        {
            if (sent is { Pdu: BacnetPduTypes.PDU_TYPE_UNCONFIRMED_SERVICE_REQUEST, Service: (byte)BacnetUnconfirmedServices.SERVICE_UNCONFIRMED_WHO_IS }
                && sent.To.ToString() != "10.0.0.9:47808")
                wire.Deliver(FakeTransport.IAm(5001), now); // only the broadcast finds it, at its new direct address
        };
        using var svc = DiscoveryService.ForTransport(wire, timeoutMs: 100);
        svc.Start();
        var wasRouted = AddressInfo.Restore(BacnetAddressTypes.IP, 0, new BacnetAddress(BacnetAddressTypes.IP, "10.0.0.9:47808").adr, 1001, [3]);
        var result = await svc.CreateDeviceChecker().RunAsync(new DeviceCheckTarget(5001, wasRouted), Quick with { ReadCount = 1 });

        Assert.Equal("10.0.0.7:47808", result.Facts.ReadAddress);
        Assert.False(result.Facts.Routed);
        Assert.DoesNotContain("router", result.Findings.First(f => f.Title.Contains("reads time out")).LikelyCause);
    }

    [Fact]
    public async Task A_cancelled_check_sends_nothing()
    {
        var wire = new FakeTransport();
        using var svc = DiscoveryService.ForTransport(wire, timeoutMs: 100);
        svc.Start();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            svc.CreateDeviceChecker().RunAsync(new DeviceCheckTarget(5001, FakeTransport.Ip(Here)), Quick, ct: cts.Token));
        Assert.Empty(wire.Outbox);
    }

    /// <summary>Progress that reports on the calling thread, so the test sees every step before RunAsync returns.</summary>
    private sealed class SyncProgress(Action<DeviceCheckStep> report) : IProgress<DeviceCheckStep>
    {
        public void Report(DeviceCheckStep value) => report(value);
    }
}
