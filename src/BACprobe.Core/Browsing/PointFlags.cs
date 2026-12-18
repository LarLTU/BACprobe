namespace BACprobe.Core.Browsing;

/// <summary>
/// The parts of a point that decide whether the object list's Show filter shows it and what the footer counts: whether it has a
/// problem (fault, alarm, out of service) and whether it is overridden. A live update that changes neither (a new value, the
/// normal case) cannot change what the filtered list shows, so the list need not be filtered or counted again.
/// <see cref="WorstProblem"/> rides along because it decides the colour of the multi-point card's problem line: a point going from
/// alarm to fault keeps <see cref="HasProblem"/> but must still be recounted. The Show filter only ever tests the first two.
/// Take a snapshot BEFORE the update: live updates change the summary in place.
/// </summary>
public readonly record struct PointFlags(bool HasProblem, bool IsOverridden, PointProblemKind? WorstProblem = null)
{
    public static PointFlags Of(ObjectSummary point) => new(point.HasProblem, point.IsOverridden, point.WorstProblem);
}
