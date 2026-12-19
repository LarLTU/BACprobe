using BACprobe.Core.Accessibility;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using BACprobe.Core.Export;
using BACprobe.Core.Trends;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BACprobe.App;

/// <summary>One entry in the chart's legend: its colour, name and the value now.</summary>
public sealed partial class LegendItem(Brush color, string title) : ObservableObject
{
    public Brush Color { get; } = color;
    public string Title { get; } = title;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private string _now = "-";

    /// <summary>What screen readers say for the entry: "Zone Temp, now 72.5 °F" (the chart itself is only lines).</summary>
    public string AccessibleName => AccessibleText.Join(Title, Now is "-" or "" ? null : $"now {Now}");

    public override string ToString() => AccessibleName;
}

/// <summary>
/// Several points on one chart. It samples watch rows (kept current by COV or polling): the watch list's own, so it adds no network
/// traffic, or, for points selected in the main window, a watch session of their own that it owns and stops when it closes.
/// In memory only: closing the window (or the watch list) discards it; Export keeps it.
/// </summary>
public sealed partial class MultiTrendViewModel : ObservableObject, IDisposable
{
    private readonly IReadOnlyList<WatchRow> _rows;
    private readonly Func<string, string?> _pickCsv;
    private readonly DispatcherTimer _timer = new();
    private readonly string _what;
    private readonly string _source;
    private readonly IDisposable? _owned;

    /// <param name="what">The title's words for the points ("watched point(s)").</param>
    /// <param name="source">Where the samples come from, for the status line ("the watch list").</param>
    /// <param name="owned">Stopped with the chart: the watch session that keeps these rows current, when the chart has its own.</param>
    /// <param name="device">The one device every row is on (number and address), for a chart of points picked in the point list;
    /// null for a watch-list chart, whose rows name their device by number as the watch list does.</param>
    public MultiTrendViewModel(IReadOnlyList<WatchRow> rows, Func<string, string?> pickCsv, string what = "watched point(s)",
        string source = "the watch list", IDisposable? owned = null, Core.Discovery.DeviceKey? device = null)
    {
        Points = [.. rows.Select(r => (device?.ToString() ?? r.Entry.Device.ToString(System.Globalization.CultureInfo.InvariantCulture), r.Entry.Point))];
        _rows = rows;
        _pickCsv = pickCsv;
        _what = what;
        _source = source;
        _owned = owned;
        Trend = new MultiTrend([.. rows.Select(r => new ChartSeries($"{r.Name} ({r.Entry.Device})", r.Summary?.Units ?? "", r.Entry.Point.type,
            r.Summary?.StateNames))]);
        for (var i = 0; i < rows.Count; i++)
        {
            var brush = new SolidColorBrush(MultiTrendChart.Palette[i % MultiTrendChart.Palette.Length]);
            brush.Freeze();
            Legend.Add(new LegendItem(brush, Trend.Series[i].Title));
        }
        _timer.Tick += (_, _) => Sample();
        _timer.Interval = TimeSpan.FromSeconds(IntervalSeconds);
        _timer.Start();
        Sample();
    }

    public MultiTrend Trend { get; }

    /// <summary>The watch rows it samples: a watch-list chart is current only while these are still the watch window's rows.</summary>
    public IReadOnlyList<WatchRow> Rows => _rows;

    /// <summary>Which points this chart shows (device, object): a Chart press for the same points brings this window forward (<see cref="Core.ToolWindows.ChartReuse"/>).</summary>
    public IReadOnlyList<(string Device, System.IO.BACnet.BacnetObjectId Point)> Points { get; }
    public ObservableCollection<LegendItem> Legend { get; } = [];
    public IReadOnlyList<int> Intervals { get; } = [1, 2, 5, 10, 30, 60];

    [ObservableProperty] private int _intervalSeconds = 2;
    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private string _status = "";

    /// <summary>Samples taken so far (closing the window discards them).</summary>
    public int SampleCount => Trend.Series.Count == 0 ? 0 : Trend.Series[0].Trend.Count;

    public string Title => $"Chart - {_rows.Count} {_what}";

    /// <summary>The window's heading.</summary>
    public string Heading => $"Chart of {_rows.Count} {_what}";
    public string Explanation => Trend.SharedAxis
        ? "All these points have the same units, so they share one scale."
        : "These points have different units, so each line is drawn across its own range (0-100 %). Hover to read the real values.";

    /// <summary>Raised after each sample, so the chart redraws.</summary>
    public event Action? Sampled;

    partial void OnIntervalSecondsChanged(int value) => _timer.Interval = TimeSpan.FromSeconds(value);

    partial void OnIsPausedChanged(bool value)
    {
        if (value) _timer.Stop(); else _timer.Start();
    }

    private void Sample()
    {
        var now = DateTime.Now;
        Trend.Sample(now, [.. _rows.Select(r => r.Summary?.PresentValue)]);
        for (var i = 0; i < _rows.Count; i++) Legend[i].Now = _rows[i].Value;
        var count = Trend.Series[0].Trend.Count;
        Status = $"Sampling {_source} every {IntervalSeconds} s: {count} sample(s) since {now.AddSeconds(-(count - 1) * IntervalSeconds):HH:mm:ss}. Times are this PC's clock.";
        Sampled?.Invoke();
    }

    [RelayCommand]
    private void Clear()
    {
        Trend.Clear();
        Sampled?.Invoke();
        Status = "Cleared.";
    }

    [RelayCommand]
    private void Export()
    {
        var path = _pickCsv($"bacprobe-chart-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        if (path is null) return;
        try
        {
            CsvWriter.WriteFile(path, Trend.CsvLines());
            Status = $"Saved {path}.";
        }
        catch (Exception ex) { Status = ExportErrors.Explain(ex, path); }
    }

    public void Dispose()
    {
        _timer.Stop();
        _owned?.Dispose();
    }
}
