using System.Windows;

namespace BACprobe.App;

/// <summary>A temporary live trend of one point. Samples while open; one window per point (a second press brings it forward), several points side by side.</summary>
public partial class LiveTrendWindow : Window, IToolWindow
{
    public LiveTrendWindow(LiveTrendViewModel viewModel)
    {
        InitializeComponent();
        WindowFit.Apply(this);
        DataContext = viewModel;
        Loaded += (_, _) => viewModel.Start();
        Closed += (_, _) => viewModel.Dispose(); // stops sampling: no more requests to the controller
    }

    /// <summary>Closing discards the samples, so Esc asks first once there are any.</summary>
    EscapeChoice IToolWindow.OnEscape() =>
        DataContext is LiveTrendViewModel { SampleCount: > 0 and var n }
            ? EscapeToClose.AskFirst(this, $"Close and discard {n} sample(s)?",
                "The samples are only kept while this window is open. To keep them, choose Keep sampling and use Export first.",
                "Close and discard", "Keep sampling")
            : EscapeChoice.Close;
}
