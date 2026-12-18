using System.IO.BACnet;
using BACprobe.Core.Export;
using BACprobe.Core.Trends;

namespace BACprobe.Core.Tests;

/// <summary>NaN and infinity in a trend (a failed sensor, a device's "no reading") are gaps: never scaled, never drawn, never averaged.</summary>
public class TrendGapTests
{
    private static readonly DateTime T0 = new(2026, 12, 17, 8, 0, 0);

    private static (DateTime, double) At(int s, double v) => (T0.AddSeconds(s), v);

    [Fact]
    public void Runs_split_at_every_value_that_is_not_a_finite_number()
    {
        var runs = TrendStats.Runs([At(0, 70), At(1, 71), At(2, double.NaN), At(3, 72), At(4, double.PositiveInfinity),
            At(5, double.NegativeInfinity), At(6, 73), At(7, 74)]);
        Assert.Equal(3, runs.Count);
        Assert.Equal([At(0, 70), At(1, 71)], runs[0]);
        Assert.Equal([At(3, 72)], runs[1]);
        Assert.Equal([At(6, 73), At(7, 74)], runs[2]);
    }

    [Fact]
    public void Runs_of_only_gaps_or_nothing_are_empty()
    {
        Assert.Empty(TrendStats.Runs([At(0, double.NaN), At(1, double.NaN)]));
        Assert.Empty(TrendStats.Runs([]));
        Assert.Single(TrendStats.Runs([At(0, double.NaN), At(1, 5)]));
    }

    [Fact]
    public void Drawable_runs_hold_only_finite_values_and_keep_every_stretch()
    {
        var points = Enumerable.Range(0, 2000).Select(i => At(i, i % 500 == 250 ? double.NaN : Math.Sin(i / 10.0))).ToList();
        var runs = TrendStats.DrawableRuns(points, 100);
        Assert.Equal(5, runs.Count);
        Assert.All(runs, r => Assert.All(r, p => Assert.True(double.IsFinite(p.Value))));
        Assert.True(runs.Sum(r => r.Count) < 200);
    }

    [Fact]
    public void Summary_and_range_leave_non_finite_values_out()
    {
        TrendRecord V(int s, double? n) => new(T0.AddSeconds(s), TrendRecordKind.Value, n?.ToString() ?? "?", n, "");
        var s = TrendStats.Summarize([V(0, 60), V(1, double.NaN), V(2, 80), V(3, double.PositiveInfinity)])!;
        Assert.Equal(2, s.Count);
        Assert.Equal(60, s.Min);
        Assert.Equal(80, s.Max);
        Assert.Equal(70, s.Average);
        Assert.Null(TrendStats.Summarize([V(0, double.NaN)]));

        var (min, max) = MultiTrend.RangeOf([60, double.NaN, 80, double.NegativeInfinity]);
        Assert.True(double.IsFinite(min) && double.IsFinite(max));
        Assert.True(min < 60 && max > 80);
        Assert.Equal((0, 1), MultiTrend.RangeOf([double.NaN]));
    }

    [Fact]
    public void A_live_reading_that_is_not_a_number_is_a_gap_in_the_series_and_a_missed_reading_is_left_out()
    {
        var t = new LiveTrend(BacnetObjectTypes.OBJECT_ANALOG_INPUT);
        t.AddValue(T0, "70");
        t.AddValue(T0.AddSeconds(1), "NaN");
        t.AddNoAnswer(T0.AddSeconds(2), "timeout");
        t.AddValue(T0.AddSeconds(3), "71");
        var series = t.Series;
        Assert.Equal(3, series.Count);
        Assert.True(double.IsNaN(series[1].Value));
        Assert.Equal(2, TrendStats.Runs(series).Count);
    }

    [Fact]
    public void A_trend_with_a_NaN_record_exports_to_excel_and_csv()
    {
        var records = new List<TrendRecord>
        {
            new(T0, TrendRecordKind.Value, "70", 70, ""),
            new(T0.AddSeconds(10), TrendRecordKind.Value, "NaN", double.NaN, "fault"),
            new(T0.AddSeconds(20), TrendRecordKind.Value, "∞", double.PositiveInfinity, ""),
        };
        var dir = Directory.CreateTempSubdirectory("bacprobe-trend-nan-");
        try
        {
            TrendExporter.Write(Path.Combine(dir.FullName, "t.xlsx"), ExportFormat.Xlsx, "AHU-1", 1001, "TL 1", null, records);
            TrendExporter.Write(Path.Combine(dir.FullName, "t.csv"), ExportFormat.Csv, "AHU-1", 1001, "TL 1", null, records);
            Assert.True(File.Exists(Path.Combine(dir.FullName, "t.xlsx")));
        }
        finally { dir.Delete(recursive: true); }
    }
}
