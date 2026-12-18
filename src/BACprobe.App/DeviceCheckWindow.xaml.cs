using System.Windows;

namespace BACprobe.App;

/// <summary>"Check this device": steps live, then the verdict. Reads only. Closed by the main window when the connection is replaced.</summary>
public partial class DeviceCheckWindow : Window, IToolWindow
{
    public DeviceCheckWindow(DeviceCheckViewModel viewModel)
    {
        InitializeComponent();
        WindowFit.Apply(this);
        DataContext = viewModel;
        viewModel.TargetChanged += device =>
            ToolWindows.Rekey(this, Core.ToolWindows.ToolWindowKey.ForDevice(Core.ToolWindows.ToolKind.DeviceCheck, device));
        Loaded += (_, _) => { if (viewModel.RunCommand.CanExecute(null)) viewModel.RunCommand.Execute(null); };
        Closed += (_, _) => viewModel.Dispose(); // nothing more goes on the wire once it is closed
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
