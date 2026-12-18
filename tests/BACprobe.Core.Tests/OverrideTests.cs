using System.IO.BACnet;
using BACprobe.Core.Browsing;
using BACprobe.Core.Discovery;
using BACprobe.Core.Writing;

namespace BACprobe.Core.Tests;

public class OverrideTests
{
    private static BacnetValue Null() => new(BacnetApplicationTags.BACNET_APPLICATION_TAG_NULL, null);
    private static BacnetValue Real(float f) => new(BacnetApplicationTags.BACNET_APPLICATION_TAG_REAL, f);

    private static List<BacnetValue> Array16(params (int Priority, float Value)[] occupied)
    {
        var a = Enumerable.Repeat(Null(), 16).ToList();
        foreach (var (p, v) in occupied) a[p - 1] = Real(v);
        return a;
    }

    private static readonly BacnetObjectId Ao1 = new(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, 1);

    [Fact]
    public void Occupied_slots_report_priority_and_value()
    {
        var slots = PriorityArrayInfo.Occupied(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, Array16((8, 25f), (16, 50f)));
        Assert.Equal([8, 16], slots.Select(s => s.Priority));
        Assert.Equal("25", slots[0].ValueText);
        Assert.Equal("8 (Manual Operator) = 25", slots[0].Description);
    }

    [Fact]
    public void Empty_array_has_no_slots_and_no_override()
    {
        var slots = PriorityArrayInfo.Occupied(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, Array16());
        Assert.Empty(slots);
        Assert.False(PriorityArrayInfo.IsOverride(slots));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(8, true)]
    [InlineData(9, false)]
    [InlineData(16, false)]
    public void Only_manual_operator_and_higher_count_as_an_override(int priority, bool expected) =>
        Assert.Equal(expected, PriorityArrayInfo.IsOverride(PriorityArrayInfo.Occupied(
            BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, Array16((priority, 1f)))));

    [Fact]
    public void Binary_slots_read_active_inactive()
    {
        var values = Enumerable.Repeat(Null(), 16).ToList();
        values[7] = new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_ENUMERATED, 1u);
        var slot = Assert.Single(PriorityArrayInfo.Occupied(BacnetObjectTypes.OBJECT_BINARY_OUTPUT, values));
        Assert.Equal("Active", slot.ValueText);
    }

    [Fact]
    public void Missing_or_oversized_arrays_are_handled()
    {
        Assert.Empty(PriorityArrayInfo.Occupied(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, null));
        var tooLong = Enumerable.Repeat(Real(1), 40).ToList(); // a misbehaving device
        Assert.Equal(16, PriorityArrayInfo.Occupied(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, tooLong).Count);
    }

    [Theory]
    [InlineData(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, true)]
    [InlineData(BacnetObjectTypes.OBJECT_BINARY_VALUE, true)]
    [InlineData(BacnetObjectTypes.OBJECT_MULTI_STATE_OUTPUT, true)]
    [InlineData(BacnetObjectTypes.OBJECT_ANALOG_INPUT, false)]
    [InlineData(BacnetObjectTypes.OBJECT_SCHEDULE, false)]
    [InlineData(BacnetObjectTypes.OBJECT_DEVICE, false)]
    public void Only_commandable_types_are_asked_for_a_priority_array(BacnetObjectTypes type, bool expected) =>
        Assert.Equal(expected, PriorityArrayInfo.MayHavePriorityArray(type));

    [Fact]
    public void Summary_shows_the_controlling_priority_in_plain_english()
    {
        var s = new ObjectSummary
        {
            Id = Ao1,
            PrioritySlots = PriorityArrayInfo.Occupied(Ao1.type, Array16((8, 25f), (10, 30f), (16, 50f))),
        };
        Assert.True(s.IsOverridden);
        Assert.Equal("P8 Manual Operator", s.OverrideText);
        Assert.Contains("8 (Manual Operator) = 25", s.OverrideTooltip);
        Assert.Contains("16 (Default (lowest)) = 50", s.OverrideTooltip);
    }

    [Fact]
    public void Describing_slots_matches_the_properties_panel_wording()
    {
        var values = Array16((8, 25f), (16, 50f));
        var fromValues = BacnetNames.FormatValues(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, BacnetPropertyIds.PROP_PRIORITY_ARRAY, values);
        var fromSlots = PriorityArrayInfo.DescribeSlots(PriorityArrayInfo.Occupied(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, values));
        Assert.Equal(fromValues, fromSlots);
        Assert.Equal(BacnetNames.FormatValues(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, BacnetPropertyIds.PROP_PRIORITY_ARRAY, Array16()),
            PriorityArrayInfo.DescribeSlots([]));
    }

    [Fact]
    public void Point_driven_only_at_program_priority_is_not_flagged()
    {
        var s = new ObjectSummary { Id = Ao1, PrioritySlots = PriorityArrayInfo.Occupied(Ao1.type, Array16((16, 50f))) };
        Assert.False(s.IsOverridden);
        Assert.Equal("", s.OverrideText);
        Assert.NotEmpty(s.OverrideTooltip);
    }

    [Fact]
    public void Summary_without_a_priority_array_has_nothing_to_show()
    {
        var s = new ObjectSummary { Id = new BacnetObjectId(BacnetObjectTypes.OBJECT_ANALOG_INPUT, 1) };
        Assert.False(s.IsOverridden);
        Assert.Equal("", s.OverrideText);
        Assert.Equal("", s.OverrideTooltip);
    }

    // --- confirmation dialog content ---

    private static DiscoveredDevice Dev() => new()
    {
        InstanceId = 1003, Address = null!, MaxApdu = 480,
        Segmentation = BacnetSegmentations.SEGMENTATION_NONE, VendorId = 999,
    };

    [Fact]
    public void Confirmation_facts_name_device_point_values_and_priority()
    {
        var req = new WriteRequest(Dev(), "SIM-VAV-1003", Ao1, "Damper Position", Real(25f), "25", 8, "50 %");
        Assert.Equal("Write 25 to Damper Position?", req.Headline);
        var facts = req.Facts.ToDictionary(f => f.Label, f => f.Value);
        Assert.Equal("SIM-VAV-1003 (device 1003)", facts["Device"]);
        Assert.Equal("Damper Position (Analog Output 1)", facts["Point"]);
        Assert.Equal("50 %", facts["Now"]);
        Assert.Equal("25", facts["New value"]);
        Assert.Equal("8 - Manual Operator", facts["Priority"]);
        Assert.Contains("until you release it", req.Consequence);
        Assert.Null(req.Warning);
    }

    [Fact]
    public void Release_confirmation_has_no_new_value_row()
    {
        var req = new WriteRequest(Dev(), "SIM-VAV-1003", Ao1, "Damper Position", null, "release", 8);
        Assert.Equal("Release your override of Damper Position?", req.Headline);
        Assert.DoesNotContain(req.Facts, f => f.Label == "New value");
        Assert.Contains(req.Facts, f => f is { Label: "Priority", Value: "8 - Manual Operator" });
        Assert.Contains("next-highest priority", req.Consequence);
        Assert.Null(req.Warning);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(5, true)]
    [InlineData(6, true)]
    [InlineData(7, false)]
    [InlineData(8, false)]
    public void Only_reserved_priorities_get_a_warning(int priority, bool warns)
    {
        var req = new WriteRequest(Dev(), "D", Ao1, "P", Real(1), "1", priority);
        Assert.Equal(warns, req.Warning is not null);
    }

    private static ObjectSummary Point(params (int Priority, float Value)[] occupied) => new()
    {
        Id = Ao1, PrioritySlots = PriorityArrayInfo.Occupied(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, Array16(occupied)),
    };

    [Fact]
    public void Releasing_the_winning_slot_names_the_next_one()
    {
        Assert.Equal("50, from priority 16 (Default (lowest)).", Point((8, 25f), (16, 50f)).ReleaseOutcome(8, "0"));
    }

    [Fact]
    public void Releasing_the_last_slot_falls_back_to_relinquish_default()
    {
        var text = Point((8, 25f)).ReleaseOutcome(8, "20");
        Assert.StartsWith("20, its Relinquish Default", text);
        Assert.StartsWith("Its Relinquish Default", Point((8, 25f)).ReleaseOutcome(8, null));
    }

    [Fact]
    public void Releasing_below_a_higher_slot_changes_nothing_for_now()
    {
        var text = Point((5, 10f), (8, 25f)).ReleaseOutcome(8, "0");
        Assert.Contains("No change for now", text);
        Assert.Contains("priority 5 (Critical Equipment Control)", text);
        Assert.Contains("No change expected", Point((8, 25f)).ReleaseOutcome(16, "0"));
    }

    [Fact]
    public void Releasing_someone_elses_priority_is_worded_and_warned_as_such()
    {
        var req = new WriteRequest(Dev(), "SIM-VAV-1003", Ao1, "Damper Position", null, "release", 16,
            AfterReleaseText: "Its Relinquish Default.", NotMine: true);
        Assert.True(req.IsReleaseOfOthers);
        Assert.Equal("Release priority 16 on Damper Position?", req.Headline);
        Assert.Equal("Release priority 16", req.ConfirmLabel);
        Assert.Contains(req.Facts, f => f is { Label: "Priority", Value: "16 - Default (lowest) (not set by you)" });
        Assert.Contains(req.Facts, f => f is { Label: "Afterwards", Value: "Its Relinquish Default." });
        Assert.Contains("did not write priority 16", req.Warning);
        Assert.Contains("did not write priority 16", req.ConfirmationText());
    }

    [Fact]
    public void Own_release_says_what_the_point_goes_back_to()
    {
        var req = new WriteRequest(Dev(), "D", Ao1, "P", null, "release", 8, AfterReleaseText: "50, from priority 16 (Default (lowest)).");
        Assert.False(req.IsReleaseOfOthers);
        Assert.Equal("Release", req.ConfirmLabel);
        Assert.Contains(req.Facts, f => f.Label == "Afterwards");
        Assert.Contains("Afterwards: 50", req.ConfirmationText());
        Assert.Null(req.Warning);
    }

    [Fact]
    public void Priority_6_is_warned_about_minimum_on_off_timers()
    {
        var req = new WriteRequest(Dev(), "D", Ao1, "P", Real(1), "1", 6);
        Assert.Contains("minimum on/off", req.Warning);
        Assert.Contains("WARNING: Priority 6", req.ConfirmationText());
    }

    [Fact]
    public void Life_safety_priorities_are_hidden_unless_asked_for()
    {
        Assert.Equal([8, 16, 10], PriorityChoice.Visible(false).Select(c => c.Number));
        Assert.Equal([8, 16, 10, 6, 5, 2, 1], PriorityChoice.Visible(true).Select(c => c.Number));
        Assert.Same(PriorityChoice.Default, PriorityChoice.Visible(false)[0]);
    }
}
