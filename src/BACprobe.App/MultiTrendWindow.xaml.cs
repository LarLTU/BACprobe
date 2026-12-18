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

    /// <summary>
    /// A Chart press for other points while this opener's chart has samples (<see cref="Core.ToolWindows.ChartReuse"/>): replace it?
    /// Keep is focused and is the Esc answer, so a stray Enter never discards samples. Over the open chart, so the tech sees what goes.
    /// </summary>
    public static bool AskReplace(Window over, int samples, int openPoints, int requestedPoints, bool openIsCurrent = true)
    {
        var (headline, body) = Core.ToolWindows.ChartReuse.Question(samples, openPoints, requestedPoints, openIsCurrent);
        return PromptWindow.Show(over, new Core.Writing.PromptContent("Chart", headline, [], body),
            [new PromptButton("Replace the chart"), new PromptButton("Keep the open chart", IsCancel: true)], focusIndex: 1) == 0;
    }

    /// <summary>Closing discards the samples, so Esc asks first once there are any.</summary>
    EscapeChoice IToolWindow.OnEscape() =>
        DataContext is MultiTrendViewModel { SampleCount: > 0 and var n }
            ? EscapeToClose.AskFirst(this, $"Close the chart and discard {n} sample(s)?",
                "The chart's samples are only kept while this window is open. To keep them, choose Keep the chart and use Export first.",
                "Close and discard", "Keep the chart")
            : EscapeChoice.Close;
}
