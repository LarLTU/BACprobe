using System.IO.BACnet;
using BACprobe.Core.Browsing;

namespace BACprobe.Core.Tests;

public class PointFlagsTests
{
    private static ObjectSummary Point() => new()
    {
        Id = new BacnetObjectId(BacnetObjectTypes.OBJECT_ANALOG_VALUE, 1), PresentValue = "72", PriorityArrayRead = true,
        StatusFlags = 0,
    };

    [Fact]
    public void A_new_value_alone_does_not_change_the_flags()
    {
        var p = Point();
        var before = PointFlags.Of(p);
        p.UpdateFrom(new ObjectSummary { Id = p.Id, PresentValue = "73.5", StatusFlags = 0, PriorityArrayRead = true });
        Assert.Equal(before, PointFlags.Of(p));
    }

    [Fact]
    public void Going_into_fault_or_alarm_or_out_of_service_changes_them()
    {
        foreach (var flag in new[] { BacnetStatusFlags.STATUS_FLAG_FAULT, BacnetStatusFlags.STATUS_FLAG_IN_ALARM, BacnetStatusFlags.STATUS_FLAG_OUT_OF_SERVICE })
        {
            var p = Point();
            var before = PointFlags.Of(p);
            p.UpdateFrom(new ObjectSummary { Id = p.Id, StatusFlags = flag });
            Assert.NotEqual(before, PointFlags.Of(p));
            Assert.True(PointFlags.Of(p).HasProblem);
        }
    }

    [Fact]
    public void An_alarm_turning_into_a_fault_changes_them_though_the_point_had_a_problem_all_along()
    {
        var p = Point();
        p.UpdateFrom(new ObjectSummary { Id = p.Id, StatusFlags = BacnetStatusFlags.STATUS_FLAG_IN_ALARM });
        var alarm = PointFlags.Of(p);
        p.UpdateFrom(new ObjectSummary { Id = p.Id, StatusFlags = BacnetStatusFlags.STATUS_FLAG_IN_ALARM | BacnetStatusFlags.STATUS_FLAG_FAULT });
        var fault = PointFlags.Of(p);
        Assert.True(alarm.HasProblem && fault.HasProblem);
        Assert.NotEqual(alarm, fault);
        Assert.Equal(PointProblemKind.Fault, fault.WorstProblem);
    }

    [Fact]
    public void A_second_problem_changes_them_though_the_worst_stays_the_same()
    {
        // The multi-point card counts each kind ("1 in fault, 1 out of service"), so this must recount.
        var p = Point();
        p.UpdateFrom(new ObjectSummary { Id = p.Id, StatusFlags = BacnetStatusFlags.STATUS_FLAG_FAULT });
        var fault = PointFlags.Of(p);
        p.UpdateFrom(new ObjectSummary { Id = p.Id, StatusFlags = BacnetStatusFlags.STATUS_FLAG_FAULT | BacnetStatusFlags.STATUS_FLAG_OUT_OF_SERVICE });
        var both = PointFlags.Of(p);
        Assert.Equal(fault.WorstProblem, both.WorstProblem);
        Assert.NotEqual(fault, both);
    }

    [Fact]
    public void An_override_appearing_or_released_changes_them()
    {
        var p = Point();
        var before = PointFlags.Of(p);
        p.UpdateFrom(new ObjectSummary { Id = p.Id, PrioritySlots = [new PrioritySlot(8, "60")], PriorityArrayRead = true });
        var overridden = PointFlags.Of(p);
        Assert.NotEqual(before, overridden);
        Assert.True(overridden.IsOverridden);

        p.UpdateFrom(new ObjectSummary { Id = p.Id, PrioritySlots = [], PriorityArrayRead = true });
        Assert.Equal(before, PointFlags.Of(p));
    }
}
