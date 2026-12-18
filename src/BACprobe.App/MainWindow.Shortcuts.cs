using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BACprobe.Core.Shortcuts;
using CommunityToolkit.Mvvm.Input;

namespace BACprobe.App;

/// <summary>
/// The main window's keyboard shortcuts, built from <see cref="ShortcutTable"/> (the one list of keys, also behind the menu's
/// gesture text, the tooltips and Help > Keyboard shortcuts). Main-window keys are window input bindings, so they work from a list,
/// a text box (none of them is a key a text box uses: tested in Core) or a drop-down, and for toolbar buttons hidden in "More".
/// Scoped keys (Ctrl+C in a list, Ctrl+Enter in a value box) are bindings on those elements only. Esc and Ctrl+W are EscapeToClose's.
/// No shortcut writes: Ctrl+Enter runs the same command as the Write... / Change... button, which asks first.
/// </summary>
public partial class MainWindow
{
    private void BindShortcuts(MainViewModel vm)
    {
        foreach (var s in ShortcutTable.All)
        {
            var gesture = ShortcutKeys.Gesture(s);
            switch (s.Scope)
            {
                case ShortcutScope.MainWindow:
                    InputBindings.Add(new KeyBinding(MainCommand(vm, s.Action), gesture));
                    break;
                case ShortcutScope.DeviceList:
                    DeviceList.InputBindings.Add(new KeyBinding(Run(vm.CopyDeviceAddressCommand, "Pick a device first, then press Ctrl+C to copy its address."), gesture));
                    break;
                case ShortcutScope.PointList:
                    var copy = s.Action == ShortcutAction.CopyPointValue
                        ? Run(vm.CopyObjectValueCommand, "Pick a point first, then press Ctrl+Shift+C to copy its value.")
                        : Run(vm.CopyObjectNameCommand, "Pick a point first, then press Ctrl+C to copy its name.");
                    PointsGrid.InputBindings.Add(new KeyBinding(copy, gesture));
                    PointTree.InputBindings.Add(new KeyBinding(copy, gesture));
                    break;
                case ShortcutScope.ValueBox:
                    // The override form's boxes open the Write... confirmation; the property Change box opens Change...
                    var write = Run(vm.WriteSelectedCommand, "Type a value first (a number, or pick a state), then press Ctrl+Enter.");
                    OverrideValueBox.InputBindings.Add(new KeyBinding(write, gesture));
                    StateBox.InputBindings.Add(new KeyBinding(write, gesture));
                    PriorityBox.InputBindings.Add(new KeyBinding(write, gesture));
                    PropertyEditBox.InputBindings.Add(new KeyBinding(
                        Run(vm.EditPropertyCommand, "Type the new value first, then press Ctrl+Enter."), gesture));
                    break;
            }
        }

        RelayCommand Run(ICommand command, string whyNot) => RunOrSay(vm, command, whyNot);
    }

    /// <summary>Run a view-model command if it can run now, otherwise say why in the status bar (a key that silently does nothing looks broken).</summary>
    private static RelayCommand RunOrSay(MainViewModel vm, ICommand command, string whyNot) => new(() =>
    {
        if (command.CanExecute(null)) command.Execute(null);
        else vm.Status = whyNot;
    });

    private RelayCommand MainCommand(MainViewModel vm, ShortcutAction action)
    {
        return action switch
        {
            ShortcutAction.Scan => Run(vm.ScanCommand, "Scan is not available yet: pick an adapter that passed pre-flight, and wait for anything running to finish."),
            ShortcutAction.OpenJob => Run(vm.OpenJobCommand, "Wait for the scan, export or write in progress to finish, then open the job."),
            ShortcutAction.SaveJob => Run(vm.SaveJobCommand, "Nothing to save yet: scan first (F5), or wait for the scan or export in progress to finish."),
            ShortcutAction.ExportDevice => Run(vm.ExportSelectedCommand, "Pick a device first, then press Ctrl+E to export its points."),
            ShortcutAction.Find => Run(vm.OpenFindCommand, "Find needs devices: scan first (F5) or open a job (Ctrl+O)."),
            ShortcutAction.Alarms => Run(vm.OpenAlarmsCommand, "Alarms need a live connection: scan first (F5)."),
            ShortcutAction.WatchList => Run(vm.OpenWatchCommand, "The watch list is not available right now."),
            ShortcutAction.WatchPoint => Run(vm.WatchSelectedCommand, "Pick a point first, then press Ctrl+D to put it on the watch list."),
            ShortcutAction.LiveValues => new RelayCommand(() =>
            {
                if (vm.CanUseLive) vm.IsLive = !vm.IsLive;
                else vm.Status = "Live values need a live connection and a device: scan (F5) and pick a device first.";
            }),
            ShortcutAction.DevicesPane => new RelayCommand(() => FocusPane(0, vm)),
            ShortcutAction.PointsPane => new RelayCommand(() => FocusPane(1, vm)),
            ShortcutAction.DetailPane => new RelayCommand(() => FocusPane(2, vm)),
            ShortcutAction.NextPane => new RelayCommand(() => FocusPane((CurrentPane() + 1) % 3, vm)),
            ShortcutAction.PreviousPane => new RelayCommand(() => FocusPane((CurrentPane() + 2) % 3, vm)),
            ShortcutAction.OverrideValueBox => new RelayCommand(() => FocusOverrideBox(vm)),
            ShortcutAction.ReadOnlyOn => new RelayCommand(() =>
            {
                // Only ever ON: turning writes back on is a deliberate click on the toolbar.
                vm.Status = vm.ReadOnlyMode ? "Read-only is already on." : "Read-only is on: nothing can be written or acknowledged. Turn it off on the toolbar when you need to.";
                vm.ReadOnlyMode = true;
            }),
            ShortcutAction.Lessons => new RelayCommand(() => LessonWindow.Open()),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Not a main-window shortcut."),
        };

        RelayCommand Run(ICommand command, string whyNot) => RunOrSay(vm, command, whyNot);
    }

    /// <summary>Which pane has the keyboard focus: 0 devices, 1 points, 2 detail; -1 for none (the toolbar, the menu...).</summary>
    private int CurrentPane() =>
        DevicesPane.IsKeyboardFocusWithin ? 0 : PointsPane.IsKeyboardFocusWithin ? 1 : DetailPane.IsKeyboardFocusWithin ? 2 : -1;

    private void FocusPane(int pane, MainViewModel vm)
    {
        if (pane < 0) pane = 0;
        if (vm.Devices.Count == 0)
        {
            vm.Status = "No devices yet: press F5 to scan, or Ctrl+O to open a job.";
            return;
        }
        switch (pane)
        {
            case 0:
                FocusListItem(DeviceList);
                break;
            case 1 when vm.ShowTree:
                if (!PointTree.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))) PointTree.Focus();
                break;
            case 1:
                FocusGridRow(PointsGrid);
                break;
            default:
                var content = vm.ShowPointDetail ? (ScrollViewer)PointScroll : vm.ShowDeviceCard ? DeviceCardScroll : null;
                if (content is null)
                {
                    vm.Status = "Pick a device or a point first: the right-hand pane shows it.";
                    break;
                }
                // Its first button or box; with none (a device card in read-only mode), the pane itself, so the arrow keys scroll it.
                if (!content.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)))
                {
                    content.Focusable = true;
                    content.Focus();
                }
                break;
        }
    }

    /// <summary>The list's selected item (or its first) gets the focus, so the arrow keys carry on from there.</summary>
    private static void FocusListItem(ListBox list)
    {
        var item = list.SelectedItem ?? (list.Items.Count > 0 ? list.Items[0] : null);
        if (item is not null)
        {
            list.ScrollIntoView(item);
            list.UpdateLayout();
            if (list.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem container && container.Focus()) return;
        }
        list.Focus();
    }

    /// <summary>The selected row's first cell (or the first row's) gets the focus: a DataGrid's arrow keys move from its current cell.</summary>
    private static void FocusGridRow(DataGrid grid)
    {
        var item = grid.SelectedItem ?? (grid.Items.Count > 0 ? grid.Items[0] : null);
        if (item is not null && grid.Columns.Count > 0)
        {
            grid.ScrollIntoView(item);
            grid.UpdateLayout();
            grid.CurrentCell = new DataGridCellInfo(item, grid.Columns[0]);
            if (grid.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow row
                && grid.Columns[0].GetCellContent(row)?.Parent is DataGridCell cell && cell.Focus()) return;
        }
        grid.Focus();
    }

    /// <summary>F2: the override form's value box (or state list), when the form is shown; otherwise say why it is not.</summary>
    private void FocusOverrideBox(MainViewModel vm)
    {
        if (vm.ShowOverridePanel)
        {
            if (vm.IsStateSelected) StateBox.Focus();
            else
            {
                OverrideValueBox.Focus();
                OverrideValueBox.SelectAll();
            }
            return;
        }
        vm.Status = vm.SelectedObject is null
            ? "Pick a point first: F2 goes to its override value."
            : vm.ReadOnlyMode
                ? "Read-only is on, so there is no override form. Switch Read-only off on the toolbar to override a point."
                : "This point cannot be overridden from here (it has no value BACprobe can write).";
    }
}
