using System.Windows;

namespace BACprobe.App;

/// <summary>Several watched points on one chart, sampled from the watch list. Closing it discards the samples.</summary>
public partial class MultiTrendWindow : Window, IToolWindow
{
    public MultiTrendWindow(MultiTrendViewModel viewModel)
    {
        InitializeComponent();
        WindowFit.Apply(this);
        DataContext = viewModel;
        viewModel.Sampled += Chart.Refresh;
        Closed += (_, _) =>
        {
            viewModel.Sampled -= Chart.Refresh;
            viewModel.Dispose();
        };
    }

    /// <summary>Closing discards the samples, so Esc asks first once there are any.</summary>
    EscapeChoice IToolWindow.OnEscape() =>
        DataContext is MultiTrendViewModel { SampleCount: > 0 and var n }
            ? EscapeToClose.AskFirst(this, $"Close the chart and discard {n} sample(s)?",
                "The chart's samples are only kept while this window is open. To keep them, choose Keep the chart and use Export first.",
                "Close and discard", "Keep the chart")
            : EscapeChoice.Close;
}
