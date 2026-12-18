using System.IO.BACnet;
using BACprobe.Core.Browsing;
using BACprobe.Core.Discovery;
using BACprobe.Core.Writing;

namespace BACprobe.Core.Tests;

public class PropertyEditTests
{
    private const BacnetApplicationTags Real = BacnetApplicationTags.BACNET_APPLICATION_TAG_REAL;
    private const BacnetApplicationTags Text = BacnetApplicationTags.BACNET_APPLICATION_TAG_CHARACTER_STRING;
    private const BacnetApplicationTags Enumerated = BacnetApplicationTags.BACNET_APPLICATION_TAG_ENUMERATED;

    private static PropertyRow Row(BacnetPropertyIds p, BacnetApplicationTags? tag, int count = 1, bool vendor = false, bool error = false) =>
        new((uint)p, BacnetNames.PropertyName((uint)p), "x", vendor, error, tag, count);

    [Fact]
    public void Settings_are_editable_and_reports_are_not()
    {
        Assert.True(PropertyEdit.CanEdit(Row(BacnetPropertyIds.PROP_HIGH_LIMIT, Real), out _));
        Assert.True(PropertyEdit.CanEdit(Row(BacnetPropertyIds.PROP_DESCRIPTION, Text), out _));
        Assert.False(PropertyEdit.CanEdit(Row(BacnetPropertyIds.PROP_STATUS_FLAGS, BacnetApplicationTags.BACNET_APPLICATION_TAG_BIT_STRING), out var ro));
        Assert.Contains("read-only", ro);
    }

    [Fact]
    public void Present_value_and_out_of_service_point_to_their_own_controls()
    {
        Assert.False(PropertyEdit.CanEdit(Row(BacnetPropertyIds.PROP_PRESENT_VALUE, Real), out var pv));
        Assert.Contains("Override", pv);
        Assert.False(PropertyEdit.CanEdit(Row(BacnetPropertyIds.PROP_OUT_OF_SERVICE, BacnetApplicationTags.BACNET_APPLICATION_TAG_BOOLEAN), out var oos));
        Assert.Contains("Out of service", oos);
    }

    [Fact]
    public void Lists_vendor_values_and_errors_are_left_alone()
    {
        Assert.False(PropertyEdit.CanEdit(Row(BacnetPropertyIds.PROP_STATE_TEXT, null, count: 3), out var list));
        Assert.Contains("cannot edit this kind", list);
        Assert.False(PropertyEdit.CanEdit(Row((BacnetPropertyIds)600, Real, vendor: true), out var vendor));
        Assert.Contains("Vendor-specific", vendor);
        Assert.False(PropertyEdit.CanEdit(Row(BacnetPropertyIds.PROP_HIGH_LIMIT, null, error: true), out _));
    }

    [Theory]
    [InlineData(Real, "80", 80f)]
    [InlineData(Real, " 72.5 ", 72.5f)]
    [InlineData(BacnetApplicationTags.BACNET_APPLICATION_TAG_UNSIGNED_INT, "5", 5u)]
    [InlineData(BacnetApplicationTags.BACNET_APPLICATION_TAG_SIGNED_INT, "-3", -3)]
    [InlineData(BacnetApplicationTags.BACNET_APPLICATION_TAG_BOOLEAN, "yes", true)]
    [InlineData(Enumerated, "64", 64u)]
    [InlineData(Enumerated, "Degrees Fahrenheit (64)", 64u)]
    [InlineData(Text, "  Supply air  ", "  Supply air  ")]
    public void Typed_text_becomes_the_property_s_own_type(BacnetApplicationTags tag, string text, object expected)
    {
        Assert.True(PropertyEdit.TryParse(tag, text, out var v, out var error), error);
        Assert.Equal(tag, v.Tag);
        Assert.Equal(expected, v.Value);
    }

    [Fact]
    public void Wrong_input_says_what_was_expected()
    {
        Assert.False(PropertyEdit.TryParse(Real, "hot", out _, out var e1));
        Assert.Contains("a number", e1);
        Assert.False(PropertyEdit.TryParse(BacnetApplicationTags.BACNET_APPLICATION_TAG_UNSIGNED_INT, "-1", out _, out var e2));
        Assert.Contains("whole number", e2);
        Assert.False(PropertyEdit.TryParse(Real, "NaN", out _, out _));
    }

    [Fact]
    public void The_confirmation_shows_old_and_new_and_warns_about_renaming()
    {
        var device = new DiscoveredDevice
        {
            InstanceId = 1001, Address = new BacnetAddress(BacnetAddressTypes.IP, "10.0.0.5:47808"), MaxApdu = 1476,
            Segmentation = BacnetSegmentations.SEGMENTATION_BOTH, VendorId = 5,
        };
        var ai1 = new BacnetObjectId(BacnetObjectTypes.OBJECT_ANALOG_INPUT, 1);
        var limit = new PropertyWriteRequest(device, "VAV-1", ai1, "Zone Temp", BacnetPropertyIds.PROP_HIGH_LIMIT,
            new BacnetValue(Real, 80f), "80", "75");
        Assert.Equal("Change Zone Temp's High Limit to 80?", limit.Headline);
        Assert.Contains(limit.Facts, f => f.Label == "Now" && f.Value == "75");
        Assert.Equal("set High Limit: 75 -> 80", limit.LogAction);
        Assert.Contains("not an override", limit.Consequence);
        Assert.Null(limit.Warning);

        var rename = limit with { Property = BacnetPropertyIds.PROP_OBJECT_NAME, Value = new BacnetValue(Text, "ZN-T"), ValueText = "ZN-T" };
        Assert.NotNull(rename.Warning);
    }

    private static readonly BacnetValue Number = new(BacnetApplicationTags.BACNET_APPLICATION_TAG_UNSIGNED_INT, 64u);
    private static readonly BacnetValue On = new(BacnetApplicationTags.BACNET_APPLICATION_TAG_BOOLEAN, true);
    private static readonly BacnetValue Off = new(BacnetApplicationTags.BACNET_APPLICATION_TAG_BOOLEAN, false);

    [Fact]
    public void Relinquish_default_warns_what_the_point_does_when_every_priority_is_released()
    {
        var w = PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_BINARY_OUTPUT, BacnetPropertyIds.PROP_RELINQUISH_DEFAULT,
            new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_ENUMERATED, 1u), "Supply Fan", "On (Active)");
        Assert.NotNull(w);
        Assert.Contains("every priority is released", w);
        Assert.Contains("goes to On (Active)", w);
        Assert.Contains("Supply Fan", w);
    }

    [Theory]
    [InlineData(BacnetPropertyIds.PROP_MAX_MASTER, "drop off the trunk")]
    [InlineData(BacnetPropertyIds.PROP_MAX_INFO_FRAMES, "holds the token")]
    [InlineData(BacnetPropertyIds.PROP_APDU_TIMEOUT, "start failing")]
    [InlineData(BacnetPropertyIds.PROP_NUMBER_OF_APDU_RETRIES, "start failing")]
    public void Device_communication_settings_warn_that_devices_can_drop_off(BacnetPropertyIds property, string words)
    {
        Assert.Contains(words, PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_DEVICE, property, Number, "VAV-1", "64"));
        // The same property id on another kind of object is not that setting.
        Assert.Null(PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_ANALOG_VALUE, property, Number, "Setpoint", "64"));
    }

    [Fact]
    public void Switching_alarm_or_fault_checking_off_warns_but_switching_it_back_does_not()
    {
        static string? W(BacnetPropertyIds p, BacnetValue v) => PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_ANALOG_INPUT, p, v, "Zone Temp", "");
        Assert.Contains("out of service", W(BacnetPropertyIds.PROP_EVENT_DETECTION_ENABLE, Off));
        Assert.Null(W(BacnetPropertyIds.PROP_EVENT_DETECTION_ENABLE, On));
        Assert.Contains("out of service", W(BacnetPropertyIds.PROP_EVENT_ALGORITHM_INHIBIT, On));
        Assert.Null(W(BacnetPropertyIds.PROP_EVENT_ALGORITHM_INHIBIT, Off));
        Assert.Contains("broken sensor", W(BacnetPropertyIds.PROP_RELIABILITY_EVALUATION_INHIBIT, On));
        Assert.Null(W(BacnetPropertyIds.PROP_RELIABILITY_EVALUATION_INHIBIT, Off));
        Assert.Contains("reach no one", W(BacnetPropertyIds.PROP_NOTIFICATION_CLASS, Number));
    }

    [Fact]
    public void Polarity_units_and_network_port_settings_warn_and_ordinary_settings_do_not()
    {
        var enumerated = new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_ENUMERATED, 1u);
        Assert.Contains("switches on", PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_BINARY_OUTPUT, BacnetPropertyIds.PROP_POLARITY, enumerated, "Fan", "1"));
        Assert.Contains("does not convert", PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_ANALOG_INPUT, BacnetPropertyIds.PROP_UNITS, enumerated, "Temp", "64"));
        Assert.Contains("off the network", PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_NETWORK_PORT, BacnetPropertyIds.PROP_MAX_MASTER,
            new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_UNSIGNED_INT, 127u), "Port 1", "127"));
        // A label on a Network Port is only a label; its name gets the rename warning, not the network one.
        Assert.Null(PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_NETWORK_PORT, BacnetPropertyIds.PROP_DESCRIPTION,
            new BacnetValue(Text, "x"), "Port 1", "x"));
        Assert.Contains("break their links", PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_NETWORK_PORT, BacnetPropertyIds.PROP_OBJECT_NAME,
            new BacnetValue(Text, "x"), "Port 1", "x"));
        foreach (var p in new[] { BacnetPropertyIds.PROP_HIGH_LIMIT, BacnetPropertyIds.PROP_DEADBAND, BacnetPropertyIds.PROP_COV_INCREMENT, BacnetPropertyIds.PROP_DESCRIPTION })
            Assert.Null(PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_ANALOG_INPUT, p, new BacnetValue(Real, 1f), "Temp", "1"));
    }

    [Fact]
    public void Loop_action_command_limits_and_device_clock_offsets_warn()
    {
        var enumerated = new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_ENUMERATED, 1u);
        Assert.Contains("away from setpoint", PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_LOOP, BacnetPropertyIds.PROP_ACTION, enumerated, "SAT Loop", "1"));
        Assert.Null(PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_ANALOG_VALUE, BacnetPropertyIds.PROP_ACTION, enumerated, "x", "1"));
        Assert.Contains("Damper", PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, BacnetPropertyIds.PROP_MAX_PRES_VALUE,
            new BacnetValue(Real, 50f), "Damper", "50"));
        Assert.Contains("can be commanded", PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, BacnetPropertyIds.PROP_MIN_PRES_VALUE,
            new BacnetValue(Real, 10f), "Damper", "10"));
        var offset = new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_SIGNED_INT, -300);
        Assert.Contains("trend log times", PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_DEVICE, BacnetPropertyIds.PROP_UTC_OFFSET, offset, "AHU-1", "-300"));
        Assert.Contains("trend log times", PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_DEVICE, BacnetPropertyIds.PROP_DAYLIGHT_SAVINGS_STATUS, On, "AHU-1", "True"));
        Assert.Contains("asks again", PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_DEVICE, BacnetPropertyIds.PROP_APDU_SEGMENT_TIMEOUT,
            new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_UNSIGNED_INT, 2000u), "AHU-1", "2000"));
        Assert.Contains("stops Zone Log recording", PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_TRENDLOG, BacnetPropertyIds.PROP_ENABLE, Off, "Zone Log", "False"));
        Assert.Null(PropertyEdit.WarningFor(BacnetObjectTypes.OBJECT_TRENDLOG, BacnetPropertyIds.PROP_ENABLE, On, "Zone Log", "True"));
    }
}
