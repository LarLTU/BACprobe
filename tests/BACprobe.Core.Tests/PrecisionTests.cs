using System.IO.BACnet;
using BACprobe.Core.Browsing;
using BACprobe.Core.Discovery;
using BACprobe.Core.Export;
using BACprobe.Core.Jobs;
using BACprobe.Core.Trends;

namespace BACprobe.Core.Tests;

/// <summary>Values keep the device's full precision; only what lists show is rounded.</summary>
public sealed class PrecisionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"bacprobe-precision-{Guid.NewGuid():N}");

    public PrecisionTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Real(float f) =>
        BacnetNames.FormatValue(BacnetObjectTypes.OBJECT_ANALOG_VALUE, BacnetPropertyIds.PROP_PRESENT_VALUE,
            new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_REAL, f));

    private static ObjectSummary Point(string pv, uint instance = 1, string? units = "°F") =>
        new() { Id = new BacnetObjectId(BacnetObjectTypes.OBJECT_ANALOG_VALUE, instance), Name = "Zone Setpoint", PresentValue = pv, Units = units };

    [Theory]
    [InlineData(72.125f, "72.125")]
    [InlineData(72.4f, "72.4")]
    [InlineData(0.0042f, "0.0042")]
    [InlineData(0.00001f, "0.00001")]
    [InlineData(-40f, "-40")]
    [InlineData(1234567f, "1234567")]
    public void A_real_is_read_at_full_precision(float value, string expected) => Assert.Equal(expected, Real(value));

    [Fact]
    public void A_double_is_read_at_full_precision()
    {
        var text = BacnetNames.FormatValue(BacnetObjectTypes.OBJECT_LARGE_ANALOG_VALUE, BacnetPropertyIds.PROP_PRESENT_VALUE,
            new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_DOUBLE, 123456.789012));
        Assert.Equal("123456.789012", text);
    }

    [Theory]
    [InlineData("72.125", "72.13")]
    [InlineData("72.4", "72.4")]
    [InlineData("72", "72")]
    [InlineData("0.004217", "0.00422")] // a small flow keeps 3 significant digits instead of showing 0
    [InlineData("-0.0042", "-0.0042")]
    [InlineData("0.5", "0.5")]
    [InlineData("1E-05", "0.00001")]
    [InlineData("Active", "Active")]
    [InlineData("(error: unknown property)", "(error: unknown property)")]
    [InlineData("", "")]
    public void Lists_round_numbers_for_reading_only(string full, string shown) => Assert.Equal(shown, NumberText.ForDisplay(full));

    [Fact]
    public void The_summary_keeps_the_full_value_and_shows_it_rounded()
    {
        var s = Point(Real(72.125f));
        Assert.Equal("72.125", s.PresentValue);
        Assert.Equal("72.13", s.DisplayValue);
        Assert.Equal("72.13 °F", s.ValueText);
        Assert.Equal("72.125", s.FullValue);
        Assert.Equal("72.125 °F", s.FullValueText);
    }

    [Fact]
    public void Priority_slots_keep_the_full_value_in_the_properties_panel()
    {
        var values = Enumerable.Repeat(new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_NULL, null), 16).ToList();
        values[7] = new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_REAL, 72.125f);
        var s = Point("72.125");
        s.PrioritySlots = PriorityArrayInfo.Occupied(s.Id.type, values);
        Assert.Equal("72.125", s.PrioritySlots[0].ValueText);
        Assert.Contains("= 72.125", s.PriorityArrayText);
        Assert.Contains("= 72.13", s.SlotText(s.PrioritySlots[0]));
    }

    [Fact]
    public void Exports_and_job_files_keep_the_full_value()
    {
        var s = Point(Real(72.125f));
        var device = new DiscoveredDevice
        {
            InstanceId = 1001, Address = new BacnetAddress(BacnetAddressTypes.IP, "192.168.1.5:47808"), MaxApdu = 1476,
            Segmentation = BacnetSegmentations.SEGMENTATION_BOTH, VendorId = 999,
        };
        var csv = PointExporter.CsvLines([new ExportDevice(device, "AHU-1", [s])]).ToList();
        Assert.Contains(",72.125,", csv[1]);

        var path = Path.Combine(_dir, "precision.bacprobe");
        JobFile.Save(path, new JobSnapshot(new JobInfo("Site", "", DateTimeOffset.Now, DateTimeOffset.Now),
            [SavedDevice.From(device, "AHU-1", [s])], []));
        Assert.Equal("72.125", JobFile.Load(path).Devices[0].Objects[0].PresentValue);
    }

    [Fact]
    public void Compare_sees_a_difference_the_rounded_view_would_hide()
    {
        var rows = Comparison.ComparePoints([Point("72.125")], [Point("72.13")]);
        Assert.Equal(CompareKind.Different, Assert.Single(rows).Kind);
    }

    [Fact]
    public void Trend_values_show_rounded_and_export_in_full()
    {
        var r = TrendRecordDecoder.From(new BacnetLogRecord(BacnetTrendLogValueType.TL_TYPE_REAL, 72.125f, new DateTime(2026, 10, 2, 8, 0, 0), 0));
        Assert.Equal("72.13", r.Text);
        Assert.Equal("72.125", r.ExactText);
        Assert.Contains(",72.125,", TrendExporter.CsvLines([r], "°F").ToList()[1]);

        var live = new LiveTrend(BacnetObjectTypes.OBJECT_ANALOG_VALUE, null);
        var sample = live.AddValue(new DateTime(2026, 10, 2, 8, 0, 0), "0.004217");
        Assert.Equal("0.00422", sample.Text);
        Assert.Equal("0.004217", sample.ExactText);
    }
}
