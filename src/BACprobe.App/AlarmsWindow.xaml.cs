using System.Windows;
using System.Windows.Input;

namespace BACprobe.App;

/// <summary>Every device's active and unacknowledged alarms, explained; acknowledge one, or jump to its point.</summary>
public partial class AlarmsWindow : Window, IToolWindow
{
    private readonly AlarmsViewModel _vm;

    public AlarmsWindow(AlarmsViewModel viewModel)
    {
        InitializeComponent();
        WindowFit.Apply(this);
        DataContext = _vm = viewModel;
        Loaded += (_, _) => { if (viewModel.RefreshCommand.CanExecute(null)) viewModel.RefreshCommand.Execute(null); };
        Closed += (_, _) => viewModel.Dispose();
    }

    /// <summary>
    /// While a request is going out (a refresh, an acknowledgement, adding or removing BACprobe as a recipient), Esc waits: closing
    /// half way through an add could leave a recipient entry with nobody tracking it. The X button still works.
    /// </summary>
    EscapeChoice IToolWindow.OnEscape()
    {
        if (!_vm.IsBusy) return EscapeChoice.Close;
        _vm.Status = "Still talking to the devices. Esc closes this window once that has finished.";
        return EscapeChoice.Ignore;
    }

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.GoToPointCommand.CanExecute(null)) _vm.GoToPointCommand.Execute(null);
    }
}
