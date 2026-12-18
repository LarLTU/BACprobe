using System.Text;
using BACprobe.Core.Alarms;
using BACprobe.Core.Browsing;
using BACprobe.Core.Discovery;
using BACprobe.Core.Networking;

namespace BACprobe.Core.Accessibility;

/// <summary>
/// The names screen readers and UI Automation read for list, grid and tree rows: short, in the words a tech would say, most
/// important first ("AV 3, Zone Setpoint, 72.5 °F, overridden at priority 8 (Manual Operator), in alarm"). Pure. A row type's
/// <c>ToString()</c> returns its name, which is what WPF's item peers read when the row's container has no name of its own.
/// </summary>
public static class AccessibleText
{
    /// <summary>Longer names are cut (with "…"): a screen reader reads the whole name every time the row gets the focus.</summary>
    public const int MaxLength = 300;

    /// <summary>
    /// Text from a device (or anywhere) made fit for a name: on one line (line breaks and tabs become spaces), without control
    /// characters, bidirectional overrides or other invisible formatting marks (which could make a name read differently from what
    /// it shows), runs of spaces collapsed, trimmed, and at most <paramref name="maxLength"/> characters.
    /// </summary>
    public static string Clean(string? text, int maxLength = MaxLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, 2); // room for one character and the "…"
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(Math.Min(text.Length, maxLength) + 1);
        var space = false;
        foreach (var c in text)
        {
            if (IsBreak(c)) { space = sb.Length > 0; continue; }
            if (IsHidden(c)) continue;
            if (c == ' ') { space = sb.Length > 0; continue; }
            if (space) { sb.Append(' '); space = false; }
            sb.Append(c);
            if (sb.Length > maxLength) break;
        }
        if (sb.Length <= maxLength) return sb.ToString();
        var cut = sb.ToString(0, maxLength - 1);
        if (char.IsHighSurrogate(cut[^1])) cut = cut[..^1]; // never leave half a character
        return cut.TrimEnd() + "…";
    }

    /// <summary>
    /// A line for a list of plain strings (the live alarm log, the watch list's device lines), whose text is both what is shown and the name
    /// screen readers read: cleaned like <see cref="Clean"/>, but never cut, since it is also the only copy on screen.
    /// </summary>
    public static string Line(string? text) => Clean(text, int.MaxValue);

    private static bool IsBreak(char c) => c is '\r' or '\n' or '\t' or '\v' or '\f' or '\u0085' or '\u2028' or '\u2029';

    private static bool IsHidden(char c) =>
        char.IsControl(c)
        || c is '\u061C' or '\u200B' or '\u200C' or '\u200D' or '\u200E' or '\u200F' or '\u2060' or '\uFEFF'
        || c is >= '\u202A' and <= '\u202E' || c is >= '\u2066' and <= '\u2069';

    /// <summary>
    /// The most a single field from a device (a name, a state name, a vendor) may take of a name, so a long one cannot push the value,
    /// override or alarm state past <see cref="MaxLength"/> and out of the name.
    /// </summary>
    public const int MaxFieldLength = 100;

    /// <summary>A device's text for one part of a name: cleaned and cut at <see cref="MaxFieldLength"/>.</summary>
    public static string Field(string? text) => Clean(text, MaxFieldLength);

    /// <summary>The parts that have something in them, each cleaned, with ", " between: "AV 3, Zone Setpoint, 72 °F".</summary>
    public static string Join(params ReadOnlySpan<string?> parts)
    {
        var sb = new StringBuilder();
        foreach (var part in parts)
        {
            var p = Clean(part);
            if (p.Length == 0 || p == "-") continue; // "-" is a grid's "nothing here"
            if (sb.Length > 0) sb.Append(", ");
            sb.Append(p);
        }
        return Clean(sb.ToString()); // the total is capped too
    }

    /// <summary>
    /// The first sentence of a longer text, or all of it when it is one sentence. A sentence ends at ". " before a capital letter, outside
    /// double quotes, so a quoted device name ("Bldg. 2 AHU") or an abbreviation before a number does not end it.
    /// </summary>
    public static string FirstSentence(string? text)
    {
        var t = Clean(text);
        var quoted = false;
        for (var i = 0; i < t.Length - 2; i++)
        {
            if (t[i] == '"') quoted = !quoted;
            else if (!quoted && t[i] == '.' && t[i + 1] == ' ' && char.IsUpper(t[i + 2])) return t[..(i + 1)];
        }
        return t;
    }

    /// <summary>"Problem", "Warning" or "Info": the word for what the list shows as an icon and a colour.</summary>
    public static string SeverityWord(FindingSeverity severity) => severity switch
    {
        FindingSeverity.Problem => "Problem",
        FindingSeverity.Warning => "Warning",
        _ => "Info",
    };

    /// <summary>"Warning: Duplicate device number 1001. Two devices answered as 1001." (the detail's first sentence only).</summary>
    public static string Finding(NetworkFinding f) => Sentences($"{SeverityWord(f.Severity)}: {Clean(f.Title)}", FirstSentence(f.Detail));

    /// <summary>"Pass: UDP port 47808. Free to use."</summary>
    public static string Preflight(PreflightResult r)
    {
        var word = r.Severity switch { PreflightSeverity.Pass => "Pass", PreflightSeverity.Warning => "Warning", _ => "Fail" };
        return Sentences($"{word}: {Clean(r.Check)}", Clean(r.Message));
    }

    // "Title. Detail", without doubling the full stop when the title already ends with one.
    private static string Sentences(string first, string second)
    {
        if (second.Length == 0) return Clean(first);
        var head = first.TrimEnd();
        return Clean(head.EndsWith('.') || head.EndsWith('?') || head.EndsWith('!') ? $"{head} {second}" : $"{head}. {second}");
    }

    /// <summary>"AV 3": what the lists show as the object.</summary>
    public static string ObjectId(System.IO.BACnet.BacnetObjectId id) => $"{BacnetNames.ObjectTypeShort(id.type)} {id.instance}";

    /// <summary>"overridden at priority 8 (Manual Operator)" for the highest occupied slot; empty when the point is not overridden.</summary>
    public static string OverrideWords(ObjectSummary point)
    {
        var slots = point.PrioritySlots; // one snapshot: a live update can replace the list between two reads
        if (!PriorityArrayInfo.IsOverride(slots)) return "";
        var p = slots.Min(s => s.Priority);
        return $"overridden at priority {p} ({BacnetNames.PriorityName(p)})";
    }

    /// <summary>"in alarm, fault: open loop": the Status column's words, lower case, comma separated; empty for a healthy point.</summary>
    public static string ProblemWords(ObjectSummary point)
    {
        var text = point.ProblemText;
        if (text.Length == 0) return "";
        return string.Join(", ", text.Split("; ", StringSplitOptions.RemoveEmptyEntries).Select(LowerFirst));
    }

    private static string LowerFirst(string s) =>
        s.Length > 1 && char.IsUpper(s[0]) && !char.IsUpper(s[1]) ? char.ToLowerInvariant(s[0]) + s[1..] : s;

    /// <summary>
    /// A point row: "AV 3, Zone Setpoint, 72.5 °F, overridden at priority 8 (Manual Operator), in alarm". The value is the list's
    /// (rounded, with units or its state name); parts the point does not have are left out.
    /// </summary>
    /// <param name="name">The name to use instead of the point's own (a folder tree entry has its own label).</param>
    public static string Point(ObjectSummary point, string? name = null) =>
        Join(ObjectId(point.Id), Field(name ?? point.Name), point.DisplayValue.Length == 0 ? null : Field(point.ValueText), OverrideWords(point), ProblemWords(point));

    /// <summary>"Device 1001, AHU-1, 192.168.1.20, Acme": a device in a list.</summary>
    public static string Device(DiscoveredDevice d) =>
        Join($"Device {d.InstanceId}", Field(d.ObjectName), Field(d.AddressText), Field(d.VendorName ?? $"vendor {d.VendorId}"));

    /// <summary>
    /// An alarm row: "In alarm, AI 1, Zone Temp, 85 °F, device 1001 AHU-1, since 2026-12-18 10:02, not acknowledged: to alarm". Nothing is
    /// said about acknowledgement when nothing waits for one: that can also mean the device did not say (the fallback read assumes acknowledged).
    /// </summary>
    public static string Alarm(ActiveEvent e) =>
        Join(e.StateText, e.ShortId, Field(e.DisplayName), Field(e.ValueText), $"device {e.Device.InstanceId} {Field(e.Device.ObjectName)}".TrimEnd(),
            e.SinceText is { Length: > 0 } since ? $"since {since}" : null,
            e.NeedsAck ? $"not acknowledged: {e.UnackedText}" : null);
}
