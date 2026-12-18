using System.IO.BACnet;
using BACprobe.Core.Browsing;
using BACprobe.Core.Writing;

namespace BACprobe.Core.Tests;

public class PriorityPanelTests
{
    private static readonly BacnetObjectId Ao1 = new(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, 1);
    private static readonly BacnetObjectId Msv1 = new(BacnetObjectTypes.OBJECT_MULTI_STATE_VALUE, 1);

    private static ObjectSummary Point(params PrioritySlot[] slots) => new() { Id = Ao1, PrioritySlots = slots, PriorityArrayRead = true };

    private static PriorityPanel Panel(ObjectSummary p, int[]? mine = null, bool known = true, string? rd = "50.0") =>
        PriorityPanel.Build(p, mine ?? [], known, rd);

    [Fact]
    public void All_sixteen_slots_are_there_with_plain_english_names()
    {
        var panel = Panel(Point());
        Assert.Equal(Enumerable.Range(1, 16), panel.Slots.Select(s => s.Number));
        Assert.Equal("Manual Operator", panel.Slots[7].Name);
        Assert.Equal("Default (lowest)", panel.Slots[15].Name);
        // The write picker's names agree with the panel's.
        foreach (var choice in PriorityChoice.All) Assert.Equal(choice.Name, panel.Slots[choice.Number - 1].Name);
        Assert.Equal([1, 2, 5, 6], panel.Slots.Where(s => s.IsLifeSafety).Select(s => s.Number));
    }

    [Fact]
    public void The_highest_occupied_slot_is_in_control_and_this_sessions_slot_is_marked()
    {
        var panel = Panel(Point(new PrioritySlot(5, "100"), new PrioritySlot(8, "25"), new PrioritySlot(16, "50")), mine: [8]);
        Assert.Equal(5, panel.InControl!.Number);
        Assert.Single(panel.Slots, s => s.InControl);
        Assert.True(panel.Slots[7].IsMine);
        Assert.False(panel.Slots[4].IsMine);
        Assert.Equal("Priority 5 (Critical Equipment Control) is in control.", panel.Summary);
    }

    [Fact]
    public void Empty_runs_fold_into_one_line_each()
    {
        var panel = Panel(Point(new PrioritySlot(8, "25"), new PrioritySlot(16, "50")));
        Assert.Equal(["1–7", "8", "9–15", "16"], panel.Lines().Select(l => l.NumberText));
        Assert.Equal([true, false, true, false], panel.Lines().Select(l => l.IsEmptyRun));
        Assert.Equal(16, panel.Lines(expandEmpty: true).Count);
        Assert.Equal(14, panel.Lines(expandEmpty: true).Count(l => l.IsEmptyRun));
    }

    [Fact]
    public void An_all_empty_array_is_one_line_and_says_where_the_point_is()
    {
        var panel = Panel(Point());
        var line = Assert.Single(panel.Lines());
        Assert.Equal("1–16", line.NumberText);
        Assert.Null(panel.InControl);
        Assert.Contains("Relinquish Default", panel.Summary);
        Assert.Equal("When all are released: 50.0 (Relinquish Default)", panel.ReleasedText);
    }

    [Fact]
    public void The_first_and_last_slots_alone_leave_one_run_between_them()
    {
        var panel = Panel(Point(new PrioritySlot(1, "0"), new PrioritySlot(16, "50")));
        Assert.Equal(["1", "2–15", "16"], panel.Lines().Select(l => l.NumberText));
        Assert.True(panel.Slots[0].IsLifeSafety && panel.Slots[0].InControl);
    }

    [Fact]
    public void A_slot_this_session_wrote_keeps_its_own_line_even_when_it_reads_empty_now()
    {
        // Someone else released it meanwhile: the line stays, so "Release mine" can still clear BACprobe's own record of it.
        var panel = Panel(Point(new PrioritySlot(16, "50")), mine: [8]);
        var line = Assert.Single(panel.Lines(), l => l.First == 8);
        Assert.False(line.IsEmptyRun);
        Assert.Equal("empty", line.ValueText);
        Assert.Contains("written by you", line.Description);
    }

    [Fact]
    public void Values_keep_full_precision_and_state_names()
    {
        Assert.Equal("72.125", Panel(Point(new PrioritySlot(8, "72.125"))).Slots[7].ValueText);

        var msv = new ObjectSummary { Id = Msv1, StateNames = ["Off", "Auto", "Standby"], PrioritySlots = [new PrioritySlot(8, "3")] };
        Assert.Equal("Standby (3)", PriorityPanel.Build(msv, [], true, null).Slots[7].ValueText);
    }

    [Fact]
    public void Unknown_slots_are_not_shown_as_empty()
    {
        var panel = Panel(new ObjectSummary { Id = Ao1 }, known: false, rd: null);
        Assert.Empty(panel.Lines());
        Assert.StartsWith("Priority array not read", panel.Summary);
        Assert.Equal("When all are released: its Relinquish Default (not read yet)", panel.ReleasedText);
    }

    [Fact]
    public void Each_line_describes_itself_for_screen_readers()
    {
        var lines = Panel(Point(new PrioritySlot(8, "25")), mine: [8]).Lines();
        Assert.Equal("8 Manual Operator = 25, in control, written by you", lines[1].Description);
        Assert.Equal("1–7: empty", lines[0].Description);
    }

    [Fact]
    public void A_repeated_slot_from_a_damaged_job_does_not_throw_and_an_own_slot_released_elsewhere_reads_empty()
    {
        var panel = Panel(Point(new PrioritySlot(8, "25"), new PrioritySlot(8, "30")));
        Assert.Equal("25", panel.Slots[7].ValueText); // the first one wins

        var released = Panel(Point(), mine: [8]); // this session wrote 8, someone else released it
        var line = Assert.Single(released.Lines(expandEmpty: false), l => l.Slot?.Number == 8);
        Assert.Equal("8 Manual Operator: empty, written by you", line.Description);
    }

}
