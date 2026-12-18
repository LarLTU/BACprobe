using System.IO.BACnet;

namespace BACprobe.Core.Live;

/// <summary>One point on someone's watch list. <see cref="Label"/> is the point's name when it was added, so a saved job can still show it offline.</summary>
public sealed record WatchEntry(uint Device, BacnetObjectId Point, string Label);

/// <summary>
/// The points a tech wants to keep an eye on across devices ("the three supply fans, the boiler enable, the outdoor air temp").
/// Kept with the job file. Order is the order added; a point can be on the list once.
/// </summary>
public sealed class WatchList
{
    /// <summary>Enough for any realistic visit; a bigger list would be a point-list export, not a watch list.</summary>
    public const int MaxEntries = 200;

    private readonly List<WatchEntry> _items = [];

    public int Count => _items.Count;
    public IReadOnlyList<WatchEntry> Items => [.. _items];

    public bool Contains(uint device, BacnetObjectId point) => _items.Any(e => e.Device == device && e.Point == point);

    /// <summary>Add a point. False (and nothing changes) if it is already there or the list is full.</summary>
    public bool Add(uint device, BacnetObjectId point, string label)
    {
        if (_items.Count >= MaxEntries || Contains(device, point)) return false;
        _items.Add(new WatchEntry(device, point, label));
        return true;
    }

    /// <summary>
    /// What Watch does for several points of one device at once: when any of them is missing, add the missing ones (all of them or,
    /// when they do not fit under <see cref="MaxEntries"/>, none: a half-added selection is harder to make sense of than a clear
    /// "no room"); when every one is already on the list, take them all off. Repeats in <paramref name="points"/> count once.
    /// </summary>
    public WatchBulkPlan PlanBulk(uint device, IEnumerable<BacnetObjectId> points)
    {
        var distinct = points.Distinct().ToList();
        var missing = distinct.Where(p => !Contains(device, p)).ToList();
        if (missing.Count == 0) return new WatchBulkPlan(WatchBulkKind.Remove, device, distinct, distinct.Count, MaxEntries - Count);
        var room = MaxEntries - Count;
        return new WatchBulkPlan(missing.Count > room ? WatchBulkKind.NoRoom : WatchBulkKind.Add, device, missing, distinct.Count - missing.Count, room);
    }

    /// <summary>Carry out a plan from <see cref="PlanBulk"/>; returns what to tell the tech (the status bar line).</summary>
    public string ApplyBulk(WatchBulkPlan plan, Func<BacnetObjectId, string> label)
    {
        switch (plan.Kind)
        {
            case WatchBulkKind.Add:
                foreach (var p in plan.Points) Add(plan.Device, p, label(p));
                break;
            case WatchBulkKind.Remove:
                foreach (var p in plan.Points) Remove(plan.Device, p);
                break;
        }
        return plan.ResultText(Count);
    }

    public bool Remove(uint device, BacnetObjectId point) =>
        _items.RemoveAll(e => e.Device == device && e.Point == point) > 0;

    public void Clear() => _items.Clear();

    /// <summary>Replace the list with saved entries (duplicates and anything past the cap are dropped).</summary>
    public void Load(IEnumerable<WatchEntry> entries)
    {
        _items.Clear();
        foreach (var e in entries) Add(e.Device, e.Point, e.Label);
    }

    /// <summary>Who is on the list, grouped by device, in the order the devices first appear.</summary>
    public IReadOnlyList<IGrouping<uint, WatchEntry>> ByDevice() => [.. _items.GroupBy(e => e.Device)];

    /// <summary>
    /// What an open Watch list window is missing: the points added to the list since it read <paramref name="shown"/>, and the ones
    /// taken off. By device and point only (the label is a name, not which point it is). Null when nothing changed. The wording
    /// names the next step (Refresh), since the window does not restart its reads by itself.
    /// </summary>
    public string? ChangedSince(IEnumerable<WatchEntry> shown)
    {
        var then = shown.Select(e => (e.Device, e.Point)).ToHashSet();
        var now = _items.Select(e => (e.Device, e.Point)).ToHashSet();
        var added = now.Count(p => !then.Contains(p));
        var removed = then.Count(p => !now.Contains(p));
        if (added == 0 && removed == 0) return null;
        var parts = new List<string>();
        if (added > 0) parts.Add($"{added} point(s) added");
        if (removed > 0) parts.Add($"{removed} taken off");
        return $"The watch list has changed since this window read it ({string.Join(", ", parts)}). Next step: press Refresh to watch the list as it is now.";
    }
}

public enum WatchBulkKind
{
    /// <summary>Some points are not on the list yet and they all fit: add them.</summary>
    Add,

    /// <summary>Every point is on the list already: take them off.</summary>
    Remove,

    /// <summary>Some points are missing but the list has no room for all of them: nothing changes.</summary>
    NoRoom,
}

/// <param name="Points">What Add adds (only the missing ones), what Remove removes (all of them), or what did not fit (NoRoom).</param>
/// <param name="AlreadyOn">How many of the chosen points were on the list before.</param>
/// <param name="Room">How many more points the list could take before.</param>
public sealed record WatchBulkPlan(WatchBulkKind Kind, uint Device, IReadOnlyList<BacnetObjectId> Points, int AlreadyOn, int Room)
{
    /// <summary>The button's words: "Add 3 to watch list", "Remove 5 from watch list".</summary>
    public string ButtonText => Kind == WatchBulkKind.Remove ? $"Remove {Points.Count} from watch list" : $"Add {Points.Count} to watch list";

    /// <summary>What happened, for the status bar, given the list's size afterwards.</summary>
    public string ResultText(int countAfter) => Kind switch
    {
        WatchBulkKind.Add =>
            $"Added {PointsText(Points.Count)} on device {Device} to the watch list" +
            (AlreadyOn > 0 ? $" ({AlreadyOn} {(AlreadyOn == 1 ? "was" : "were")} already on it)" : "") +
            $". It has {PointsText(countAfter)} now; open Watch list... to see them live.",
        WatchBulkKind.Remove => $"Took {PointsText(Points.Count)} off the watch list ({PointsText(countAfter)} left).",
        _ =>
            $"Nothing was added: {PointsText(Points.Count)} of the selection {(Points.Count == 1 ? "is" : "are")} not on the watch list, but it holds at most " +
            $"{WatchList.MaxEntries} points and has room for {Room} more. Next step: take points you no longer need off the watch list " +
            "(Watch list..., Remove), or select fewer points.",
    };

    private static string PointsText(int n) => n == 1 ? "1 point" : $"{n} points";
}
