using System.Windows;
using System.Windows.Threading;
using BACprobe.Core;

namespace BACprobe.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // An error nothing else caught must never close the app silently: that would forget the overrides this session left
        // in place (they are also kept on disk, see LeftInPlaceStore, but the tech should hear about it now).
        DispatcherUnhandledException += OnUiThreadError;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            // Closing a connection aborts the BACnet library's pending UDP receive, and the library never looks at that
            // receive's result: noise, not a bug (see BackgroundErrors). Every other unobserved error still gets a file.
            if (!BackgroundErrors.IsClosedSocketNoise(args.Exception)) CrashLog.Write(args.Exception, "background task");
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => CrashLog.Write(args.ExceptionObject as Exception, "fatal");

        EscapeToClose.Register(); // Esc closes tool windows and drop-downs, in one place
        FilterBox.RegisterShortcut(); // Ctrl+Shift+F goes to a tool window's filter box
        ThemeManager.Apply(AppSettings.Current.Theme); // before the first window, so it never flashes the wrong colours
        base.OnStartup(e);
    }

    private bool _showingError;

    private void OnUiThreadError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var file = CrashLog.Write(e.Exception, "UI thread");
        e.Handled = true; // keep running: the tech may still have overrides to release
        if (_showingError) return; // one message at a time, even if the same error repeats
        _showingError = true;
        try
        {
            var text =
                $"Something went wrong, but BACprobe is still running: {e.Exception.Message}" + Environment.NewLine + Environment.NewLine +
                "Likely cause: a bug in BACprobe, or something unexpected from a device." + Environment.NewLine +
                "Next step: check the point or device you were working on (a write may or may not have gone through), and carry on. " +
                "Overrides you left in place are still listed and will be offered for release when you leave." +
                (file is null ? "" : Environment.NewLine + Environment.NewLine + $"Details were saved to {file} (worth attaching to a bug report).");
            if (MainWindow is { IsVisible: true } owner) MessageBox.Show(owner, text, "BACprobe", MessageBoxButton.OK, MessageBoxImage.Warning);
            else MessageBox.Show(text, "BACprobe", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _showingError = false; }
    }

    /// <summary>The "Learn more" link under a finding: opens the lesson that explains it.</summary>
    private void OnLearnMore(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FindingRow { LessonId: { } id } }) LessonWindow.Open(id);
    }
}
