using System.Globalization;
using System.IO.BACnet;
using System.Net;
using System.Text;
using BACprobe.Core.Learning;

namespace BACprobe.Core.Discovery;

/// <summary>Which device to check: its number, and where BACprobe expects it (null = not known, so only a broadcast can find it).</summary>
public sealed record DeviceCheckTarget(uint Instance, BacnetAddress? Address)
{
    public string? AddressText => Address is { } a ? AddressInfo.Describe(a) : null;

    public static DeviceCheckTarget Of(DiscoveredDevice device) => new(device.InstanceId, device.Address);

    /// <summary>
    /// A typed address: "ip" or "ip:port" on BACnet/IP (47808 when no port is given), or a MAC number (0-254) on an MS/TP trunk.
    /// Empty text means "no address". Returns false with a sentence for the tech when it is neither.
    /// </summary>
    public static bool TryParseAddress(string? text, bool mstp, out BacnetAddress? address, out string? error)
    {
        address = null;
        error = null;
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return true;
        if (mstp)
        {
            if (byte.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var mac) && mac < 255)
            {
                address = new BacnetAddress(BacnetAddressTypes.MSTP, 0, [mac]);
                return true;
            }
            error = $"'{text}' is not an MS/TP MAC address. On a trunk the address is the device's MAC, a number from 0 to 254.";
            return false;
        }
        var endpoint = text.Contains(':') ? text : $"{text}:{Networking.PreflightRules.BacnetPort}";
        // Four dotted numbers only: IPAddress also takes old short forms ("10.0.0" = 10.0.0.0), which would be a typo here.
        if (endpoint.Split(':')[0].Split('.').Length == 4 && IPEndPoint.TryParse(endpoint, out var ep) && ep.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && ep.Port > 0)
        {
            address = new BacnetAddress(BacnetAddressTypes.IP, $"{ep.Address}:{ep.Port}");
            return true;
        }
        error = $"'{text}' is not an IP address (or IP:port), e.g. 192.168.1.20 or 192.168.1.20:47808.";
        return false;
    }
}

/// <summary>How hard to try. Over MS/TP every request takes a turn on a shared trunk, so the check sends less there.</summary>
public sealed record DeviceCheckOptions(int ReadCount, int PingCount, TimeSpan DirectedWait, TimeSpan BroadcastWait, TimeSpan Grace)
{
    public const int DefaultIpReads = 5;
    public const int DefaultMstpReads = 3;
    public const int MaxReads = 20;

    /// <param name="sharedMedium">BACprobe is itself on an MS/TP trunk (<see cref="DiscoveryService.IsSharedMedium"/>).</param>
    /// <param name="reads">Reads asked for (null = the default for the medium); kept to 1-<see cref="MaxReads"/>.</param>
    public static DeviceCheckOptions For(bool sharedMedium, int? reads = null) => sharedMedium
        ? new(Math.Clamp(reads ?? DefaultMstpReads, 1, MaxReads), 0, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(1.5))
        : new(Math.Clamp(reads ?? DefaultIpReads, 1, MaxReads), 3, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1));
}

/// <summary>ICMP echo to the device's IP (or, for a device behind a router, the router's). One entry per try: null = no reply.</summary>
public sealed record PingFacts(string Target, bool IsRouter, IReadOnlyList<TimeSpan?> Replies, string? Error = null)
{
    public int Answered => Replies.Count(r => r is not null);
    public TimeSpan? Average => Answered == 0 ? null : TimeSpan.FromTicks((long)Replies.Where(r => r is not null).Average(r => r!.Value.Ticks));
}

/// <summary>One I-Am for the checked number: where it came from, and how long after the Who-Is went out.</summary>
public sealed record IAmHeard(string Address, TimeSpan After);

/// <summary>One Who-Is and what answered it. <see cref="SendError"/> set = it could not be sent.</summary>
public sealed record WhoIsFacts(TimeSpan Waited, IReadOnlyList<IAmHeard> Answers, string? SendError = null, string? Via = null);

public enum ReadOutcome { Answered, Timeout, Refused }

/// <summary>One timed read. A refusal ("Error from device ...") is an answer: the device is there and talking.</summary>
public sealed record ReadTry(ReadOutcome Outcome, TimeSpan Elapsed, string? Error = null)
{
    /// <summary>Sorts an exception from a read: silence (<see cref="BacnetFailure.IsTimeout"/>) or the device saying no.</summary>
    public static ReadTry Failed(Exception ex, TimeSpan elapsed) =>
        BacnetFailure.IsTimeout(ex) ? new(ReadOutcome.Timeout, elapsed, ex.Message) : new(ReadOutcome.Refused, elapsed, ex.Message);
}

/// <summary>Round-trip statistics over the reads that got an answer (a refusal is a round trip too).</summary>
public sealed record ReadTimings(int Tried, int Answered, int Refused, int Timeouts, TimeSpan? Min, TimeSpan? Average, TimeSpan? Max)
{
    public static ReadTimings From(IReadOnlyList<ReadTry> tries)
    {
        var times = tries.Where(t => t.Outcome != ReadOutcome.Timeout).Select(t => t.Elapsed).ToList();
        return new(tries.Count,
            tries.Count(t => t.Outcome == ReadOutcome.Answered),
            tries.Count(t => t.Outcome == ReadOutcome.Refused),
            tries.Count(t => t.Outcome == ReadOutcome.Timeout),
            times.Count == 0 ? null : times.Min(),
            times.Count == 0 ? null : TimeSpan.FromTicks((long)times.Average(t => t.Ticks)),
            times.Count == 0 ? null : times.Max());
    }

    /// <summary>The device said something to at least one read (an answer or a refusal).</summary>
    public bool Talked => Answered + Refused > 0;
}

/// <summary>Everything one check measured. Pure data; <see cref="DeviceCheckVerdict.Judge"/> turns it into findings.</summary>
public sealed record DeviceCheckFacts
{
    public required uint Instance { get; init; }
    /// <summary>Where BACprobe expected the device (the scan's address, or one typed in); null = not known.</summary>
    public string? ExpectedAddress { get; init; }
    /// <summary>The device is behind a BACnet router (its own network is not this PC's).</summary>
    public bool Routed { get; init; }
    /// <summary>BACprobe is on an MS/TP trunk itself.</summary>
    public bool SharedMedium { get; init; }
    /// <summary>Null when no ping was possible (MS/TP, or no IP address known).</summary>
    public PingFacts? Ping { get; init; }
    /// <summary>The Who-Is sent straight to the expected address; null when no address was known.</summary>
    public WhoIsFacts? Directed { get; init; }
    public required WhoIsFacts Broadcast { get; init; }
    /// <summary>Where the reads went; null when there was nowhere to send them (no address known and no I-Am).</summary>
    public string? ReadAddress { get; init; }
    public IReadOnlyList<ReadTry> Reads { get; init; } = [];
    /// <summary>The reads stopped early after <see cref="BacnetFailure.MaxTimeoutsInARow"/> timeouts in a row.</summary>
    public bool ReadsStoppedEarly { get; init; }
    public string? Name { get; init; }
    /// <summary>The Device object's System_Status, when it could be read.</summary>
    public BacnetDeviceStatus? SystemStatus { get; init; }

    public ReadTimings Timings => ReadTimings.From(Reads);

    /// <summary>Every distinct address an I-Am for this number came from, directed first.</summary>
    public IReadOnlyList<string> HeardFrom =>
        [.. (Directed?.Answers ?? []).Concat(Broadcast.Answers).Select(a => a.Address).Distinct(StringComparer.Ordinal)];

    /// <summary>The device's name in sentences: "AHU-1 (device 5001)" or "device 5001".</summary>
    public string Label => Name is { Length: > 0 } n ? $"{n} (device {Instance})" : $"device {Instance}";
}

/// <summary>The outcome of a check: the facts, the findings worst first, and one line to sum it up.</summary>
public sealed record DeviceCheckResult(DeviceCheckFacts Facts, IReadOnlyList<NetworkFinding> Findings, DateTime CheckedAt)
{
    /// <summary>Nothing worse than Info: the exit code is 0 and the summary says it answers normally.</summary>
    public bool Healthy => Findings.All(f => f.Severity == FindingSeverity.Info);

    public string Summary => Healthy
        ? $"{Capitalise(Facts.Label)} is reachable and answering normally{TimingClause(Facts.Timings)}."
        : $"Problem found: {Findings.OrderByDescending(f => f.Severity).First().Title}.";

    private static string TimingClause(ReadTimings t) => t.Average is { } avg ? $" ({DeviceCheckText.Ms(avg)} average over {t.Answered + t.Refused} reads)" : "";

    internal static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>The whole result as plain text: for the command line and the window's Copy button.</summary>
    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Check of {Facts.Label}{(Facts.ExpectedAddress is { } a ? $" at {a}" : "")}, {CheckedAt:yyyy-MM-dd HH:mm:ss}");
        foreach (var line in DeviceCheckText.StepLines(Facts)) sb.AppendLine($"  {line.Title}: {line.Detail}");
        sb.AppendLine();
        sb.AppendLine(Summary);
        // The same layout as every command-line finding (Program.PrintFindings), so a pasted check reads like the CLI's.
        foreach (var f in Findings)
        {
            var tag = f.Severity switch { FindingSeverity.Problem => "PROBLEM", FindingSeverity.Warning => "WARNING", _ => "NOTE" };
            sb.AppendLine($"  [{tag}] {f.Title}");
            if (f.Detail.Length > 0) sb.AppendLine($"            {f.Detail}");
            sb.AppendLine($"            Likely cause: {f.LikelyCause}");
            sb.AppendLine($"            Next step:    {f.NextStep}");
            if (Lessons.ForFinding(f) is { } lesson) sb.AppendLine($"            Lesson:       bacprobe lesson {lesson.Id}");
        }
        return sb.ToString().TrimEnd();
    }
}

public enum CheckStepState { Waiting, Running, Done, Skipped }

/// <summary>One line of the live step list: what is being tried and, once done, what came of it.</summary>
public sealed record DeviceCheckStep(int Index, string Title, CheckStepState State, string Detail);

/// <summary>The words for each step, shared by the window, the command line and the copied text.</summary>
public static class DeviceCheckText
{
    public const int PingStep = 0, DirectedStep = 1, BroadcastStep = 2, ReadStep = 3, StepCount = 4;

    public static string Ms(TimeSpan t) => t.TotalMilliseconds < 1 ? "<1 ms" : $"{t.TotalMilliseconds:0} ms";

    public static string StepTitle(int index, DeviceCheckFacts? f = null) => index switch
    {
        PingStep => f?.Ping is { } p ? (p.IsRouter ? $"Ping its router {p.Target}" : $"Ping {p.Target}") : "Ping",
        DirectedStep => "Who-Is sent to its address", // the address itself is in the detail (a routed one is too long for a title)
        BroadcastStep => f?.Broadcast.Via is { } via ? $"Who-Is broadcast (and through BBMD {via})" : "Who-Is broadcast",
        _ => "Reads (Object_Name)",
    };

    public static string PingDetail(DeviceCheckFacts f)
    {
        if (f.Ping is not { } p)
            return f.SharedMedium ? "skipped: this connection is MS/TP, which has no ping" : "skipped: no IP address known for it";
        if (p.Error is { } err && p.Answered == 0) return $"could not ping: {err}";
        var times = string.Join(", ", p.Replies.Select(r => r is { } t ? Ms(t) : "no reply"));
        var hint = p.Answered == 0 ? ". Many controllers ignore ping, so on its own this proves nothing" : "";
        return $"{p.Answered} of {p.Replies.Count} replied ({times}){hint}";
    }

    public static string WhoIsDetail(WhoIsFacts? w, string? expected, bool directed)
    {
        if (w is null) return "skipped: no address was given for it";
        if (w.SendError is { } e) return $"could not send: {e}";
        if (w.Answers.Count == 0) return $"no I-Am in {w.Waited.TotalSeconds:0.#} s{(directed && expected is not null ? $" (sent to {expected})" : "")}";
        return string.Join("; ", w.Answers.Select(a =>
            $"I-Am from {a.Address} after {Ms(a.After)}{(directed || expected is null || a.Address == expected || a.Address.EndsWith($"(via {expected})", StringComparison.Ordinal) ? "" : " (not where it was expected)")}"));
    }

    public static string ReadDetail(DeviceCheckFacts f)
    {
        if (f.ReadAddress is null) return "skipped: nowhere to send them (no address known and no I-Am)";
        var t = f.Timings;
        var sb = new StringBuilder($"{t.Answered} of {t.Tried} answered");
        if (t.Refused > 0) sb.Append($", {t.Refused} refused");
        if (t.Timeouts > 0) sb.Append($", {t.Timeouts} timed out");
        if (t.Average is { } avg) sb.Append($"; min {Ms(t.Min!.Value)}, average {Ms(avg)}, max {Ms(t.Max!.Value)}");
        if (f.ReadsStoppedEarly) sb.Append($"; stopped after {BacnetFailure.MaxTimeoutsInARow} timeouts in a row");
        if (f.ReadAddress != f.ExpectedAddress) sb.Append($" (sent to {f.ReadAddress})");
        if (f.SystemStatus is { } s) sb.Append($". System status: {StatusName(s)}");
        return sb.ToString();
    }

    public static IReadOnlyList<DeviceCheckStep> StepLines(DeviceCheckFacts f) =>
    [
        new(PingStep, StepTitle(PingStep, f), f.Ping is null ? CheckStepState.Skipped : CheckStepState.Done, PingDetail(f)),
        new(DirectedStep, StepTitle(DirectedStep, f), f.Directed is null ? CheckStepState.Skipped : CheckStepState.Done,
            WhoIsDetail(f.Directed, f.ExpectedAddress, directed: true)),
        new(BroadcastStep, StepTitle(BroadcastStep, f), CheckStepState.Done, WhoIsDetail(f.Broadcast, f.ExpectedAddress, directed: false)),
        new(ReadStep, StepTitle(ReadStep, f), f.ReadAddress is null ? CheckStepState.Skipped : CheckStepState.Done, ReadDetail(f)),
    ];

    public static string StatusName(BacnetDeviceStatus s) => s switch
    {
        BacnetDeviceStatus.OPERATIONAL => "operational",
        BacnetDeviceStatus.OPERATIONAL_READONLY => "operational, read-only",
        BacnetDeviceStatus.DOWNLOAD_REQUIRED => "download required",
        BacnetDeviceStatus.DOWNLOAD_IN_PROGRESS => "download in progress",
        BacnetDeviceStatus.NON_OPERATIONAL => "non-operational",
        BacnetDeviceStatus.BACKUP_IN_PROGRESS => "backup in progress",
        _ => $"status {(int)s}",
    };
}
