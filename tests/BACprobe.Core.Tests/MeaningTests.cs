using System.IO.BACnet;
using BACprobe.Core.Browsing;
using BACprobe.Core.Display;

namespace BACprobe.Core.Tests;

public class MeaningTests
{
    private const BacnetStatusFlags Alarm = BacnetStatusFlags.STATUS_FLAG_IN_ALARM;
    private const BacnetStatusFlags Fault = BacnetStatusFlags.STATUS_FLAG_FAULT;
    private const BacnetStatusFlags Oos = BacnetStatusFlags.STATUS_FLAG_OUT_OF_SERVICE;
    private static readonly BacnetObjectId Ai1 = new(BacnetObjectTypes.OBJECT_ANALOG_INPUT, 1);
    private static readonly BacnetObjectId Box = new(BacnetObjectTypes.OBJECT_STRUCTURED_VIEW, 1);

    [Theory]
    [InlineData(Fault | Alarm | Oos, null, PointProblemKind.Fault)]
    [InlineData(Alarm | Oos, null, PointProblemKind.Alarm)]
    [InlineData(Oos, null, PointProblemKind.OutOfService)]
    [InlineData((BacnetStatusFlags)0, 1u, PointProblemKind.Fault)] // a reliability problem without the fault flag is still a fault
    public void The_worst_problem_decides_the_colour(BacnetStatusFlags flags, uint? reliability, PointProblemKind expected) =>
        Assert.Equal(expected, PointHealth.Worst(flags, reliability));

    [Fact]
    public void A_healthy_point_has_no_worst_problem_and_no_colour()
    {
        Assert.Null(PointHealth.Worst(0, null));
        Assert.Null(PointHealth.Worst(null, null));
        Assert.Equal(Meaning.None, Meanings.ForProblem(null));
        Assert.Equal(Meaning.None, Meanings.ForPoint(new ObjectSummary { Id = Ai1, StatusFlags = 0 }));
    }

    [Fact]
    public void Each_problem_has_its_own_colour()
    {
        Assert.Equal(Meaning.Fault, Meanings.ForProblem(PointProblemKind.Fault));
        Assert.Equal(Meaning.Alarm, Meanings.ForProblem(PointProblemKind.Alarm));
        Assert.Equal(Meaning.OutOfService, Meanings.ForProblem(PointProblemKind.OutOfService));
        Assert.Equal(PointProblemKind.Alarm, new ObjectSummary { Id = Ai1, StatusFlags = Alarm | Oos }.WorstProblem);
    }

    [Fact]
    public void A_problem_colours_the_whole_point_before_its_override()
    {
        var p = new ObjectSummary { Id = Ai1, StatusFlags = Fault, PrioritySlots = [new PrioritySlot(8, "60")], PriorityArrayRead = true };
        Assert.Equal(Meaning.Fault, Meanings.ForPoint(p));
        p.StatusFlags = 0;
        Assert.Equal(Meaning.Override, Meanings.ForPoint(p));
    }

    [Fact]
    public void Every_coloured_meaning_names_a_brush()
    {
        Assert.Null(Meanings.BrushKey(Meaning.None));
        Assert.DoesNotContain(Meaning.None, Meanings.Coloured);
        Assert.Equal("OutOfServiceBrush", Meanings.BrushKey(Meaning.OutOfService));
        Assert.Equal(Meanings.Coloured.Count, Meanings.Coloured.Select(Meanings.BrushKey).Distinct().Count());
    }

    [Fact]
    public void The_folder_tree_says_in_words_what_its_colour_shows()
    {
        var points = new[]
        {
            new ObjectSummary { Id = Ai1, Name = "Zone Temp", PresentValue = "70", StatusFlags = Fault, Reliability = (uint)BacnetReliability.RELIABILITY_OPEN_LOOP },
            new ObjectSummary
            {
                Id = new BacnetObjectId(BacnetObjectTypes.OBJECT_ANALOG_VALUE, 1), Name = "Setpoint", PresentValue = "68", StatusFlags = 0,
                PrioritySlots = [new PrioritySlot(8, "68")], PriorityArrayRead = true,
            },
            new ObjectSummary { Id = new BacnetObjectId(BacnetObjectTypes.OBJECT_ANALOG_INPUT, 2), Name = "DAT", PresentValue = "55", StatusFlags = 0 },
            new ObjectSummary { Id = Box, Name = "VAV Box" },
        };
        var views = new Dictionary<BacnetObjectId, IReadOnlyList<SubordinateRef>> { [Box] = [.. points.Take(3).Select(p => new SubordinateRef(p.Id))] };
        var folder = Assert.Single(StructureTree.Build(points, views));
        Assert.Equal(Meaning.None, folder.Meaning);
        var nodes = folder.Children;

        Assert.Equal("Zone Temp  ·  AI 1  ·  70  ·  Fault: open loop", nodes[0].Text);
        Assert.Equal(Meaning.Fault, nodes[0].Meaning);
        Assert.Equal("Setpoint  ·  AV 1  ·  68  ·  overridden", nodes[1].Text);
        Assert.Equal(Meaning.Override, nodes[1].Meaning);
        Assert.Equal("DAT  ·  AI 2  ·  55", nodes[2].Text);
        Assert.Equal(Meaning.None, nodes[2].Meaning);
    }
}
