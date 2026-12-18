using System.IO.BACnet;

namespace BACprobe.Core.Discovery;

/// <summary>
/// Turns what a device check measured into plain-English findings, each with a likely cause and a next step. Pure, so every case
/// is tested without a network. Titles are matched to lessons by <see cref="Learning.Lessons.ForFinding"/>.
/// </summary>
public static class DeviceCheckVerdict
{
    /// <summary>Slower than this on average, over plain BACnet/IP (no router, no MS/TP), is worth a note: a healthy one answers in tens of ms.</summary>
    public static readonly TimeSpan SluggishOnIp = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Where to send the reads: the expected address, unless the device answered only from somewhere else (it moved, so that is where
    /// it is now). With no address known, the first I-Am's. Null = nowhere to send them.
    /// </summary>
    public static string? ReadTarget(string? expected, IReadOnlyList<string> heardFrom) =>
        expected is not null && (heardFrom.Count == 0 || heardFrom.Contains(expected)) ? expected : heardFrom.Count > 0 ? heardFrom[0] : expected;

    public static DeviceCheckResult Judge(DeviceCheckFacts f, DateTime? checkedAt = null)
    {
        var list = new List<NetworkFinding>();
        var n = f.Instance;
        // Titles say "Device n", never the device's own name: lessons are matched on the title, and a name could match the wrong one.
        var who = $"Device {n}";
        var heard = f.HeardFrom;
        var t = f.Timings;
        var pingOk = f.Ping is { Answered: > 0 };
        var readsTried = f.ReadAddress is not null && t.Tried > 0;
        var slowMedium = f.SharedMedium || f.Routed;
        // Every read refused because there is no Device object with this number there: what answered is some other device.
        var notThisDevice = t is { Answered: 0, Refused: > 0 } && f.Reads.Any(r => Says(r, "UNKNOWN_OBJECT"));
        // Rejected as an unknown service: whatever answered does not do ReadProperty (a router or gateway answering for the device).
        var rejected = t is { Answered: 0, Refused: > 0 } && !notThisDevice && f.Reads.Any(r => Says(r, "UNRECOGNIZED_SERVICE"));

        // Several addresses for one number: the most serious thing a check can find, and it explains odd answers below.
        // One answer direct and one through a router may be one device reachable two ways: say so instead of calling it a duplicate.
        var twoWays = heard.Count > 1 && heard.Any(IsRoutedText) && heard.Any(h => !IsRoutedText(h));
        if (twoWays)
            list.Add(new(FindingSeverity.Warning, $"Device {n} answers from {heard.Count} places",
                $"I-Am for device {n} came from {string.Join(" and ", heard)}: at least one directly and one through a router.",
                "Either one device is reachable two ways (directly, and through a router that also lists it), or two devices share the number.",
                "Check whether the router's network really holds a device with this number. If it does, give one of them a new number; " +
                "if not, the router is passing on this device's own I-Am, which is harmless."));
        else if (heard.Count > 1)
            list.Add(new(FindingSeverity.Problem, $"Device number {n} is used by {heard.Count} devices",
                $"I-Am for device {n} came from {string.Join(" and ", heard)}.",
                "Two controllers were given the same device number: usually a replaced or cloned controller, or a copied database. " +
                "(Less often, one device is reachable by two paths and is being heard twice.)",
                "Find which controller is the odd one out and give it a unique device number. Until then, tools may talk to either one."));

        // (An address typed as the router's own, for a device behind it, is not a move: the I-Am names the router it came through.)
        if (f.ExpectedAddress is { } expected && heard.Count > 0 && !heard.Contains(expected)
            && !heard.All(h => h.EndsWith($"(via {expected})", StringComparison.Ordinal)))
            list.Add(new(FindingSeverity.Warning, $"Device {n} now answers from {string.Join(" and ", heard)}",
                $"BACprobe expected it at {expected}, but every I-Am for device {n} came from elsewhere.",
                "The controller got a new address (DHCP, a replaced controller, a changed MAC switch), or the address typed in is wrong.",
                "Scan again so BACprobe uses the new address. If the front end binds by address, update it there too."));

        if (heard.Count == 0 && notThisDevice)
        {
            list.Add(NotThisDevice(f, " No I-Am for that number came back to the Who-Is either."));
            return Done(f, list, checkedAt);
        }

        if (heard.Count == 0 && !t.Talked)
        {
            list.Add(NothingAnswered(f, pingOk, who));
            return Done(f, list, checkedAt);
        }

        if (heard.Count == 0)
            list.Add(new(FindingSeverity.Warning, $"Device {n} answers reads but not Who-Is",
                $"Reads sent to {f.ReadAddress} were answered, but no I-Am came back to the Who-Is{(f.Directed is null ? "" : " sent to it or the")} broadcast.",
                "Broadcasts do not reach it, or its I-Am does not reach this PC: it is on another subnet with no BBMD or foreign-device " +
                "registration in between, a BBMD table is missing an entry, or the device answers with an I-Am broadcast on its own subnet only. " +
                "A device muted with \"disable initiation\" may also stay quiet.",
                "Normal scans will miss it. Register with that subnet's BBMD (Scan options), check the BBMD's tables (Tools > Check BBMD), " +
                "or keep it in a saved job so it is reached by address."));
        else
        {
            var directedHeard = f.Directed is { Answers.Count: > 0 };
            var broadcastHeard = f.Broadcast.Answers.Count > 0;
            var moved = f.ExpectedAddress is { } e && !heard.Contains(e) && !heard.All(h => h.EndsWith($"(via {e})", StringComparison.Ordinal));
            if (directedHeard && !broadcastHeard && f.Broadcast.SendError is null)
                list.Add(new(FindingSeverity.Warning, $"Device {n} answers a Who-Is sent to it, but not a broadcast one",
                    $"The Who-Is sent to {f.ExpectedAddress} was answered; the broadcast{(f.Broadcast.Via is { } via ? $" (also sent through BBMD {via})" : "")} was not.",
                    "Broadcasts from this PC do not reach it: it is on another subnet, and no BBMD forwards to it (or this PC is not registered " +
                    "as a foreign device with one), or a switch or firewall drops broadcasts.",
                    "A normal scan will miss it. Register with a BBMD on its subnet (Scan options), and check the BBMD tables with Tools > Check BBMD."));
            // A router's own IP typed for a device behind it: the directed Who-Is went to the router with no network number, and a real
            // router answers that only for itself, so silence there says nothing about the device.
            else if (f.Directed is { Answers.Count: 0, SendError: null } && broadcastHeard && !moved && !OnlyViaExpected(f))
                list.Add(new(FindingSeverity.Info, $"Device {n} did not answer a Who-Is sent to its address",
                    $"It answered the broadcast Who-Is, but not the one sent straight to it within {f.Directed.Waited.TotalSeconds:0.#} s. " +
                    "(An I-Am that came later than that is counted under the broadcast: the two cannot be told apart.)",
                    "Some controllers only answer broadcast Who-Is; nothing is wrong as long as scans find it.",
                    "Nothing to fix unless a front end looks for it with a directed Who-Is."));

            if (readsTried && !t.Talked)
                list.Add(new(FindingSeverity.Problem, $"Device {n} answers Who-Is, but its reads time out",
                    $"{t.Timeouts} read{(t.Timeouts == 1 ? "" : "s")} of Object_Name sent to {f.ReadAddress} got no answer" +
                    $"{(f.ReadsStoppedEarly ? $" (stopped after {BacnetFailure.MaxTimeoutsInARow} in a row)" : "")}, although the device announced itself.",
                    f.Routed
                        ? "The router passes broadcasts but not the requests or their answers: a router that cannot reach the device's trunk, a wrong " +
                          "network number or MAC behind it, or a trunk too busy to answer in time. Also an overloaded controller."
                        : "An overloaded or half-started controller, a firewall or NAT that lets broadcasts through but not answers to this PC's port, " +
                          "or (for bigger reads) a device whose answers do not fit its message size.",
                    f.Routed
                        ? "Check the router's routing table and the trunk behind it (MS/TP monitor). Try again when the trunk is quieter."
                        : "Wait a minute and run the check again. If reads keep failing, restart the controller or check the firewall between this PC and it."));
        }

        if (readsTried && t.Talked)
        {
            if (t.Timeouts > 0)
                list.Add(new(FindingSeverity.Warning, $"Device {n} missed {t.Timeouts} of {t.Tried} reads",
                    $"{t.Answered + t.Refused} answered and {t.Timeouts} got no answer within the timeout.",
                    slowMedium
                        ? "A busy MS/TP trunk (the token comes round too slowly), noise or a bad connection on the trunk, or an overloaded controller."
                        : "A flaky link (Wi-Fi, a bad cable or switch port), an overloaded controller, or a network that drops packets.",
                    slowMedium
                        ? "Run the check again. If it keeps losing reads, listen to the trunk with the MS/TP monitor for damaged frames and token problems."
                        : "Run the check again. If it keeps losing reads, check the cable and switch port, and how busy the controller is."));

            if (t.Answered == 0 && t.Refused > 0)
            {
                if (notThisDevice) list.Add(NotThisDevice(f, ""));
                else if (rejected && f.Routed)
                    list.Add(new(FindingSeverity.Problem, $"The router rejects reads for device {n}",
                        $"Every read sent to {f.ReadAddress} came back as \"unrecognized service\", although the device's I-Am came through.",
                        "The router (or gateway) passes the device's I-Am on but answers reads itself instead of forwarding them: it cannot reach " +
                        "that network, is set up wrongly, or (a gateway) shows the device without mapping its points.",
                        $"Check the router's routing table or the gateway's mapping for network {AddressInfoNetwork(f)}, and the trunk behind it."));
                else if (rejected)
                    list.Add(new(FindingSeverity.Problem, $"Device {n} rejects reads as an unknown service",
                        $"Every read sent to {f.ReadAddress} came back as \"unrecognized service\".",
                        "What answers at that address does not do ReadProperty, so it is not acting as a normal BACnet device: a router or gateway " +
                        "answering for something behind it, or a controller in a boot or fault mode.",
                        "Check what is at that address (its web page or vendor tool), then scan again."));
                else
                    list.Add(new(FindingSeverity.Warning, $"Device {n} refuses to be read",
                        $"Every read was answered with a refusal: {f.Reads.First(r => r.Outcome == ReadOutcome.Refused).Error}",
                        "The controller is up but will not serve reads: it may be starting up, locked, or need a password for this.",
                        "Wait a minute and try again. If it keeps refusing, look at the controller's own status page or tool."));
            }

            if (t.Average is { } avg)
            {
                if (avg >= DeviceHealth.SlowResponse)
                    list.Add(new(FindingSeverity.Warning, $"{who} is slow to answer",
                        $"Reads took {DeviceCheckText.Ms(avg)} on average (min {DeviceCheckText.Ms(t.Min!.Value)}, max {DeviceCheckText.Ms(t.Max!.Value)}). " +
                        $"BACprobe calls a device slow at {DeviceHealth.SlowResponse.TotalSeconds:0} s{(slowMedium ? ", which is slow even for MS/TP" : "")}.",
                        slowMedium
                            ? "A busy MS/TP trunk (many masters, a long token loop, a low baud rate), or an overloaded controller."
                            : "An overloaded controller, a weak link (Wi-Fi, a long router path), or many tools reading it at once.",
                        slowMedium
                            ? "Listen to the trunk with the MS/TP monitor (token loop time, bus load, baud rate) and check how busy the controller is."
                            : "Check how busy the controller is and the network path to it; run the check again on its own."));
                else if (t.Max is { } max && max >= DeviceHealth.SlowResponse)
                    list.Add(new(FindingSeverity.Info, $"{who} is sometimes slow to answer",
                        $"Most reads were quick ({DeviceCheckText.Ms(avg)} on average), but one took {DeviceCheckText.Ms(max)}.",
                        slowMedium ? "Normal now and then on a busy MS/TP trunk." : "A moment of load on the controller or the network.",
                        "Nothing to fix unless it keeps happening."));
                else if (!slowMedium && avg >= SluggishOnIp)
                    list.Add(new(FindingSeverity.Info, $"{who} answers more slowly than usual for BACnet/IP",
                        $"Reads took {DeviceCheckText.Ms(avg)} on average. A healthy BACnet/IP controller usually answers in under 100 ms.",
                        "A busy controller, or a slow link on the way (Wi-Fi, VPN).",
                        "Nothing urgent. If it gets worse, check the controller's load and the network path."));
            }
        }

        if (f.SystemStatus is { } status and not BacnetDeviceStatus.OPERATIONAL)
        {
            var (severity, cause, next) = status switch
            {
                BacnetDeviceStatus.DOWNLOAD_REQUIRED => (FindingSeverity.Problem,
                    "The controller has lost or never had its program or database.", "Download its program with the vendor's tool."),
                BacnetDeviceStatus.DOWNLOAD_IN_PROGRESS => (FindingSeverity.Warning,
                    "Someone is loading a program or database into it right now.", "Wait for the download to finish, then check again."),
                BacnetDeviceStatus.NON_OPERATIONAL => (FindingSeverity.Problem,
                    "The controller says it is not running: a fault, a failed program, or it is stopped on purpose.",
                    "Look at the controller's own status (LEDs, vendor tool). A restart may help once the cause is known."),
                BacnetDeviceStatus.BACKUP_IN_PROGRESS => (FindingSeverity.Info,
                    "Someone is backing it up right now.", "Nothing to do; it should go back to operational when the backup ends."),
                BacnetDeviceStatus.OPERATIONAL_READONLY => (FindingSeverity.Info,
                    "The controller is running but will not accept changes.", "Nothing to fix unless you need to write to it."),
                _ => (FindingSeverity.Info, "The controller reports a status that is not part of the standard list (vendor-specific).",
                    "Look the value up in the vendor's documentation or tool if the controller misbehaves."),
            };
            list.Add(new(severity, $"{who} reports its status as {DeviceCheckText.StatusName(status)}",
                "From its System_Status property.", cause, next));
        }

        // Only when the IP pinged is the one BACnet answered from (or the router it came through): a device that moved was pinged at
        // its old address, which says nothing about the new one.
        if (f.Ping is { Answered: 0 } p && p.Error is null && (heard.Count > 0 || t.Talked) && PingedWhereItAnswered(f, p))
            list.Add(new(FindingSeverity.Info, $"{(p.IsRouter ? $"The router {p.Target}" : $"Device {n}")} does not answer ping",
                "BACnet works, so this only means ICMP (ping) is blocked or switched off.",
                "Many controllers, routers and firewalls ignore ping on purpose.",
                "Nothing to fix. Do not use ping alone to decide whether a controller is up."));

        if (list.All(x => x.Severity == FindingSeverity.Info))
            list.Insert(0, new(FindingSeverity.Info, $"{who} is answering normally",
                Healthy(f, t), "Nothing wrong was found.",
                "If a front end still shows it offline, look at the front end's own settings for this device (address, device number, polling)."));

        return Done(f, list, checkedAt);
    }

    /// <summary>The address for 'bacprobe unmute --address': the expected ip:port when known (the port matters), else the pinged IP.</summary>
    private static string UnmuteAddress(DeviceCheckFacts f) =>
        f.ExpectedAddress is { } a && System.Net.IPEndPoint.TryParse(a, out _) ? a : f.Ping!.Target;

    private static bool IsRoutedText(string address) => address.StartsWith("network ", StringComparison.Ordinal);

    /// <summary>Every I-Am came through the router at the expected address: the address typed was the router's own.</summary>
    private static bool OnlyViaExpected(DeviceCheckFacts f) =>
        f.ExpectedAddress is { } e && f.HeardFrom.Count > 0 && !f.HeardFrom.Contains(e)
        && f.HeardFrom.All(h => h.EndsWith($"(via {e})", StringComparison.Ordinal));

    /// <summary>The IP of an address as Describe writes it: "10.0.0.5:47808", or the router's for "network 1001, MAC 3 (via 10.0.0.9:47808)".</summary>
    internal static string? HostOf(string address)
    {
        var at = address.LastIndexOf("(via ", StringComparison.Ordinal);
        var ip = at >= 0 ? address[(at + 5)..].TrimEnd(')') : address;
        return System.Net.IPEndPoint.TryParse(ip, out var ep) ? ep.Address.ToString() : null;
    }

    private static bool PingedWhereItAnswered(DeviceCheckFacts f, PingFacts p)
    {
        IReadOnlyList<string> answeredFrom = f.ReadAddress is { } r && f.Timings.Talked ? [r] : f.HeardFrom;
        return answeredFrom.Any(a => HostOf(a) == p.Target);
    }

    private static bool Says(ReadTry r, string code) => r.Error?.Contains(code, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>"1001" from "network 1001, MAC 3 (via ...)": the device's own network, for advice about the router.</summary>
    private static string AddressInfoNetwork(DeviceCheckFacts f) =>
        f.ReadAddress is { } a && a.StartsWith("network ", StringComparison.Ordinal) ? a[8..].Split(',')[0] : "behind it";

    private static NetworkFinding NotThisDevice(DeviceCheckFacts f, string more) =>
        new(FindingSeverity.Problem, $"The device at {f.ReadAddress} is not device {f.Instance}",
            $"It answered, but says it has no Device object {f.Instance}.{more}",
            "The address belongs to another controller (a different device number), or the number or address typed in is wrong.",
            "Scan to see which number answers from that address, or check the number on the controller itself.");

    private static string Healthy(DeviceCheckFacts f, ReadTimings t)
    {
        var parts = new List<string>();
        if (t.Average is { } avg)
            parts.Add($"{t.Answered + t.Refused} of {t.Tried} reads answered in {DeviceCheckText.Ms(avg)} on average " +
                      $"(min {DeviceCheckText.Ms(t.Min!.Value)}, max {DeviceCheckText.Ms(t.Max!.Value)})" +
                      (f.SharedMedium ? ", which is normal for MS/TP" : f.Routed ? ", which is normal behind a router (often an MS/TP trunk)" : ""));
        if (f.HeardFrom.Count == 1) parts.Add($"it answers Who-Is from {f.HeardFrom[0]}");
        return parts.Count == 0 ? "" : DeviceCheckResult.Capitalise(string.Join("; ", parts)) + ".";
    }

    private static NetworkFinding NothingAnswered(DeviceCheckFacts f, bool pingOk, string who)
    {
        var n = f.Instance;
        var noReads = f.ReadAddress is null ? "" : $", and {f.Timings.Timeouts} read{(f.Timings.Timeouts == 1 ? "" : "s")} sent to {f.ReadAddress} got no answer";
        var asked = $"No I-Am came back to the Who-Is{(f.Directed is null ? "" : " sent to it or the")} broadcast{noReads}.";
        if (pingOk && f.Ping!.IsRouter)
            return new(FindingSeverity.Problem, $"Device {n} does not answer BACnet, though its router answers ping",
                $"{asked} The router {f.Ping.Target} it sits behind answers ping, so the IP path to the router is fine.",
                "The device is off or its trunk is down, its network number or MAC behind the router changed, or the router has stopped routing.",
                "Check the device's power and the trunk behind the router (MS/TP monitor on that trunk), and the router's routing table.");
        if (pingOk)
            return new(FindingSeverity.Problem, $"Device {n} answers ping but not BACnet",
                $"{asked} Its IP address {f.Ping!.Target} answers ping, so the network path is fine.",
                "BACnet is not reaching the controller's program: a different UDP port than 47808, a firewall that blocks UDP 47808, BACnet/IP " +
                "switched off in its settings, a program that is not running, or a device muted with DeviceCommunicationControl.",
                $"Check the controller's BACnet/IP port and settings. If someone muted it, un-mute it (Device actions, or " +
                $"'bacprobe unmute --device {n} --address {UnmuteAddress(f)}'). Check any firewall between this PC and it.");
        if (f.SharedMedium)
            return new(FindingSeverity.Problem, $"Device {n} did not answer at all",
                asked,
                "It is off, unplugged from the trunk, set to another MAC or baud rate, or its device number is not the one asked for.",
                "Check its power and trunk wiring, its MAC and baud settings, and listen to the trunk with the MS/TP monitor to see whether it takes the token.");
        var pingNote = f.Ping is { } p
            ? p.Error is not null ? $" Ping could not be sent: {p.Error}."
            : p.IsRouter ? $" Its router {p.Target} (the IP it is reached through; the device itself has no IP) did not answer ping either."
            : $" Its IP {p.Target} did not answer ping either."
            : "";
        return new(FindingSeverity.Problem, $"Device {n} did not answer at all",
            asked + pingNote,
            f.Routed
                ? "The router or the device behind it is off, or the network between this PC and the router is down."
                : f.Ping is null
                    ? "It is off or unplugged, it has another device number, or it is on a network this PC cannot reach."
                    : "It is off or unplugged, has another IP address, or is on a network this PC cannot reach (wrong subnet, VLAN or VPN). " +
                      "Many controllers ignore ping, so that alone is not proof.",
            f.Routed
                ? "Check the router's power, network cable and link lights first, then the trunk behind it (MS/TP monitor) and the device's power."
                : f.ExpectedAddress is null
                ? "Check the device number, then scan to see what answers. Check the controller's power and network cable."
                : "Check the controller's power, network cable and link lights, and that its address has not changed (scan again).");
    }

    private static DeviceCheckResult Done(DeviceCheckFacts f, List<NetworkFinding> list, DateTime? at) =>
        new(f, [.. list.OrderByDescending(x => x.Severity)], at ?? DateTime.Now);
}
