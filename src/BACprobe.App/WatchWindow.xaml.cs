using System.Windows;
using BACprobe.Core.ToolWindows;
using BACprobe.Core.Trends;

namespace BACprobe.App;

/// <summary>The points being watched across devices, kept current. Reads only.</summary>
public partial class WatchWindow : Window, IToolWindow, IReusedToolWindow
{
    /// <summary>Watch list pressed again: this window is reused, and says so when the list has changed since it read it.</summary>
    void IReusedToolWindow.BroughtForward() => (DataContext as WatchViewModel)?.NoteListChanges();

    public WatchWindow(WatchViewModel viewModel)
    {
        InitializeComponent();
        WindowFit.Apply(this);
        DataContext = viewModel;
        Loaded += async (_, _) => await viewModel.StartAsync();
        Closed += (_, _) => viewModel.Dispose();
    }

    /// <summary>Chart the selected rows together (or every row the filter shows when one or none is selected), up to <see cref="MultiTrend.MaxSeries"/>.</summary>
    private void OnChart(object sender, RoutedEventArgs e)
    {
        if (DataContext is not WatchViewModel vm) return;
        var picked = RowsGrid.SelectedItems.OfType<WatchRow>().ToList();
        var rows = picked.Count >= 2 ? picked : vm.Filter.Shown.ToList(); // the whole list, or what the filter shows
        if (rows.Count == 0)
        {
            vm.Status = vm.Rows.Count == 0
                ? "The watch list is empty. Add points with Watch in the main window first."
                : "The filter hides every row, so there is nothing to chart. Clear the filter, then Chart.";
            return;
        }
        if (rows.Count > MultiTrend.MaxSeries)
        {
            vm.Status = $"A chart shows at most {MultiTrend.MaxSeries} lines. Select up to {MultiTrend.MaxSeries} rows (Ctrl+click), then Chart.";
            return;
        }
        // One chart from the watch list: the same rows bring it forward; other rows replace it, asking first when that would
        // discard samples (Keep is the safe answer).
        var key = ToolWindowKey.ForOpener(ToolKind.Chart, ToolWindowKey.WatchListOpener);
        var open = ToolWindows.Find(key);
        var openVm = open?.DataContext as MultiTrendViewModel;
        var requested = rows.Select(r => (r.Entry.Device.ToString(System.Globalization.CultureInfo.InvariantCulture), r.Entry.Point)).ToList();
        // Refresh, Remove and Clear rebuild the rows; a chart still sampling the old ones gets no new values, so it is not reused.
        var current = openVm is null || openVm.Rows.All(r => vm.Rows.Contains(r));
        switch (ChartReuse.Decide(openVm?.Points, openVm?.SampleCount ?? 0, requested, current))
        {
            case ChartReuseChoice.BringForward:
                ToolWindows.BringForward(key);
                return;
            case ChartReuseChoice.AskFirst when !AskReplace(key, open!, openVm!, requested.Count, current):
                ToolWindows.BringForward(key);
                vm.Status = "Kept the open chart and its samples. Next step: Export in the chart to keep them, then Chart again.";
                return;
        }
        ToolWindows.Show(key, new MultiTrendWindow(new MultiTrendViewModel(rows, PickCsv)) { Owner = this });
    }

    /// <summary>The open chart is brought forward (restored if minimised) before the question, so the tech sees what would go.</summary>
    private static bool AskReplace(ToolWindowKey key, Window open, MultiTrendViewModel openVm, int requested, bool current)
    {
        ToolWindows.BringForward(key);
        return MultiTrendWindow.AskReplace(open, openVm.SampleCount, openVm.Points.Count, requested, current);
    }

    /// <summary>
    /// The charts opened from here are owned by this window, so closing it closes them and discards their samples: Esc asks first
    /// when any chart has some (the chart's own Esc asks the same).
    /// </summary>
    EscapeChoice IToolWindow.OnEscape()
    {
        var samples = OwnedWindows.OfType<MultiTrendWindow>()
            .Sum(w => w.DataContext is MultiTrendViewModel vm ? vm.SampleCount : 0);
        return samples > 0
            ? EscapeToClose.AskFirst(this, $"Close the watch list and its chart, discarding {samples} sample(s)?",
                "Closing the watch list also closes the chart opened from it, and the chart's samples are only kept while it is open. " +
                "To keep them, choose Keep them open and use Export in the chart first.",
                "Close and discard", "Keep them open")
            : EscapeChoice.Close;
    }

    private string? PickCsv(string suggested) => FileDialogs.Save(FileDialogs.ActiveOwner(this), "Export chart", suggested, "CSV (*.csv)|*.csv", ".csv");
}
