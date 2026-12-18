using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BACprobe.Core.Browsing;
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
    private static string Keys(ShortcutAction action) => ShortcutTable.KeysFor(action);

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
                case ShortcutScope.AnyWindow when s.Action == ShortcutAction.FilterList:
                    // Tool windows: FilterBox.RegisterShortcut. Here: the box of the pane in use.
                    InputBindings.Add(new KeyBinding(new RelayCommand(() => FocusFilter(vm)), gesture));
                    break;
                case ShortcutScope.DeviceList:
                    DeviceList.InputBindings.Add(new KeyBinding(new RelayCommand(() =>
                    {
                        if (vm.SelectedDevice is null) vm.Status = $"Pick a device first, then press {Keys(s.Action)} to copy its address.";
                        else vm.CopyDeviceAddressCommand.Execute(null);
                    }), gesture));
                    break;
                case ShortcutScope.PointList:
                    var value = s.Action == ShortcutAction.CopyPointValue;
                    var copy = new RelayCommand(() =>
                    {
                        // In the folders, a folder is not a point: the point picked before it is still "selected" for the detail pane.
                        if (vm.SelectedObject is null || (PointTree.IsKeyboardFocusWithin && PointTree.SelectedItem is StructureNode { Point: null }))
                            vm.Status = $"Pick a point first, then press {Keys(s.Action)} to copy its {(value ? "value" : "name")}.";
                        else (value ? vm.CopyObjectValueCommand : vm.CopyObjectNameCommand).Execute(null);
                    });
                    PointsGrid.InputBindings.Add(new KeyBinding(copy, gesture));
                    PointTree.InputBindings.Add(new KeyBinding(copy, gesture));
                    break;
                case ShortcutScope.ValueBox:
                    // The override form's boxes open the Write... confirmation; the property Change box opens Change...
                    var write = Run(vm.WriteSelectedCommand,
                        $"Nothing to confirm yet: type a value (or pick a state) and a priority, and wait for a write being sent to finish. Then press {Keys(s.Action)}.");
                    OverrideValueBox.InputBindings.Add(new KeyBinding(write, gesture));
                    StateBox.InputBindings.Add(new KeyBinding(write, gesture));
                    PriorityBox.InputBindings.Add(new KeyBinding(write, gesture));
                    PropertyEditBox.InputBindings.Add(new KeyBinding(
                        Run(vm.EditPropertyCommand, $"Nothing to confirm yet: type the new value, and wait for a change being sent to finish. Then press {Keys(s.Action)}."), gesture));
                    break;
            }
        }

        // Tooltips that name two keys, or a sentence a markup extension cannot build; still from the table.
        OverrideValueBox.ToolTip = "A number for analog points; 1, 2, 3... for multi-state points whose states have no names. " +
            $"{Keys(ShortcutAction.OverrideValueBox)} comes here; {Keys(ShortcutAction.OpenWriteConfirmation)} opens the Write... confirmation.";
        ReadOnlyToggle.ToolTip = "Read-only: look but do not touch. Nothing can be written or acknowledged while it is on. Remembered for next time. " +
            $"{Keys(ShortcutAction.ReadOnlyOn)} turns it on; only a click here turns it off.";
        MoreWatchButton.SetBinding(ContentProperty, new System.Windows.Data.Binding(nameof(MainViewModel.WatchButtonText))
        {
            Converter = new WithKeysConverter(ShortcutAction.WatchList),
        });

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
        const string Busy = "wait for the scan, export, job or write in progress to finish";
        return action switch
        {
            ShortcutAction.Scan => Run(vm.ScanCommand, $"Scan is not available yet: pick an adapter that passed pre-flight, and {Busy}."),
            ShortcutAction.OpenJob => Run(vm.OpenJobCommand, $"Opening a job is not available right now: {Busy}."),
            ShortcutAction.SaveJob => Run(vm.SaveJobCommand, $"Nothing to save yet, or busy: scan first ({Keys(ShortcutAction.Scan)}), and {Busy}."),
            ShortcutAction.ExportDevice => Run(vm.ExportSelectedCommand, $"Export is not available right now: pick a device, and {Busy}."),
            ShortcutAction.Find => Run(vm.OpenFindCommand, $"Find needs devices: scan first ({Keys(ShortcutAction.Scan)}) or open a job ({Keys(ShortcutAction.OpenJob)})."),
            ShortcutAction.Alarms => Run(vm.OpenAlarmsCommand, $"Alarms need a live connection: scan first ({Keys(ShortcutAction.Scan)})."),
            ShortcutAction.WatchList => Run(vm.OpenWatchCommand, "The watch list is not available right now."),
            ShortcutAction.WatchPoint => Run(vm.WatchSelectedCommand, $"Pick a point first, then press {Keys(action)} to put it on the watch list."),
            // The command itself says why it cannot run (a saved job is open, the MS/TP adapter is gone).
            ShortcutAction.CheckDevice => new RelayCommand(() => vm.CheckDeviceCommand.Execute(null)),
            ShortcutAction.LiveValues => new RelayCommand(() =>
            {
                if (vm.CanUseLive) vm.IsLive = !vm.IsLive;
                else vm.Status = $"Live values need a live connection and a device: scan ({Keys(ShortcutAction.Scan)}) and pick a device first.";
            }),
            ShortcutAction.DevicesPane => new RelayCommand(() => FocusPane(0, vm)),
            ShortcutAction.PointsPane => new RelayCommand(() => FocusPane(1, vm)),
            ShortcutAction.DetailPane => new RelayCommand(() => FocusPane(2, vm)),
            // From outside the three panes (toolbar, menu), next is the first pane and previous the last.
            ShortcutAction.NextPane => new RelayCommand(() => FocusPane(CurrentPane() is var p and >= 0 ? (p + 1) % 3 : 0, vm)),
            ShortcutAction.PreviousPane => new RelayCommand(() => FocusPane(CurrentPane() is var p and >= 0 ? (p + 2) % 3 : 2, vm)),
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
        if (vm.Devices.Count == 0)
        {
            vm.Status = $"No devices yet: press {Keys(ShortcutAction.Scan)} to scan, or {Keys(ShortcutAction.OpenJob)} to open a job.";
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
                var content = vm.ShowPointDetail ? PointScroll : vm.ShowDeviceCard ? DeviceCardScroll : null;
                if (content is null)
                {
                    vm.Status = "Pick a device or a point first: the right-hand pane shows it.";
                    break;
                }
                // Its first button or box; with none (a device card in read-only mode), the pane itself for as long as it has the
                // focus, so the arrow keys scroll it. Made focusable only then: otherwise a click on blank space would take the focus.
                if (content.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))) break;
                content.Focusable = true;
                content.LostKeyboardFocus += Unfocusable;
                content.Focus();
                break;
        }

        static void Unfocusable(object sender, KeyboardFocusChangedEventArgs e)
        {
            var scroll = (ScrollViewer)sender;
            scroll.LostKeyboardFocus -= Unfocusable;
            scroll.Focusable = false;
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

    /// <summary>
    /// Ctrl+Shift+F: the filter box of the list being used: the network check drop-down's, the write log's, or the devices, points or
    /// properties pane's. From anywhere else (the toolbar, the menu), the point list's, or failing that the first one showing.
    /// </summary>
    private void FocusFilter(MainViewModel vm)
    {
        DependencyObject? area =
            NetworkCheckPopup is { IsOpen: true, Child.IsKeyboardFocusWithin: true } ? NetworkCheckPopup.Child
            : WriteLogDrawer.IsKeyboardFocusWithin ? WriteLogDrawer
            : DevicesPane.IsKeyboardFocusWithin ? DevicesPane
            : DetailPane.IsKeyboardFocusWithin ? DetailPane
            : PointsPane;
        var box = FilterBox.FirstVisibleIn(area) ?? FilterBox.FirstVisibleIn(PointsPane) ?? FilterBox.FirstVisibleIn(this);
        if (box is not null)
        {
            box.FocusText();
            return;
        }
        vm.Status = vm.Devices.Count == 0
            ? $"Nothing to filter yet: press {Keys(ShortcutAction.Scan)} to scan, or {Keys(ShortcutAction.OpenJob)} to open a job."
            : "Nothing to filter here. The folders view has no filter: switch Folders off to filter the point list.";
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
            ? $"Pick a point first: {Keys(ShortcutAction.OverrideValueBox)} goes to its override value."
            : vm.ReadOnlyMode
                ? "Read-only is on, so there is no override form. Switch Read-only off on the toolbar to override a point."
                : "This point cannot be overridden from here (it has no value BACprobe can write).";
    }
}
