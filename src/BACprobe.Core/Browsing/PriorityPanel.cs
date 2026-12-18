using BACprobe.Core.Accessibility;

namespace BACprobe.Core.Browsing;

/// <summary>One of the 16 priority slots, as the priority panel shows it.</summary>
/// <param name="ValueText">The value it holds, at full precision with its state name ("Standby (3)"); null when the slot is empty.</param>
/// <param name="InControl">The highest occupied slot (lowest number): the one whose value the point has now.</param>
/// <param name="IsMine">This session wrote this slot (an override BACprobe is tracking).</param>
public sealed record PrioritySlotRow(int Number, string Name, string? ValueText, bool InControl, bool IsMine)
{
    public bool IsOccupied => ValueText is not null;

    /// <summary>1, 2, 5 and 6: life safety, critical equipment and minimum on/off. Always shown (reading is safe); the write picker hides them.</summary>
    public bool IsLifeSafety => Number is 1 or 2 or 5 or 6;
}

/// <summary>One line of the panel: an occupied slot, or a run of empty slots folded together ("9-15 empty").</summary>
public sealed record PriorityPanelLine(int First, int Last, PrioritySlotRow? Slot)
{
    public bool IsEmptyRun => Slot is null;

    /// <summary>"8", "9-15" (an en dash), or "16".</summary>
    public string NumberText => First == Last ? $"{First}" : $"{First}–{Last}";

    /// <summary>"Manual Operator" for a slot; for an empty run, the slot's name when it is one slot, else "empty".</summary>
    public string NameText => Slot?.Name ?? (First == Last ? BacnetNames.PriorityName(First) : "");

    public string ValueText => Slot?.ValueText ?? "empty";

    /// <summary>Screen readers and tests: "8 Manual Operator = 25 %, in control, written by you".</summary>
    public string Description
    {
        get
        {
            if (Slot is not { } s) return First == Last ? $"{First} {NameText}: empty" : $"{NumberText}: empty";
            // The value can hold the device's own state names: cleaned, so it stays one line.
            var text = s.IsOccupied ? $"{s.Number} {s.Name} = {AccessibleText.Clean(s.ValueText)}" : $"{s.Number} {s.Name}: empty"; // e.g. ours, released elsewhere
            if (s.InControl) text += ", in control";
            if (s.IsMine) text += ", written by you";
            if (s.IsOccupied && s.IsLifeSafety) text += ", life-safety slot"; // the panel shows these with a ⚠ and the alarm colour
            return text;
        }
    }
}

/// <summary>
/// All 16 priority slots of a commandable point at a glance (pure): which hold a value, which one is in control, which this session
/// wrote, and what the point does once every slot is released (its Relinquish Default). Empty slots fold into one line per run so the
/// panel stays short; <see cref="Lines"/> with <c>expandEmpty</c> lists every slot.
/// </summary>
public sealed class PriorityPanel
{
    public const int SlotCount = 16;

    public required IReadOnlyList<PrioritySlotRow> Slots { get; init; }

    /// <summary>False when the priority array was not read (unknown is not the same as all empty).</summary>
    public required bool Known { get; init; }

    /// <summary>The Relinquish Default as shown in the properties panel; null when not read (yet).</summary>
    public string? RelinquishDefault { get; init; }

    public PrioritySlotRow? InControl => Slots.FirstOrDefault(s => s.InControl);

    /// <summary>"When all are released: 72 °F (Relinquish Default)".</summary>
    public string ReleasedText => RelinquishDefault is { Length: > 0 } rd
        ? $"When all are released: {rd} (Relinquish Default)"
        : "When all are released: its Relinquish Default (not read yet)";

    /// <summary>One line under the heading: who is in control, or that nothing is.</summary>
    public string Summary => !Known ? "Priority array not read: the slots are not known."
        : InControl is { } c ? $"Priority {c.Number} ({c.Name}) is in control{(c.IsMine ? ": your override" : "")}."
        : "All 16 slots are empty: the point is at its Relinquish Default.";

    /// <param name="mine">The priorities this session wrote on this point (from the override tracker, matched on device number and address).</param>
    /// <param name="known">Whether the slots are known (read live, or as saved); pass false when the priority array was not read.</param>
    /// <param name="relinquishDefault">The Relinquish Default as shown in the properties panel (already with units or state name), if read.</param>
    public static PriorityPanel Build(ObjectSummary point, IEnumerable<int> mine, bool known, string? relinquishDefault)
    {
        var mineSet = mine.ToHashSet();
        var byNumber = point.PrioritySlots.Where(s => s.Priority is >= 1 and <= SlotCount)
            .GroupBy(s => s.Priority).ToDictionary(g => g.Key, g => g.First()); // never throw on a repeated slot (a damaged job file)
        var top = byNumber.Count == 0 ? 0 : byNumber.Keys.Min();
        var slots = Enumerable.Range(1, SlotCount).Select(n => new PrioritySlotRow(
            n,
            BacnetNames.PriorityName(n),
            byNumber.TryGetValue(n, out var s) ? StateText.Label(point.Id.type, s.ValueText, point.StateNames) : null,
            InControl: n == top,
            IsMine: mineSet.Contains(n))).ToList();
        return new PriorityPanel { Slots = slots, Known = known, RelinquishDefault = relinquishDefault };
    }

    /// <summary>
    /// The lines to show: each occupied slot (and each slot this session wrote, even if it reads empty now) on its own, and each run of
    /// other empty slots folded into one line, unless <paramref name="expandEmpty"/>. Nothing when the slots are not known.
    /// </summary>
    public IReadOnlyList<PriorityPanelLine> Lines(bool expandEmpty = false)
    {
        if (!Known) return [];
        var lines = new List<PriorityPanelLine>();
        int? runStart = null;
        foreach (var s in Slots)
        {
            var own = s.IsOccupied || s.IsMine || expandEmpty;
            if (!own)
            {
                runStart ??= s.Number;
                continue;
            }
            if (runStart is { } start) lines.Add(new PriorityPanelLine(start, s.Number - 1, null));
            runStart = null;
            lines.Add(new PriorityPanelLine(s.Number, s.Number, s));
        }
        if (runStart is { } last) lines.Add(new PriorityPanelLine(last, SlotCount, null));

        // An empty slot on its own line (expanded, or one this session wrote) is still an empty slot.
        return [.. lines.Select(l => l.Slot is { IsOccupied: false, IsMine: false } ? l with { Slot = null } : l)];
    }
}
