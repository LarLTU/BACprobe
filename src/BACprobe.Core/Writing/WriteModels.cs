using System.Globalization;
using System.IO.BACnet;
using BACprobe.Core.Accessibility;
using BACprobe.Core.Browsing;
using BACprobe.Core.Discovery;

namespace BACprobe.Core.Writing;

/// <summary>A priority the user can pick, with plain-English wording.</summary>
public sealed record PriorityChoice(int Number, string Name, string Hint, bool Advanced)
{
    public string Label => $"{Number} - {Name}";

    /// <summary>What screen readers say for the choice in the priority picker.</summary>
    public override string ToString() => Label;

    /// <summary>The short list a field tech normally needs, with Manual Operator (8) first. Life-safety slots are advanced.</summary>
    public static IReadOnlyList<PriorityChoice> All { get; } =
    [
        new(8, "Manual Operator", "Normal choice for a technician override. Stays until someone releases it.", false),
        new(16, "Default (lowest)", "Same slot most automatic programs use; the program may overwrite it.", false),
        new(10, "Available", "A free slot below Manual Operator.", false),
        new(6, "Minimum On/Off", "Used by minimum run/off timers; normally left to the controller.", true),
        new(5, "Critical Equipment Control", "Used for equipment protection; only use if you know why.", true),
        new(2, "Automatic Life Safety", "Reserved for life-safety systems. Do not use for normal work.", true),
        new(1, "Manual Life Safety", "Reserved for life-safety systems. Do not use for normal work.", true),
    ];

    public static PriorityChoice Default => All[0];

    /// <summary>The picker's list: the everyday slots, plus the life-safety and critical ones (1, 2, 5, 6) only when asked for.</summary>
    public static IReadOnlyList<PriorityChoice> Visible(bool showAdvanced) => [.. All.Where(c => showAdvanced || !c.Advanced)];
}

public static class WriteValueParser
{
    /// <summary>Turn what the user typed into the right BACnet type for the object.</summary>
    public static bool TryParse(BacnetObjectTypes type, string text, out BacnetValue value, out string error) =>
        TryParse(type, text, null, out value, out error);

    /// <summary>
    /// As above, also accepting the point's own state names ("Standby", or a binary point's "Open"/"Closed") when the device
    /// gave them (see <see cref="StateText"/>), and refusing a state number the point does not have.
    /// </summary>
    public static bool TryParse(BacnetObjectTypes type, string text, IReadOnlyList<string?>? stateNames, out BacnetValue value, out string error)
    {
        value = default;
        error = "";
        var t = text.Trim();
        if (t.Length == 0)
        {
            error = "Type a value to write.";
            return false;
        }

        switch (type)
        {
            case BacnetObjectTypes.OBJECT_ANALOG_OUTPUT or BacnetObjectTypes.OBJECT_ANALOG_VALUE or BacnetObjectTypes.OBJECT_ANALOG_INPUT:
                if (!float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) || !float.IsFinite(f))
                {
                    error = $"'{t}' is not a number. Analog points take a number such as 72.5.";
                    return false;
                }
                value = new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_REAL, f);
                return true;

            case BacnetObjectTypes.OBJECT_BINARY_OUTPUT or BacnetObjectTypes.OBJECT_BINARY_VALUE or BacnetObjectTypes.OBJECT_BINARY_INPUT:
                var state = t.ToLowerInvariant() switch
                {
                    "active" or "on" or "1" or "true" or "start" => 1u,
                    "inactive" or "off" or "0" or "false" or "stop" => 0u,
                    _ => StateText.NumberOf(t, stateNames) is { } named ? named - 1 : (uint?)null, // [inactive, active]
                };
                if (state is null)
                {
                    error = $"'{t}' is not a binary state. Use on/off, active/inactive, or 1/0.";
                    return false;
                }
                value = new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_ENUMERATED, state.Value);
                return true;

            case BacnetObjectTypes.OBJECT_MULTI_STATE_OUTPUT or BacnetObjectTypes.OBJECT_MULTI_STATE_VALUE or BacnetObjectTypes.OBJECT_MULTI_STATE_INPUT:
                var known = stateNames is { Count: > 0 } ? stateNames.Count : 0;
                if (!uint.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                    n = StateText.NumberOf(t, stateNames) ?? 0;
                if (n < 1)
                {
                    error = known > 0
                        ? $"'{t}' is not one of this point's states. Use a state name or a number from 1 to {known}."
                        : $"'{t}' is not a state number. Multi-state points take 1, 2, 3, ...";
                    return false;
                }
                if (known > 0 && n > known)
                {
                    error = $"This point has states 1 to {known}, so {n} is not one of them.";
                    return false;
                }
                value = new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_UNSIGNED_INT, n);
                return true;

            default:
                error = $"BACprobe cannot write {BacnetNames.ObjectTypeName(type)} points yet.";
                return false;
        }
    }
}

/// <summary>One labelled line in the confirmation dialog, e.g. "Priority" / "8 - Manual Operator".</summary>
public sealed record ConfirmFact(string Label, string Value)
{
    /// <summary>What screen readers say for the line: "Priority: 8 - Manual Operator".</summary>
    public override string ToString() => $"{AccessibleText.Clean(Label)}: {AccessibleText.Clean(Value)}";
}

/// <summary>One thing the user is about to do to one point. A null <see cref="Value"/> means release (relinquish).</summary>
/// <param name="AfterReleaseText">For a release: what the point should go back to (see <see cref="ObjectSummary.ReleaseOutcome"/>).</param>
/// <param name="NotMine">
/// For a release: this session did not write that priority, so it is someone else's command (another operator, a front-end, or the
/// controller's own program). Worded and warned as such, and refused in read-only mode.
/// </param>
public sealed record WriteRequest(
    DiscoveredDevice Device,
    string DeviceName,
    BacnetObjectId Point,
    string ObjectName,
    BacnetValue? Value,
    string ValueText,
    int Priority,
    string? CurrentValueText = null,
    string? AfterReleaseText = null,
    bool NotMine = false)
{
    public bool IsRelease => Value is null;

    /// <summary>A release of a priority this session did not write.</summary>
    public bool IsReleaseOfOthers => IsRelease && NotMine;
    public string ObjectLabel => $"{ObjectName} ({BacnetNames.ObjectLabel(Point)})";
    public string PriorityLabel => $"priority {Priority} ({BacnetNames.PriorityName(Priority)})";

    /// <summary>The question, in one line: "Write 25 to Damper Position?"</summary>
    public string Headline => IsReleaseOfOthers ? $"Release priority {Priority} on {ObjectName}?"
        : IsRelease ? $"Release your override of {ObjectName}?"
        : $"Write {ValueText} to {ObjectName}?";

    /// <summary>The details a tech should check before saying yes. The priority is always listed, in plain English.</summary>
    public IReadOnlyList<ConfirmFact> Facts
    {
        get
        {
            var facts = new List<ConfirmFact>
            {
                new("Device", $"{DeviceName} (device {Device.InstanceId})"),
                new("Point", ObjectLabel),
            };
            if (CurrentValueText is { Length: > 0 }) facts.Add(new("Now", CurrentValueText));
            if (!IsRelease) facts.Add(new("New value", ValueText));
            facts.Add(new("Priority", $"{Priority} - {BacnetNames.PriorityName(Priority)}" + (IsReleaseOfOthers ? " (not set by you)" : "")));
            if (IsRelease && AfterReleaseText is { Length: > 0 } after) facts.Add(new("Afterwards", after));
            return facts;
        }
    }

    /// <summary>What the confirm button says, so it is never just "Yes": "Write at priority 8", "Release" or "Release priority 16".</summary>
    public string ConfirmLabel => IsReleaseOfOthers ? $"Release priority {Priority}" : IsRelease ? "Release" : $"Write at priority {Priority}";

    public string Consequence => IsRelease
        ? "The point goes back to whatever the next-highest priority (or the controller's own program) says."
        : "This overrides the controller's automatic control of this point until you release it.";

    /// <summary>The warning for releasing someone else's command.</summary>
    public string OthersWarning =>
        $"This session did not write priority {Priority}. Whoever set it (another operator, a front-end, or the controller's own program) " +
        "loses that command, and may not put it back.";

    /// <summary>The warning for writing at a reserved priority (1 to 6); null for everyday ones.</summary>
    public static string? ReservedWarning(int priority) => priority switch
    {
        <= 5 => "This priority is reserved for life-safety or critical equipment. Only continue if you are sure.",
        6 => "Priority 6 is reserved for minimum on/off timers. A value left here can hold equipment on or off past its normal timing, " +
             "and the controller's own program cannot override it. Only continue if you know why.",
        _ => null,
    };

    /// <summary>Extra warning for reserved priorities, or for releasing someone else's command; null otherwise.</summary>
    public string? Warning => IsReleaseOfOthers ? OthersWarning : IsRelease ? null : ReservedWarning(Priority);

    /// <summary>Plain-English text for the confirmation dialog. Always names the priority.</summary>
    public string ConfirmationText()
    {
        var target = $"{ObjectLabel} on device {Device.InstanceId} \"{DeviceName}\"";
        if (IsRelease)
        {
            var after = AfterReleaseText is { Length: > 0 } a ? $"\n\nAfterwards: {a}" : "";
            return IsReleaseOfOthers
                ? $"Release {PriorityLabel} on {target}?\n\n" + OthersWarning + after
                : $"Release your override of {target} at {PriorityLabel}?\n\n" +
                  "The point goes back to whatever the next-highest priority (or the controller's own program) says." + after;
        }

        var current = CurrentValueText is { Length: > 0 } ? $"It is currently {CurrentValueText}.\n\n" : "";
        var warn = ReservedWarning(Priority) is { } w ? $"\n\nWARNING: {w}" : "";
        return $"Write {ValueText} to {target} at {PriorityLabel}?\n\n{current}" +
               "This overrides the controller's automatic control of this point until you release it." + warn;
    }
}

/// <summary>
/// Turning a point's Out_Of_Service on or off. While it is on, the controller stops updating the point from its
/// hardware or program, so it is as much an override as a write is, and is held to the same confirmation and log.
/// </summary>
public sealed record OutOfServiceRequest(
    DiscoveredDevice Device,
    string DeviceName,
    BacnetObjectId Point,
    string ObjectName,
    bool TurnOn,
    string? CurrentValueText = null)
{
    public string ObjectLabel => $"{ObjectName} ({BacnetNames.ObjectLabel(Point)})";

    public string Headline => TurnOn ? $"Take {ObjectName} out of service?" : $"Put {ObjectName} back in service?";

    public IReadOnlyList<ConfirmFact> Facts
    {
        get
        {
            var facts = new List<ConfirmFact>
            {
                new("Device", $"{DeviceName} (device {Device.InstanceId})"),
                new("Point", ObjectLabel),
            };
            if (CurrentValueText is { Length: > 0 }) facts.Add(new("Now", CurrentValueText));
            facts.Add(new("Out of service", TurnOn ? "On (the point stops following the hardware)" : "Off (the point follows the hardware again)"));
            return facts;
        }
    }

    public string ConfirmLabel => TurnOn ? "Take out of service" : "Put back in service";

    public string Consequence => TurnOn
        ? "The controller stops updating this point from its input or program, and anything that reads it sees a frozen value. " +
          "Remember to put it back in service before you leave."
        : "The point goes back to reading its real input or following its program.";
}

public sealed record WriteLogEntry(DateTimeOffset Time, uint DeviceInstance, string DeviceName, string Point,
    string Action, int Priority, bool Success, string Result)
{
    /// <summary>
    /// One line of the log. Priority 0 marks an action that has no priority (Out_Of_Service). Names and messages can come from a
    /// device (untrusted), so control characters are written out visibly (<see cref="LogText.OneLine"/>): a point named
    /// "x\n2026-01-01 ... | OK" must not be able to add a line of its own.
    /// </summary>
    public string Text =>
        $"{Time:yyyy-MM-dd HH:mm:ss} | device {DeviceInstance} \"{LogText.OneLine(DeviceName)}\" | {LogText.OneLine(Point)} | {LogText.OneLine(Action)}{(Priority == 0 ? "" : $" @ {Priority} ({BacnetNames.PriorityName(Priority)})")} | {(Success ? "OK" : "FAILED")}: {LogText.OneLine(Result)}";
}

/// <summary>Keeping text from devices on one log line, inside its own field. Pure.</summary>
public static class LogText
{
    /// <summary>
    /// The text with every character that could break or disguise a line written out visibly: CR, LF and tab as \r \n \t, other
    /// control characters, the Unicode line and paragraph separators and the bidirectional overrides (which can make a line read
    /// differently from what it says) as \uXXXX. The line's own separators are escaped too, so a name cannot fake its fields: | as \|,
    /// " as \", and \ itself as \\. Everything else is left as it is.
    /// </summary>
    public static string OneLine(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        if (!text.Any(NeedsEscape)) return text;
        var sb = new System.Text.StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            if (!NeedsEscape(c)) { sb.Append(c); continue; }
            sb.Append(c switch
            {
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                '|' => "\\|",
                '"' => "\\\"",
                '\\' => "\\\\",
                _ => $"\\u{(int)c:X4}",
            });
        }
        return sb.ToString();
    }

    private static bool NeedsEscape(char c) =>
        c is '|' or '"' or '\\' // the line's field separators, and the escape character itself
        || char.IsControl(c) // C0, DEL and C1 (including NEL, U+0085)
        || c is '\u2028' or '\u2029' // line and paragraph separators
        || c is '\u061C' or '\u200E' or '\u200F' || c is >= '\u202A' and <= '\u202E' || c is >= '\u2066' and <= '\u2069'; // bidi marks and overrides
}

/// <summary>
/// Every write attempt, success or failure. Optionally mirrored to a local text file (no cloud, no telemetry).
/// A file that cannot be written never stops a write (the entry stays in memory): it is reported once through
/// <see cref="FileFailed"/>, and again only after the file has worked in between.
/// </summary>
public sealed class WriteLog(string? filePath = null)
{
    private readonly List<WriteLogEntry> _entries = [];
    private readonly Lock _lock = new();

    public event Action<WriteLogEntry>? Added;

    /// <summary>Raised when the file stops taking entries, with a likely cause and next step. Not raised again for every entry after it.</summary>
    public event Action<WriteErrorText>? FileFailed;

    /// <summary>Why the last entry could not be saved to the file; null while the file works (or there is none).</summary>
    public WriteErrorText? FileProblem { get; private set; }

    public string? FilePath => filePath;

    /// <summary>How many entries could not be saved to the file (they are still in <see cref="Entries"/>).</summary>
    public int UnsavedCount { get; private set; }

    public IReadOnlyList<WriteLogEntry> Entries
    {
        get { lock (_lock) return [.. _entries]; }
    }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BACprobe", "write-log.txt");

    public void Add(WriteLogEntry entry)
    {
        WriteErrorText? newProblem = null;
        lock (_lock)
        {
            _entries.Add(entry);
            if (filePath is not null)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
                    File.AppendAllText(filePath, entry.Text + Environment.NewLine);
                    FileProblem = null;
                }
                catch (Exception ex) // the write already happened: never let the log turn it into a failure. The in-memory log still has it.
                {
                    UnsavedCount++;
                    var problem = WriteLogErrors.Explain(ex, filePath);
                    if (FileProblem is null) newProblem = problem;
                    FileProblem = problem;
                }
            }
        }
        Added?.Invoke(entry);
        if (newProblem is not null) FileFailed?.Invoke(newProblem);
    }
}

/// <summary>Why the write log file could not be written, with a likely cause and next step. Pure.</summary>
public static class WriteLogErrors
{
    private const int SharingViolation = unchecked((int)0x80070020), LockViolation = unchecked((int)0x80070021);
    private const int DiskFull = unchecked((int)0x80070070), HandleDiskFull = unchecked((int)0x80070027);

    public static WriteErrorText Explain(Exception ex, string path)
    {
        var summary = $"The write log could not be saved to {path} ({ex.Message.TrimEnd('.')}). This did not stop or change anything sent to the device.";
        return ex switch
        {
            UnauthorizedAccessException => new(summary,
                "Windows will not let BACprobe write there: the file is marked read-only, or the folder's permissions do not allow this Windows user.",
                $"Clear the read-only setting on {Path.GetFileName(path)} (right-click, Properties), or ask IT about the folder's permissions."),
            IOException io when io.HResult is SharingViolation or LockViolation => new(summary,
                "Another program has the file open and locked (Excel does this with a file it has open).",
                "Close the program that has the write log open; the next entry is saved again."),
            IOException io when io.HResult is DiskFull or HandleDiskFull => new(summary,
                "The disk is full.",
                "Free some space on the drive; the next entry is saved again."),
            _ => new(summary,
                "The log folder cannot be written to (it may have been removed, or the drive is not available).",
                $"Check that {Path.GetDirectoryName(path)} exists and can be written to."),
        };
    }
}

/// <param name="Unconfirmed">The write timed out, so it may or may not have happened. Still offered for release.</param>
/// <param name="Password">For a mute: the device password it was muted with, needed again to un-mute. Kept in memory only, never saved.</param>
/// <param name="Recipient">
/// For a recipient-list entry: exactly the entry that was added (its address includes the socket's port, which is new with every
/// connection), so taking BACprobe off removes that entry and not one built from today's socket.
/// </param>
public sealed record TrackedOverride(DiscoveredDevice Device, string DeviceName, BacnetObjectId Point, string ObjectName,
    int Priority, string ValueText, bool Unconfirmed = false, string? Password = null, Alarms.AlarmRecipient? Recipient = null)
{
    /// <summary>Priority 0 stands for "out of service": it has no priority slot, but must still be put back.</summary>
    public const int OutOfServicePriority = 0;

    /// <summary>Priority -1 stands for "muted" (DeviceCommunicationControl): the whole device, offered for un-muting before leaving.</summary>
    public const int MutedPriority = -1;

    /// <summary>Priority -2 stands for "BACprobe is on this notification class's recipient list": offered for removal before leaving.</summary>
    public const int AlarmRecipientPriority = -2;

    public bool IsAlarmRecipient => Priority == AlarmRecipientPriority;

    public bool IsOutOfService => Priority == OutOfServicePriority;
    public bool IsMuted => Priority == MutedPriority;

    /// <summary>"22.5 at priority 8 (Manual Operator)", "out of service", or "muted" for a device that was told to stop talking.</summary>
    public string HeldAs => IsAlarmRecipient ? "BACprobe is on its alarm recipient list" : IsMuted ? $"muted ({ValueText})" : IsOutOfService ? "out of service"
        : $"{ValueText} at priority {Priority} ({BacnetNames.PriorityName(Priority)})";

    public string Description =>
        $"{ObjectName} ({BacnetNames.ObjectLabel(Point)}) on device {Device.InstanceId} \"{DeviceName}\" - {HeldAs}{UnconfirmedNote}";

    public string UnconfirmedNote => Unconfirmed ? " (the write timed out; it may have happened)" : "";
}

/// <summary>Overrides this session has left in place, so they can be offered for release before disconnecting.</summary>
public sealed class OverrideTracker
{
    private readonly Dictionary<(uint Device, BacnetObjectId Point, int Priority), TrackedOverride> _active = [];
    private readonly Lock _lock = new();

    /// <summary>Raised after every change (outside the lock), e.g. so the app can keep a copy on disk in case it crashes.</summary>
    public event Action? Changed;

    public IReadOnlyList<TrackedOverride> Active
    {
        get
        {
            lock (_lock) return _active.Values.OrderBy(o => o.Device.InstanceId).ThenBy(o => o.Point.type).ThenBy(o => o.Point.instance)
                .ThenBy(o => o.Priority).ToList();
        }
    }

    public void Record(TrackedOverride o)
    {
        lock (_lock) _active[(o.Device.InstanceId, o.Point, o.Priority)] = o;
        Changed?.Invoke();
    }

    /// <summary>Whether this session left that override (or out of service, mute, recipient entry) in place.</summary>
    public bool Contains(uint device, BacnetObjectId obj, int priority)
    {
        lock (_lock) return _active.ContainsKey((device, obj, priority));
    }

    public void Remove(uint device, BacnetObjectId obj, int priority)
    {
        bool removed;
        lock (_lock) removed = _active.Remove((device, obj, priority));
        if (removed) Changed?.Invoke();
    }

    /// <summary>Forget every override, e.g. when the tech chose to leave them in place on purpose.</summary>
    public void Clear()
    {
        lock (_lock) _active.Clear();
        Changed?.Invoke();
    }
}
