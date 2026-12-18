namespace BACprobe.Core.Browsing;

/// <summary>
/// The parts of a point that decide whether the object list's Show filter shows it and what the footer counts: whether it has a
/// problem (fault, alarm, out of service) and whether it is overridden. A live update that changes neither (a new value, the
/// normal case) cannot change what the filtered list shows, so the list need not be filtered or counted again.
/// Which problems it has rides along because the multi-point card counts each kind and colours its line by the worst: a point in fault
/// that also goes out of service keeps <see cref="HasProblem"/> (and its worst problem) but must still be recounted. The Show filter
/// only ever tests the first two. Take a snapshot BEFORE the update: live updates change the summary in place.
/// </summary>
public readonly record struct PointFlags(bool HasProblem, bool IsOverridden, bool IsFault = false, bool IsInAlarm = false, bool IsOutOfService = false)
{
    public static PointFlags Of(ObjectSummary point) =>
        new(point.HasProblem, point.IsOverridden, point.IsFault, point.IsInAlarm, point.IsOutOfService);

    /// <summary>Fault, then alarm, then out of service, as <see cref="PointHealth.Worst"/>.</summary>
    public PointProblemKind? WorstProblem =>
        IsFault ? PointProblemKind.Fault : IsInAlarm ? PointProblemKind.Alarm : IsOutOfService ? PointProblemKind.OutOfService : null;
}
