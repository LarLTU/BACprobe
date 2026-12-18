using System.Windows;
using BACprobe.Core.Trends;

namespace BACprobe.App;

/// <summary>The points being watched across devices, kept current. Reads only.</summary>
public partial class WatchWindow : Window, IToolWindow
{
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
        new MultiTrendWindow(new MultiTrendViewModel(rows, PickCsv)) { Owner = this }.Show();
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
