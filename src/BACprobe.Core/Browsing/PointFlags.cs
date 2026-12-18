namespace BACprobe.Core.Browsing;

/// <summary>
/// The parts of a point that decide whether the object list's Show filter shows it and what the footer counts: whether it has a
/// problem (fault, alarm, out of service) and whether it is overridden. A live update that changes neither (a new value, the
/// normal case) cannot change what the filtered list shows, so the list need not be filtered or counted again.
/// Take a snapshot BEFORE the update: live updates change the summary in place.
/// </summary>
public readonly record struct PointFlags(bool HasProblem, bool IsOverridden)
{
    public static PointFlags Of(ObjectSummary point) => new(point.HasProblem, point.IsOverridden);
}
