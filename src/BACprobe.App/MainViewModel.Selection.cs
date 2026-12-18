using BACprobe.Core.Browsing;
using BACprobe.Core.Display;
using BACprobe.Core.Export;
using BACprobe.Core.Live;
using BACprobe.Core.Shortcuts;
using BACprobe.Core.ToolWindows;
using BACprobe.Core.Trends;
using CommunityToolkit.Mvvm.Input;

namespace BACprobe.App;

// Several points picked in the point list (Ctrl+click, Shift+click, Shift+arrows, Ctrl+A). Only actions that read or stay on this PC
// work on a selection: watch, chart, copy, export. Overrides, releases, Out_Of_Service and settings are one point at a time, so
// with several selected the detail pane shows a card with these actions instead of any point's write form.
public sealed partial class MainViewModel
{
    // What the grid has selected, in list order. The window keeps it up to date (OnPointSelectionChanged): rows a filter hides
    // leave the grid's selection, and so this list, so an action never applies to a point the tech cannot see.
    private IReadOnlyList<ObjectRow> _selectedPoints = [];

    /// <summary>The points selected in the list (empty, one, or several), in the order the list shows them.</summary>
    public IReadOnlyList<ObjectRow> SelectedPoints => _selectedPoints;

    /// <summary>Two or more points: <see cref="SelectedObject"/> is then null, so no single-point panel or write form shows.</summary>
    public bool IsMultiSelection => _selectedPoints.Count > 1;

    /// <summary>The points an action applies to: the selection, or the one selected point.</summary>
    public IReadOnlyList<ObjectRow> PickedPoints => IsMultiSelection ? _selectedPoints : SelectedObject is { } o ? [o] : [];

    /// <summary>Raised when the view model picks a point itself (Go to point, the folder tree): the list selects exactly that row.</summary>
    public event Action<ObjectRow>? PointSelectionRequested;

    /// <summary>The list's selection changed (the window calls this).</summary>
    public void SetPointSelection(IReadOnlyList<ObjectRow> rows)
    {
        var wasMulti = IsMultiSelection;
        _selectedPoints = rows;
        var single = rows.Count == 1 ? rows[0] : null;
        if (!ReferenceEquals(SelectedObject, single)) SelectedObject = single; // one point: exactly as before multi-select
        else if (wasMulti != IsMultiSelection) RetargetNote();
        SelectionChanged();
    }

    /// <summary>Select exactly one point from code: Go to point and the folder tree.</summary>
    private void SelectPoint(ObjectRow row)
    {
        _selectedPoints = [row];
        SelectedObject = row;
        SelectionChanged();
        PointSelectionRequested?.Invoke(row);
    }

    private void SelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedPoints));
        OnPropertyChanged(nameof(IsMultiSelection));
        OnPropertyChanged(nameof(ShowDeviceCard));
        WatchSelectedCommand.NotifyCanExecuteChanged();
        ExportPointsCommand.NotifyCanExecuteChanged();
        UpdateSelectionSummary();
    }

    /// <summary>The Note box follows one point (or the device when none is picked); a selection of several has no note.</summary>
    private void RetargetNote() => Note.Target(IsMultiSelection ? null : SelectedDevice, SelectedObject);

    // The multi-point card's text. Recounted when the selection changes, when a live update changes a point's override or problem
    // state, and when the watch list changes.
    public string SelectionTitle { get; private set; } = "";
    public string SelectionOverriddenText { get; private set; } = "";
    public string SelectionProblemText { get; private set; } = "";
    /// <summary>The colour of <see cref="SelectionProblemText"/>: the worst problem among the selected points.</summary>
    public Meaning SelectionProblemMeaning { get; private set; }
    public string SelectionWatchText { get; private set; } = "";
    public string WatchManyText { get; private set; } = "Watch";

    private void UpdateSelectionSummary()
    {
        if (!IsMultiSelection || SelectedDevice is not { } d) return;
        var points = _selectedPoints;
        SelectionTitle = $"{points.Count} points selected";
        var overridden = points.Count(p => p.IsOverridden);
        var problems = points.Count(p => p.HasProblem);
        var watched = points.Count(p => Watch.Contains(d.Instance, p.Summary.Id));
        SelectionOverriddenText = overridden == 0 ? "" : $"{overridden} overridden (priority 8 or higher)";
        // The words say which problems (the line's colour is the worst one's): "3 with a problem: 1 in fault, 2 in alarm".
        var kinds = new[]
        {
            (Count: points.Count(p => p.Summary.IsFault), Words: "in fault"),
            (Count: points.Count(p => p.Summary.IsInAlarm), Words: "in alarm"),
            (Count: points.Count(p => p.Summary.IsOutOfService), Words: "out of service"),
        }.Where(k => k.Count > 0).Select(k => $"{k.Count} {k.Words}");
        SelectionProblemText = problems == 0 ? "" : $"{problems} with a problem: {string.Join(", ", kinds)}";
        // Fault sorts first in PointProblemKind, so the lowest kind present is the worst.
        SelectionProblemMeaning = Meanings.ForProblem(points.Select(p => p.Summary.WorstProblem).Where(k => k is not null).Min());
        SelectionWatchText = (overridden == 0 && problems == 0 ? "None overridden, none with a problem. " : "") +
                             (watched == 0 ? "None on the watch list." : $"{watched} on the watch list.");
        WatchManyText = Watch.PlanBulk(d.Instance, points.Select(p => p.Summary.Id)).ButtonText;
        OnPropertyChanged(nameof(SelectionTitle));
        OnPropertyChanged(nameof(SelectionOverriddenText));
        OnPropertyChanged(nameof(SelectionProblemText));
        OnPropertyChanged(nameof(SelectionProblemMeaning));
        OnPropertyChanged(nameof(SelectionWatchText));
        OnPropertyChanged(nameof(WatchManyText));
    }

    /// <summary>The watch list changed (here, or in the Watch list window): its button and the card's counts follow.</summary>
    private void WatchChanged()
    {
        OnPropertyChanged(nameof(WatchButtonText));
        UpdateSelectionSummary();
    }

    /// <summary>Watch for several points: add the ones not on the list yet, or take them all off when every one is on it.</summary>
    private void WatchMany(DeviceRow d)
    {
        var plan = Watch.PlanBulk(d.Instance, _selectedPoints.Select(p => p.Summary.Id));
        var labels = _selectedPoints.ToDictionary(p => p.Summary.Id, p => p.Summary.Name ?? p.Summary.Label);
        Status = Watch.ApplyBulk(plan, id => labels[id]);
        WatchChanged();
    }

    private const string NothingPicked = "Nothing to copy: no point is selected. Next step: click a point (Ctrl+click or Shift+click to pick several), then copy.";

    // Copying several points: the status bar says how many, not the whole text.
    private void CopyMany(string? text, int count, string what)
    {
        if (count == 0)
        {
            Status = NothingPicked;
            return;
        }
        if (count == 1)
        {
            CopyText(text, $"the {what}");
            return;
        }
        CopyText(text, $"{count} {what}s", showText: false);
    }

    /// <summary>The selected points as a table (tab-separated: pastes into Excel as columns), with a header row.</summary>
    [RelayCommand]
    private void CopyPointTable()
    {
        var points = PickedPoints;
        if (points.Count == 0)
        {
            Status = NothingPicked;
            return;
        }
        CopyText(PointTable.TabSeparated(points.Select(p => p.Summary)),
            points.Count == 1 ? "the point as a table row (paste into Excel)" : $"{points.Count} points as a table (paste into Excel)", showText: false);
    }

    /// <summary>Set by the window: opens a chart (several points sampled together), replacing the one open under the same key.</summary>
    public Action<ToolWindowKey, MultiTrendViewModel> ShowChart { get; set; } = (_, _) => { };

    /// <summary>
    /// Set by the window: a chart of other points would replace the open one and discard its samples (samples, points open, points
    /// asked for). True = replace; false (the focused, Esc answer) = keep the open chart.
    /// </summary>
    public Func<int, int, int, bool> ConfirmReplaceChart { get; set; } = (_, _, _) => false;

    // Set while ChartSelectedAsync reads the points: a second press then says so instead of starting a second read and chart.
    private bool _chartReading;

    /// <summary>
    /// Ask whether the point-list chart may be replaced, with the chart brought forward first (restored if minimised) so the tech
    /// sees what would go. False = keep it. Says so only when the chart and the connection are still there afterwards (a reset
    /// while the question was open closes the chart, and its own status must stay).
    /// </summary>
    private bool AskToReplaceChart(ToolWindowKey key, MultiTrendViewModel open, int requested, Core.Discovery.DiscoveryService svc)
    {
        BringForward(key);
        if (ConfirmReplaceChart(open.SampleCount, open.Points.Count, requested)) return true;
        if (ReferenceEquals(FindOpenTool(key), open) && ReferenceEquals(svc, _svc))
        {
            BringForward(key);
            Status = "Kept the open chart and its samples. Next step: Export in the chart to keep them, then Chart again.";
        }
        return false;
    }

    /// <summary>Set by the window: where a chart's samples are saved (CSV).</summary>
    public Func<string, string?> PickChartFile { get; set; } = _ => null;

    /// <summary>
    /// Chart the selected points together, the multi-point chart the watch list opens (at most <see cref="MultiTrend.MaxSeries"/>).
    /// The chart reads them through its own watch session (COV where the device allows it, else polling), which stops when the
    /// chart closes; it does not use the main list's live values, which may be off. Reads only.
    /// </summary>
    [RelayCommand]
    private async Task ChartSelectedAsync()
    {
        var points = PickedPoints;
        if (SelectedDevice is not { } d || points.Count == 0)
        {
            Status = "Pick the points to chart first (Ctrl+click or Shift+click to pick several), then Chart.";
            return;
        }
        if (_svc is not { } svc)
        {
            Status = $"A chart reads the points live, and {(_openedJob is not null ? "a saved job is open (offline)" : "there is no connection")}. " +
                     $"Next step: Scan ({ShortcutTable.KeysFor(ShortcutAction.Scan)}), then select the points again and Chart.";
            return;
        }
        var chartable = points.Where(p => BacnetNames.HasLivePresentValue(p.Summary.Id.type)).ToList();
        if (chartable.Count == 0)
        {
            Status = "None of the selected points has a value to chart (a trend log, schedule or the device object has none). " +
                     "Next step: select analog, binary or multi-state points.";
            return;
        }
        if (chartable.Count > MultiTrend.MaxSeries)
        {
            Status = $"A chart shows at most {MultiTrend.MaxSeries} lines. Select up to {MultiTrend.MaxSeries} points (Ctrl+click), then Chart.";
            return;
        }
        if (_chartReading)
        {
            Status = "Still reading the points for the chart. It opens as soon as they have been read.";
            return;
        }

        // One chart from the point list: the same points bring it forward; other points replace it, asking first when that would
        // discard samples. Decided before anything is read, so keeping the open chart costs no traffic.
        var key = ToolWindowKey.ForOpener(ToolKind.Chart, ToolWindowKey.PointListOpener);
        var deviceKey = Core.Discovery.DeviceKey.Of(d.Device);
        var open = FindOpenTool(key) as MultiTrendViewModel;
        var requested = chartable.Select(p => (deviceKey.ToString(), p.Summary.Id)).ToList();
        var asked = false;
        switch (ChartReuse.Decide(open?.Points, open?.SampleCount ?? 0, requested))
        {
            case ChartReuseChoice.BringForward:
                BringForward(key);
                Status = "Those points are already on the open chart: brought it forward.";
                return;
            case ChartReuseChoice.AskFirst:
                if (!AskToReplaceChart(key, open!, requested.Count, svc)) return;
                asked = true;
                break;
        }

        var list = new WatchList();
        foreach (var p in chartable) list.Add(d.Instance, p.Summary.Id, p.Summary.Name ?? p.Summary.Label);
        var source = new WatchViewModel(list, svc, new Dictionary<uint, Core.Discovery.DiscoveredDevice> { [d.Instance] = d.Device },
            names: _ => d.Name, saved: (_, _) => null,
            new LiveOptions(TimeSpan.FromSeconds(LiveIntervalSeconds), UseCov), changed: () => { });
        Status = $"Reading {chartable.Count} point(s) for the chart...";
        _chartReading = true;
        // A scan, an MS/TP rescan (same connection, new device list), Open job or closing the window while the points are read:
        // stop reading at once and open no chart for a selection that is gone.
        var reset = false;
        void OnReset()
        {
            reset = true;
            source.Dispose();
        }
        ConnectionReset += OnReset;
        try { await source.StartAsync(); }
        finally
        {
            ConnectionReset -= OnReset;
            _chartReading = false;
        }
        if (reset || _disposed || !ReferenceEquals(svc, _svc))
        {
            source.Dispose();
            return;
        }
        // The open chart kept sampling while these points were read: one that had nothing to lose when this press began may have
        // samples now, so ask before closing it (once is enough).
        if (!asked && FindOpenTool(key) is MultiTrendViewModel { SampleCount: > 0 } grown && !AskToReplaceChart(key, grown, chartable.Count, svc))
        {
            source.Dispose();
            return;
        }
        if (source.Rows.All(r => r.Summary is null))
        {
            source.Dispose();
            // Each problem (or the session's own status) already names a likely cause and a next step.
            var why = source.Rows.Select(r => r.Problem).FirstOrDefault(t => t.Length > 0) ?? source.Status;
            Status = $"Could not read the selected points for the chart. {why}";
            return;
        }
        try
        {
            ShowChart(key, new MultiTrendViewModel([.. source.Rows], PickChartFile, what: "selected point(s)", source: "the selected points",
                owned: source, device: deviceKey));
        }
        catch
        {
            source.Dispose(); // no window took it over, so nothing else would stop its reads
            throw;
        }
        var left = points.Count - chartable.Count;
        Status = $"Charting {chartable.Count} point(s) of {d.DisplayName}." +
                 (left > 0 ? $" {left} selected point(s) without a value to chart (trend logs, schedules, the device object) were left out." : "");
    }

    private bool CanExportPoints() => !IsExporting && !_openingJob && SelectedDevice is not null && PickedPoints.Count > 0;

    /// <summary>Export only the selected points (Excel, CSV or EDE), with the values the list holds now.</summary>
    [RelayCommand(CanExecute = nameof(CanExportPoints))]
    private async Task ExportPointsAsync()
    {
        if (SelectedDevice is not { } row || PickedPoints is not { Count: > 0 } points) return;
        var device = new ExportDevice(row.Device, row.ExportName, [.. points.Select(p => p.Summary)]);
        await ExportAsync([device], $"{SafeFileName(device.Name)}-selected-points");
    }
}
