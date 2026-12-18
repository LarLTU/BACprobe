using BACprobe.Core.Browsing;

namespace BACprobe.Core.Writing;

/// <summary>
/// What a confirmation dialog says, independent of how it is drawn: a title, a one-line question, labelled
/// details to check, an explanation, and an optional red warning. Every dialog in the app is built from this.
/// </summary>
/// <param name="TypeToConfirm">For expert actions: the confirm button stays off until this text (the device number) is typed.</param>
/// <param name="AskPassword">Show a password box (some devices protect restarts and communication control with one).</param>
public sealed record PromptContent(
    string Title,
    string Headline,
    IReadOnlyList<ConfirmFact> Facts,
    string Body,
    string? Warning = null,
    string? TypeToConfirm = null,
    bool AskPassword = false);

/// <summary>Wording for the app's confirmations, kept here so it is consistent and testable.</summary>
public static class Prompts
{
    private const int MaxRows = 8;

    /// <summary>Shown when leaving (exit, rescan, opening a job) while this session still has overrides in place.</summary>
    public static PromptContent OverridesInPlace(IReadOnlyList<TrackedOverride> overrides)
    {
        var n = overrides.Count;
        var facts = overrides.Take(MaxRows)
            .Select(o => new ConfirmFact(o.ObjectName,
                $"{o.DeviceName} (device {o.Device.InstanceId}): {o.HeldAs}{o.UnconfirmedNote}"))
            .ToList();
        if (n > MaxRows) facts.Add(new ConfirmFact("", $"...and {n - MaxRows} more"));

        return new PromptContent(
            "Overrides still in place",
            n == 1 ? "You left 1 override in place" : $"You left {n} overrides in place",
            facts,
            n == 1
                ? "While an override is in place, the controller will not run that point automatically. " +
                  "Release it now unless you are leaving it on purpose, for example as a temporary fix."
                : "While an override is in place, the controller will not run those points automatically. " +
                  "Release them now unless you are leaving them on purpose, for example as a temporary fix.");
    }

    /// <summary>
    /// Shown at start when an earlier session ended (crash, kill, Windows shutting down) with things still in place on devices.
    /// </summary>
    public static PromptContent LeftFromEarlierSession(IReadOnlyList<LeftInPlace> left)
    {
        var n = left.Count;
        var facts = left.Take(MaxRows)
            .Select(l => new ConfirmFact(l.ObjectName, $"{l.DeviceName} (device {l.DeviceInstance}, {l.DeviceAddress}): {l.HeldAs}" +
                                                        (l.Unconfirmed ? " (the write timed out; it may have happened)" : "")))
            .ToList();
        if (n > MaxRows) facts.Add(new ConfirmFact("", $"...and {n - MaxRows} more"));
        return new PromptContent(
            "Left in place last time",
            n == 1 ? "BACprobe closed with 1 override still in place" : $"BACprobe closed with {n} overrides still in place",
            facts,
            "BACprobe did not get the chance to give these back: it closed unexpectedly, or Windows shut it down. " +
            "Likely cause: a crash, or the PC restarted. Next step: scan the network they are on, and BACprobe will offer to release them " +
            "(a mute's password is never saved, so un-muting may ask the device for it again).",
            "Until they are released, those points are not under the controller's automatic control.");
    }

    /// <summary>Shown after a scan found devices that an earlier session left overrides on.</summary>
    public static PromptContent FoundFromEarlierSession(IReadOnlyList<TrackedOverride> found)
    {
        var n = found.Count;
        var facts = found.Take(MaxRows)
            .Select(o => new ConfirmFact(o.ObjectName, $"{o.DeviceName} (device {o.Device.InstanceId}): {o.HeldAs}{o.UnconfirmedNote}"))
            .ToList();
        if (n > MaxRows) facts.Add(new ConfirmFact("", $"...and {n - MaxRows} more"));
        return new PromptContent(
            "Left in place last time",
            n == 1 ? "1 override from an earlier session is on this network" : $"{n} overrides from an earlier session are on this network",
            facts,
            "An earlier BACprobe session left these in place and closed before giving them back. " +
            "Release them now unless someone is relying on them. If you decide later, leaving BACprobe asks again.");
    }

    /// <summary>Shown when releasing at exit did not work for some points. Always gives a cause and a next step.</summary>
    public static PromptContent ReleaseFailed(int failed) => new(
        "Some overrides could not be released",
        failed == 1 ? "1 override is still in place" : $"{failed} overrides are still in place",
        [],
        "The device did not accept the release, so the point is still being held at the override value. " +
        "Likely cause: the device stopped answering or the network dropped (the write log has the exact reason). " +
        "Next step: go back and try again, or release it from the controller's own tool.",
        "If you continue, those points stay overridden on the device until someone releases them.");

    public static PromptContent ForDeviceAction(DeviceActionRequest r) =>
        new(r.Title, r.Headline, r.Facts, r.Consequence, r.Warning, r.TypeToConfirm, r.MayNeedPassword);

    /// <summary>The app's notice that the write log file stopped taking entries (shown once, not for every entry).</summary>
    public static PromptContent ForWriteLogProblem(WriteErrorText p) => new("Write log not saved", "The write log file could not be written",
        [new("Likely cause", p.Cause), new("Next step", p.NextStep)],
        p.Summary + " This session's entries are still listed in the write log at the bottom of the window, and Save job keeps them. " +
        "BACprobe says this again only if the file stops working after it has worked again.");

    public static PromptContent ForPropertyWrite(PropertyWriteRequest r) => new("Change a property", r.Headline, r.Facts, r.Consequence, r.Warning);

    /// <summary>One confirmation for getting several devices' alarms live (one line per device).</summary>
    public static PromptContent ForAlarmListen(IReadOnlyList<Alarms.AlarmListenRequest> requests)
    {
        if (requests.Count == 1) return ForAlarmListen(requests[0]);
        var facts = requests.Take(MaxRows)
            .Select(r => new ConfirmFact($"{r.DeviceName} ({r.Device.InstanceId})", r.ClassesText)).ToList();
        if (requests.Count > MaxRows) facts.Add(new ConfirmFact("", $"...and {requests.Count - MaxRows} more"));
        return new PromptContent("Get alarms live", $"Get alarms live from {requests.Count} devices?", facts,
            requests[0].Consequence, requests[0].Warning);
    }

    public static PromptContent ForAlarmListen(Alarms.AlarmListenRequest r) =>
        new(r.Stop ? "Stop live alarms" : "Get alarms live", r.Headline, r.Facts, r.Consequence, r.Warning);

    public static PromptContent ForAck(Alarms.AlarmAckRequest r) => new("Acknowledge alarm", r.Headline, r.Facts, r.Consequence, r.Warning);

    public static PromptContent ForOutOfService(OutOfServiceRequest r) => new(
        r.TurnOn ? "Take out of service" : "Put back in service", r.Headline, r.Facts, r.Consequence);

    /// <summary>The dialog for a write or release, built from the same pieces as every other prompt.</summary>
    public static PromptContent ForWrite(WriteRequest r) => new(
        r.IsRelease ? "Release override" : "Confirm write", r.Headline, r.Facts, r.Consequence, r.Warning);
}
