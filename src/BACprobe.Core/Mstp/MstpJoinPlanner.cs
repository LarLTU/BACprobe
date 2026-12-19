using System.IO.BACnet;
using BACprobe.Core.Discovery;

namespace BACprobe.Core.Mstp;

/// <summary>
/// Whether it is safe to join a live MS/TP trunk as a master, and at which address. Joining TRANSMITS on the building's trunk
/// (it answers Poll For Master, takes the token and passes it on), so a wrong MAC, a noisy bus or a slow adapter can disturb real
/// equipment. <see cref="CanJoin"/> is false whenever there is a reason not to.
/// </summary>
public sealed record MstpJoinPlan(bool CanJoin, byte Mac, byte MaxMaster, IReadOnlyList<NetworkFinding> Notes, DateTimeOffset SurveyedAt = default)
{
    /// <summary>
    /// How long a listen stays good for joining. The survey is what makes the MAC and the trunk safe; minutes later a device
    /// may have been powered up on that MAC, or the trunk may have become noisy. Two minutes is enough to read the plan and type JOIN.
    /// </summary>
    public static readonly TimeSpan ValidFor = TimeSpan.FromMinutes(2);

    /// <summary>The reasons not to join (Problem), then cautions (Warning), then what will happen (Info).</summary>
    public IReadOnlyList<NetworkFinding> Refusals => [.. Notes.Where(n => n.Severity == FindingSeverity.Problem)];

    public bool IsExpired(DateTimeOffset now) => now - SurveyedAt > ValidFor;

    /// <summary>Why an old listen is not used to join, with a likely cause and a next step.</summary>
    public string ExpiredText(DateTimeOffset now)
    {
        var age = now - SurveyedAt;
        var ageText = age.TotalMinutes >= 2 ? $"{age.TotalMinutes:0} minutes" : $"{age.TotalSeconds:0} seconds";
        return $"Not joining: the trunk was last listened to {ageText} ago, and a listen is only trusted for {ValidFor.TotalMinutes:0} minutes. " +
               "Likely cause: time passed between listening and joining, and a device could have been powered up on the chosen MAC since. " +
               "Next step: listen again, then join straight after. Nothing was transmitted.";
    }
}

public static class MstpJoinPlanner
{
    /// <summary>A master address is 0-127. 128-254 are slaves, 255 is broadcast.</summary>
    public const byte HighestMasterMac = 127;

    /// <summary>Enough good frames to be sure this is a live MS/TP trunk at this baud rate and not noise.</summary>
    public const int MinFramesHeard = 20;

    /// <summary>Spare addresses BACprobe looks at above the highest master it heard (see <see cref="MaxMasterFor"/>).</summary>
    public const int MaxMasterMargin = 4;

    /// <summary>How long the library waits for an answer to each Poll For Master (fixed in BACnet.Serial).</summary>
    public static TimeSpan PollWait => TimeSpan.FromMilliseconds(BacnetMstpProtocolTransport.T_USAGE_TIMEOUT);

    /// <summary>
    /// The Max_Master BACprobe joins with: the highest master heard TRANSMITTING (never below BACprobe's own MAC), plus
    /// <see cref="MaxMasterMargin"/>, capped at 127.
    /// Not 127: on its first token the library looks for the next master by polling every address after its own, waiting
    /// <see cref="PollWait"/> for each, so with 127 it can hold the token for about 12 s while the whole ring waits.
    /// Not "the highest address polled": a master whose own Max_Master is 127 polls every free address up to 127 over time,
    /// so on many trunks that would be 127 again. Polls only show a lower bound of the other masters' settings anyway.
    /// The cost of the margin: a master above it that stayed silent during the listen is not looked for while BACprobe is on.
    /// </summary>
    public static byte MaxMasterFor(byte mac, int highestMasterHeard) =>
        (byte)Math.Min(HighestMasterMac, Math.Max(mac, highestMasterHeard) + MaxMasterMargin);

    /// <summary>
    /// Empty addresses BACprobe polls on its first turn before it finds the next master: every address after its own, wrapping
    /// past <paramref name="maxMaster"/> to 0, up to the first master.
    /// </summary>
    public static int FirstTurnPolls(byte mac, byte maxMaster, IReadOnlyCollection<byte> masters)
    {
        var polls = 0;
        for (var ps = (mac + 1) % (maxMaster + 1); ps != mac; ps = (ps + 1) % (maxMaster + 1))
        {
            if (masters.Contains((byte)ps)) return polls;
            polls++;
        }
        return polls; // nobody else: BACprobe would be the sole master
    }

    public const double RefuseErrorRate = 0.05;
    public const double WarnErrorRate = 0.01;

    /// <summary>
    /// Decide from a passive survey of the trunk. <paramref name="requestedMac"/> null means "pick one for me".
    /// <paramref name="latencyMs"/> is the adapter's USB latency timer (see <see cref="FtdiLatency"/>), or null when it could not be
    /// read (not an FTDI adapter, or the registry entry was not found).
    /// </summary>
    public static MstpJoinPlan Plan(MstpSnapshot survey, int baud, byte? requestedMac, int? latencyMs, DateTimeOffset? surveyedAt = null)
    {
        var notes = new List<NetworkFinding>();
        void No(string title, string detail, string cause, string next) => notes.Add(new(FindingSeverity.Problem, title, detail, cause, next));

        // Only an address that transmitted (or was handed the token) is taken. Masters poll every free address looking for
        // newcomers, so an address that was only polled is exactly the kind BACprobe can use.
        var inUse = survey.Nodes.Where(n => n.FramesSent > 0 || n.TokensReceived > 0).ToList();
        var masters = inUse.Where(n => n.Role == "master" && n.FramesSent > 0).Select(n => n.Mac).ToList();
        var seen = inUse.Select(n => n.Mac).ToHashSet();
        var attempts = survey.Frames + survey.Errors;
        var errorRate = attempts == 0 ? 0 : (double)survey.Errors / attempts;

        if (survey.Frames < MinFramesHeard)
            No("Not enough MS/TP traffic heard to join safely",
                $"Only {survey.Frames} good frames were heard (at least {MinFramesHeard} are needed).",
                "Wrong COM port or baud rate, A/B not connected, or the trunk is idle with no master running.",
                "Listen with the passive monitor (MS/TP... in the app, or bacprobe mstp-monitor), trying the port and baud rate, until it shows the token going round. Do not transmit onto a trunk you cannot hear.");
        else if (masters.Count == 0)
            No("No master heard on the trunk",
                "Frames were heard but none came from a master passing the token.",
                "Only slaves answering something outside this capture, or a very quiet trunk.",
                "Keep listening with the passive monitor (MS/TP... in the app, or bacprobe mstp-monitor) until the token is seen going round.");

        if (errorRate >= RefuseErrorRate)
            No($"The trunk is too noisy to join ({errorRate:P0} of frames damaged)",
                "Transmitting onto a trunk that is already losing frames can make it worse for the equipment on it.",
                "Electrical noise, missing or doubled termination, a bad node or a wiring fault.",
                "Fix the wiring first. The passive monitor's findings point at the node or the cause.");
        else if (errorRate >= WarnErrorRate)
            notes.Add(new(FindingSeverity.Warning, $"{errorRate:P1} of frames on this trunk are damaged",
                "The trunk is usable but not clean.", "Noise, termination or a marginal node.",
                "Joining will work, but look at the passive monitor's findings when you can."));

        if (latencyMs > FtdiLatency.MaxGoodMs)
            No("The USB adapter's latency timer is too high",
                "A master has to answer within milliseconds. With the FTDI default of 16 ms this PC would reply late, and the other masters would treat it as a faulty node and keep dropping the token.",
                "The adapter's driver setting was never changed from its default.",
                "In Device Manager open the port's Properties, Port Settings, Advanced, set Latency Timer to 1 ms, replug the adapter, and try again.");
        else if (latencyMs is null)
            // A warning, not a refusal: the registry lookup is unverified on real hardware (a refusal would turn a bug in it into a
            // hard stop for every adapter), non-FTDI adapters have no such setting to read, and a master that answers late is
            // skipped by the others while it is connected (the ring slows; it recovers when BACprobe leaves).
            notes.Add(new(FindingSeverity.Warning, "The USB adapter's latency timer could not be checked",
                "Windows does not list this port as an FTDI adapter, so BACprobe cannot tell how long the adapter holds the bytes it receives. " +
                "A master has to answer within a few milliseconds: with a slow adapter the other masters treat BACprobe as missing and skip it, " +
                "and its late answers can collide with their next frame.",
                "A non-FTDI adapter (CH340, Prolific, a built-in RS-485 card), or an FTDI driver that keeps its settings somewhere BACprobe does not look.",
                "If it is an FTDI adapter, set Latency Timer to 1 ms in Device Manager (port Properties, Port Settings, Advanced) and listen again. " +
                "Otherwise look for a low-latency setting in the adapter's documentation. Until this adapter has been proven on a bench trunk, " +
                "leave the trunk straight away if devices stop answering or the ring slows down."));

        if (baud <= 19200)
            notes.Add(new(FindingSeverity.Warning, $"{baud} baud is slow",
                "Everything on a slow trunk answers slowly, and this PC will add to the traffic.", "An old install or one device that cannot go faster.",
                "Continue only if you need to, and keep your reads small."));

        // Which MAC to use.
        var knownMax = Math.Max(survey.HighestPolled, masters.Count == 0 ? -1 : masters.Max());
        byte mac = 0;
        if (requestedMac is { } want)
        {
            mac = want;
            if (want > HighestMasterMac)
                No($"MAC {want} is not a master address",
                    "Master addresses are 0 to 127. 128 and up are slaves, and a slave cannot hold the token.",
                    "The wrong address was typed.", "Pick an address from 0 to 127 that no other device uses.");
            else if (seen.Contains(want))
                No($"MAC {want} is already in use on this trunk",
                    $"A device at MAC {want} was heard. Two devices on one MAC corrupt each other's frames.",
                    "That address belongs to a real device.", "Pick another address, or let BACprobe choose one.");
            else if (knownMax >= 0 && want > knownMax)
                notes.Add(new(FindingSeverity.Warning, $"MAC {want} is above the highest address the other masters look for ({knownMax})",
                    "The masters only poll up to their Max_Master, so they may never find BACprobe and it would sit waiting for a token.",
                    "Max_Master on the existing masters is lower than this address.",
                    $"Use a free address of {knownMax} or lower, or raise Max_Master on the existing masters."));
        }
        else if (knownMax >= 0) // otherwise a refusal above already explains why there is nothing to choose from
        {
            var free = Enumerable.Range(1, Math.Min(knownMax, HighestMasterMac)).Where(m => !seen.Contains((byte)m)).Select(m => (int?)m).FirstOrDefault();
            if (free is { } f) mac = (byte)f;
            else
                No("No free master address to use",
                    $"Every address from 1 to {knownMax} is already in use, and the other masters only look up to {knownMax}.",
                    "A full trunk, or Max_Master set tight.", "Raise Max_Master on the existing masters, or free an address.");
        }

        var canJoin = !notes.Any(n => n.Severity == FindingSeverity.Problem);
        var highestMaster = masters.Count == 0 ? -1 : masters.Max();
        var maxMaster = MaxMasterFor(mac, highestMaster);
        if (canJoin)
        {
            var polls = FirstTurnPolls(mac, maxMaster, masters);
            var pollsAt127 = FirstTurnPolls(mac, HighestMasterMac, masters);
            notes.Add(new(FindingSeverity.Info, $"BACprobe will join as master MAC {mac} with Max_Master {maxMaster}",
                $"It will answer Poll For Master, take the token when passed it, pass it on, and send your reads. " +
                $"Max_Master {maxMaster} is the highest master heard transmitting (MAC {Math.Max(mac, highestMaster)}{(mac > highestMaster ? ", BACprobe itself" : "")}) plus {MaxMasterMargin} spare addresses" +
                (maxMaster == HighestMasterMac ? ", capped at 127" : "") + ", so every master heard stays in the ring. " +
                $"On its first turn BACprobe polls each empty address after its own, waiting {PollWait.TotalMilliseconds:0} ms for each: about {polls} polls, {polls * PollWait.TotalSeconds:0.0} s holding the token" +
                (maxMaster < HighestMasterMac ? $" (with Max_Master 127 it would be {pollsAt127} polls, about {pollsAt127 * PollWait.TotalSeconds:0} s, while the whole ring waits)." : ".") +
                $" A master above MAC {maxMaster} that stayed silent while BACprobe listened is not looked for while BACprobe is connected; it is found again once BACprobe leaves.",
                "",
                "When you disconnect, the ring pauses briefly while the other masters notice MAC " + mac + " has gone. Do not leave BACprobe running unattended."));
        }

        return new MstpJoinPlan(canJoin, mac, maxMaster, [.. notes.OrderByDescending(n => n.Severity)], surveyedAt ?? DateTimeOffset.UtcNow);
    }
}
