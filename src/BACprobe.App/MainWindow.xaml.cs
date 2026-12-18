using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using BACprobe.Core.Export;
using BACprobe.Core.Settings;
using BACprobe.Core.Writing;

namespace BACprobe.App;

public partial class MainWindow : Window
{
    private bool _closeApproved;

    /// <summary>
    /// The button a confirmation that sends something to a device opens on: Cancel (the second of [confirm, Cancel]), so Enter is
    /// never the confirm. The prompts on the way out (release what this session left?) keep Release focused: giving control back
    /// is the safe answer there, and Go back is still Esc.
    /// </summary>
    private const int CancelFocused = 1;

    private void OnOpenLessons(object sender, RoutedEventArgs e) => LessonWindow.Open();

    private void OnOpenShortcuts(object sender, RoutedEventArgs e) => ShortcutsWindow.Open();

    /// <summary>View > Go to devices / points / the selected point: the same as Ctrl+1, 2, 3.</summary>
    private void OnGoToPane(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && int.TryParse(tag, out var pane) && DataContext is MainViewModel vm)
            Dispatcher.BeginInvoke(() => FocusPane(pane, vm), System.Windows.Threading.DispatcherPriority.Input); // after the menu gives focus back
    }

    private void OnAbout(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    private void OnExit(object sender, RoutedEventArgs e) => Close();

    private void OnTreeSelected(object sender, RoutedPropertyChangedEventArgs<object> e) =>
        (DataContext as MainViewModel)?.SelectFromTree(e.NewValue as Core.Browsing.StructureNode); // still asks about overrides left in place (OnClosing)

    /// <summary>File > Job name and notes: the same drop-down as the Job button.</summary>
    private void OnJobDetails(object sender, RoutedEventArgs e)
    {
        JobPopup.IsOpen = true;
        Dispatcher.BeginInvoke(() => JobNameBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>Tools > Check BBMD: straight to the check when a BBMD is entered, otherwise to the box where it goes.</summary>
    private void OnCheckBbmd(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.CheckBbmdCommand.CanExecute(null))
        {
            vm.CheckBbmdCommand.Execute(null);
            return;
        }
        ScanOptionsPopup.IsOpen = true;
        Dispatcher.BeginInvoke(() => BbmdBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void OnNetworkCheck(object sender, RoutedEventArgs e) => NetworkCheckPopup.IsOpen = true;

    /// <summary>
    /// A toolbar button that opens its drop-down (named in its Tag). Clicking outside closes it. Keyboard focus moves into it, since
    /// a drop-down is its own window that Tab never reaches (the More drop-down is the only way to Alarms and Watch list on a narrow screen).
    /// </summary>
    private void OnOpenPopup(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string name } || FindName(name) is not System.Windows.Controls.Primitives.Popup popup) return;
        popup.IsOpen = true;
        Dispatcher.BeginInvoke(() => popup.Child?.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First)),
            System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>A button clicked inside a drop-down (named in the sender's Tag): close it, so it does not stay over the window the button opens.</summary>
    private void OnClosePopup(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string name } && FindName(name) is System.Windows.Controls.Primitives.Popup popup) popup.IsOpen = false;
    }

    /// <summary>
    /// The mouse wheel over the properties list inside the scrolling point pane: the list scrolls while it can, then the pane does.
    /// Without this the list swallows every wheel turn, so on a short screen the pane never moved while the pointer was over it.
    /// </summary>
    private void OnPointScrollWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (PointScroll.ScrollableHeight <= 0) return;
        var d = e.OriginalSource as DependencyObject;
        for (; d is not null && d != PointScroll; d = Parent(d))
        {
            if (d is not System.Windows.Controls.ScrollViewer inner) continue;
            var canScroll = e.Delta > 0 ? inner.VerticalOffset > 0 : inner.VerticalOffset < inner.ScrollableHeight;
            if (canScroll) return; // the list takes this turn
        }
        if (d is null) return; // an open drop-down (its own window): leave it alone
        for (var i = 0; i < Math.Max(1, SystemParameters.WheelScrollLines); i++) // as far as a ScrollViewer's own wheel step
        {
            if (e.Delta > 0) PointScroll.LineUp(); else PointScroll.LineDown();
        }
        e.Handled = true;

        static DependencyObject? Parent(DependencyObject d) =>
            d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
    }

    /// <summary>
    /// The device list's selection, by hand instead of a two-way binding: when the device filter hides the selected device, the list
    /// drops its selection, but the device stays selected (its points and details stay on screen, as in a file explorer with a filter);
    /// a click on another device, or the device leaving the list (a new scan), still changes it. When the filter shows the device
    /// again, the list selects it again (<see cref="ReselectHiddenDevice"/>).
    /// </summary>
    private void OnDeviceSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (DeviceList.SelectedItem is DeviceRow row) vm.SelectedDevice = row;
        else if (vm.SelectedDevice is { } current && !vm.Devices.Contains(current)) vm.SelectedDevice = null;
    }

    // Set while this window changes the point grid's selection itself (Go to point, Folders), so that change is not reported back.
    private bool _syncingPoints;

    /// <summary>
    /// The point grid's selection, by hand instead of a SelectedItem binding: the view model is told every selected row, in the
    /// order the list shows them (it picks SelectedObject only when there is exactly one). Rows a filter hides drop out of the
    /// grid's selection on their own, and so out of the view model's.
    /// </summary>
    private void OnPointSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_syncingPoints || DataContext is not MainViewModel vm) return;
        vm.SetPointSelection(SelectedPointsInListOrder());
    }

    private List<ObjectRow> SelectedPointsInListOrder()
    {
        var picked = PointsGrid.SelectedItems;
        if (picked.Count <= 1) return [.. picked.OfType<ObjectRow>()];
        var set = picked.OfType<ObjectRow>().ToHashSet();
        return [.. PointsGrid.Items.OfType<ObjectRow>().Where(set.Contains)];
    }

    /// <summary>The view model picked one point (Go to point, the folder tree): the grid selects exactly that row.</summary>
    private void SelectOnlyPoint(ObjectRow row)
    {
        if (PointsGrid.SelectedItems.Count == 1 && ReferenceEquals(PointsGrid.SelectedItem, row)) return;
        _syncingPoints = true;
        try
        {
            // Clear first: when the row is already the grid's SelectedItem (the first of several), setting it again changes nothing
            // and the other rows would stay selected under one point's detail pane.
            PointsGrid.UnselectAll();
            PointsGrid.SelectedItem = row;
        }
        finally { _syncingPoints = false; }
    }

    private void ReselectHiddenDevice()
    {
        if (DataContext is MainViewModel { SelectedDevice: { } device } && DeviceList.SelectedItem is null && DeviceList.Items.Contains(device))
            DeviceList.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, device); // keeps the binding
    }

    private void OnOpenLogFolder(object sender, RoutedEventArgs e)
    {
        var folder = Path.GetDirectoryName(WriteLog.DefaultPath)!;
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not open {folder}: {ex.Message}", "BACprobe", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>View > Theme: switch now and remember it.</summary>
    private void OnTheme(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } || !Enum.TryParse<ThemeChoice>(tag, out var choice)) return;
        ThemeManager.Apply(choice);
        AppSettings.Update(s => s with { Theme = choice });
        ShowThemeChoice();
    }

    private void ShowThemeChoice()
    {
        ThemeSystem.IsChecked = ThemeManager.Choice == ThemeChoice.System;
        ThemeLight.IsChecked = ThemeManager.Choice == ThemeChoice.Light;
        ThemeDark.IsChecked = ThemeManager.Choice == ThemeChoice.Dark;
    }

    public MainWindow()
    {
        InitializeComponent();
        WindowFit.Apply(this);
        ShowThemeChoice();
        if (DataContext is MainViewModel vm)
        {
            // The device list groups by network (this subnet first, then each routed network), in device-number order.
            var devices = CollectionViewSource.GetDefaultView(vm.Devices);
            devices.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DeviceRow.NetworkLabel)));
            devices.SortDescriptions.Add(new SortDescription(nameof(DeviceRow.NetworkSort), ListSortDirection.Ascending));
            devices.SortDescriptions.Add(new SortDescription(nameof(DeviceRow.Instance), ListSortDirection.Ascending));
            ((System.Collections.Specialized.INotifyCollectionChanged)DeviceList.Items).CollectionChanged += (_, _) => ReselectHiddenDevice();
            vm.PointSelectionRequested += SelectOnlyPoint;
            // The folder tree picks one point at a time: switching Folders on with several points selected drops the selection
            // rather than leave a card for points the tree cannot show as selected.
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.ShowTree) && vm.ShowTree && PointsGrid.SelectedItems.Count > 1) PointsGrid.UnselectAll();
            };

            // Every confirmation goes through PromptWindow, so they all look and read the same.
            vm.ConfirmWrite = request =>
            {
                try
                {
                    // Every write confirmation starts with Cancel focused, so a stray Enter (or Ctrl+Enter held down in the
                    // override box) cannot confirm: the tech clicks the confirm button, or Shift+Tab to it and presses Space.
                    return PromptWindow.Show(this, Prompts.ForWrite(request),
                        [new PromptButton(request.ConfirmLabel), new PromptButton("Cancel", IsCancel: true)], focusIndex: CancelFocused) == 0;
                }
                catch (Exception ex)
                {
                    // Last resort, so a broken dialog never looks like "nothing happened" and never writes without a confirmation.
                    MessageBox.Show(this, "BACprobe could not show the confirmation, so nothing was written." + Environment.NewLine + Environment.NewLine + ex.Message,
                        "Something went wrong", MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }
            };
            vm.ConfirmDeviceAction = request =>
            {
                try
                {
                    // Cancel focused; restarts and mutes also keep the confirm button off until the device number is typed.
                    var choice = PromptWindow.Show(this, Prompts.ForDeviceAction(request),
                        [new PromptButton(request.ConfirmLabel), new PromptButton("Cancel", IsCancel: true)], out var password,
                        focusIndex: CancelFocused);
                    return (choice == 0, password);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "BACprobe could not show the confirmation, so nothing was sent." + Environment.NewLine + Environment.NewLine + ex.Message,
                        "Something went wrong", MessageBoxButton.OK, MessageBoxImage.Error);
                    return (false, null);
                }
            };
            vm.ConfirmAlarmListen = requests =>
            {
                try
                {
                    var owner = OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? this;
                    return PromptWindow.Show(owner, Prompts.ForAlarmListen(requests),
                        [new PromptButton(requests[0].ConfirmLabel), new PromptButton("Cancel", IsCancel: true)], focusIndex: CancelFocused) == 0;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "BACprobe could not show the confirmation, so nothing was changed." + Environment.NewLine + Environment.NewLine + ex.Message,
                        "Something went wrong", MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }
            };
            vm.ConfirmPropertyWrite = request =>
            {
                try
                {
                    // Cancel focused, as for every write (Ctrl+Enter in the Change box opens this).
                    return PromptWindow.Show(this, Prompts.ForPropertyWrite(request),
                        [new PromptButton(request.ConfirmLabel), new PromptButton("Cancel", IsCancel: true)], focusIndex: CancelFocused) == 0;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "BACprobe could not show the confirmation, so nothing was written." + Environment.NewLine + Environment.NewLine + ex.Message,
                        "Something went wrong", MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }
            };
            vm.ConfirmOutOfService = request =>
            {
                try
                {
                    return PromptWindow.Show(this, Prompts.ForOutOfService(request),
                        [new PromptButton(request.ConfirmLabel), new PromptButton("Cancel", IsCancel: true)], focusIndex: CancelFocused) == 0;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "BACprobe could not show the confirmation, so nothing was changed." + Environment.NewLine + Environment.NewLine + ex.Message,
                        "Something went wrong", MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }
            };
            vm.ConfirmAck = request =>
            {
                try
                {
                    // Over the alarm list when that is where the tech pressed Acknowledge. Cancel focused, as for every write.
                    var owner = OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? this;
                    return PromptWindow.Show(owner, Prompts.ForAck(request),
                        [new PromptButton(request.ConfirmLabel), new PromptButton("Cancel", IsCancel: true)], focusIndex: CancelFocused) == 0;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "BACprobe could not show the confirmation, so nothing was sent." + Environment.NewLine + Environment.NewLine + ex.Message,
                        "Something went wrong", MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }
            };
            vm.ShowExplanation = content => PromptWindow.Show(this, content, [new PromptButton("OK", IsCancel: true)]);
            vm.ShowWriteLogProblem = content =>
            {
                // It arrives posted, after the write that hit the file: by then the tech may have closed BACprobe (a release on the way
                // out), and a closed window cannot own a dialog. The drawer line and status bar already say it, so skip it then.
                if (_closed) return;
                try
                {
                    // In front of the tool window the write came from (an acknowledgement in the Alarms window), not behind it.
                    var owner = OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? this;
                    PromptWindow.Show(owner, content, [new PromptButton("OK", IsCancel: true)]);
                }
                catch (Exception) { /* a notice must never become a crash; the drawer and status bar still show it */ }
            };
            vm.AskOverrides = overrides => PromptWindow.Show(this, Prompts.OverridesInPlace(overrides),
                overrides.Count == 1
                    ? [new PromptButton("Release it"), new PromptButton("Leave it in place"), new PromptButton("Go back", IsCancel: true)]
                    : [new PromptButton("Release them"), new PromptButton("Leave them in place"), new PromptButton("Go back", IsCancel: true)]) switch
            {
                0 => OverrideChoice.Release,
                1 => OverrideChoice.Leave,
                _ => OverrideChoice.GoBack,
            };
            vm.AskAboutEarlierSession = left => PromptWindow.Show(this, Prompts.LeftFromEarlierSession(left),
                [new PromptButton("Remind me after the scan"), new PromptButton("Forget them", IsCancel: false)]) != 1;
            vm.AskAboutFoundFromEarlierSession = found => PromptWindow.Show(this, Prompts.FoundFromEarlierSession(found),
                [new PromptButton(found.Count == 1 ? "Release it" : "Release them"), new PromptButton("Leave in place"),
                    new PromptButton("Decide later", IsCancel: true)]) switch
            {
                0 => OverrideChoice.Release,
                1 => OverrideChoice.Leave,
                _ => OverrideChoice.GoBack,
            };
            // A newly picked point starts at the top of the detail pane (name, value, override state), not wherever the last one
            // was scrolled to. The same row coming back (a filter re-applied, live changes) keeps its place.
            ObjectRow? shownPoint = null;
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(MainViewModel.SelectedObject) || vm.SelectedObject is not { } row || ReferenceEquals(row, shownPoint)) return;
                shownPoint = row;
                PointScroll.ScrollToTop();
            };
            // After the window is up, so the prompt has an owner to sit over.
            Loaded += (_, _) => Dispatcher.BeginInvoke(vm.CheckEarlierSession, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            vm.ConfirmContinueAfterFailedRelease = failed => PromptWindow.Show(this, Prompts.ReleaseFailed(failed),
                [new PromptButton("Go back", IsCancel: true), new PromptButton("Continue anyway")]) == 1;
            // Tool windows are single-instance (ToolWindows): the view model asks BringForward before it builds a new one, and each
            // Show lists the window under its key until it closes.
            vm.BringForward = ToolWindows.BringForward;
            vm.FindOpenTool = key => ToolWindows.Find(key)?.DataContext;
            vm.ShowFind = (key, find) => ToolWindows.Show(key, new FindWindow(find) { Owner = this });
            vm.ShowTrend = (key, trend) => ToolWindows.Show(key, new TrendWindow(trend) { Owner = this });
            vm.ShowLiveTrend = (key, trend) => ToolWindows.Show(key, new LiveTrendWindow(trend) { Owner = this });
            vm.ShowBbmdCheck = (key, check) => ToolWindows.Show(key, new BbmdCheckWindow(check) { Owner = this });
            vm.ShowWatch = (key, watch) => ToolWindows.Show(key, new WatchWindow(watch) { Owner = this });
            vm.ShowChart = (key, chart) => ToolWindows.Show(key, new MultiTrendWindow(chart) { Owner = this });
            vm.ConfirmReplaceChart = (samples, open, asked) =>
                MultiTrendWindow.AskReplace(ToolWindows.Find(Core.ToolWindows.ToolWindowKey.ForOpener(Core.ToolWindows.ToolKind.Chart,
                    Core.ToolWindows.ToolWindowKey.PointListOpener)) ?? this, samples, open, asked);
            vm.PickChartFile = suggested => FileDialogs.Save(FileDialogs.ActiveOwner(this), "Export chart", suggested, "CSV (*.csv)|*.csv", ".csv");
            vm.ShowCompare = (key, compare) => ToolWindows.Show(key, new CompareWindow(compare) { Owner = this });
            vm.ShowDeviceCheck = (key, check) => ToolWindows.Show(key, new DeviceCheckWindow(check) { Owner = this });
            vm.ShowAlarms = (key, alarms) => ToolWindows.Show(key, new AlarmsWindow(alarms) { Owner = this });
            vm.ShowMstp = (key, mstp) => ToolWindows.Show(key, new MstpWindow(mstp) { Owner = this });
            // Modal: the main window is disabled while it is open, so there is only ever one.
            vm.ShowMstpConnect = connect =>
            {
                var window = new MstpConnectWindow(connect) { Owner = this };
                window.ShowDialog();
                return window.Result;
            };
            vm.PickTrendFile = suggested =>
                TrendWindow.PickFile(FileDialogs.ActiveOwner(this), suggested);
            // These windows read through the connection and the device list that opened them: close them when it is replaced
            // (a scan, a job opened, joining or leaving MS/TP), so none keeps asking a closed connection or a device that is gone.
            // Closing, not rebinding: each one holds devices, rows and sessions from the old connection, and reopening one is a
            // click (the watch list itself is kept). They are forgotten first, so the next press opens one on the new connection.
            vm.ConnectionReset += ToolWindows.CloseConnectionBound;
            vm.PickExportFile = suggested =>
            {
                if (FileDialogs.SaveWithType(this, "Export point list", suggested,
                        "Excel workbook (*.xlsx)|*.xlsx|CSV (*.csv)|*.csv|EDE file (*.csv)|*.csv") is not { } picked) return null;
                var format = picked.FilterIndex switch { 1 => ExportFormat.Xlsx, 3 => ExportFormat.Ede, _ => ExportFormat.Csv };
                return (picked.Path, format);
            };
            vm.PickJobSavePath = suggested => FileDialogs.Save(this, "Save job", suggested, "BACprobe job (*.bacprobe)|*.bacprobe", ".bacprobe");
            vm.PickReportPath = suggested => FileDialogs.Save(this, "Save handover report", suggested, "Web page (*.html)|*.html", ".html");
            vm.PickJobOpenPath = () => FileDialogs.Open(this, "Open job", "BACprobe job (*.bacprobe)|*.bacprobe|All files (*.*)|*.*");
            // Keep is the answer for Escape and has the focus, so a stray Enter never drops a file that may be fine
            // (an offline drive, a file open in another program, one saved by a newer BACprobe).
            vm.AskRemoveRecentJob = problem => !_closed && PromptWindow.Show(this, problem.Prompt,
                [new PromptButton("Remove from the list"), new PromptButton("Keep it in the list", IsCancel: true)], focusIndex: 1) == 0;
            BuildRecentMenu(vm);
            BindShortcuts(vm);
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.RecentJobs)) BuildRecentMenu(vm);
            };
        }
    }

    /// <summary>
    /// File > Open recent: one item per recent job (file name, short folder on the right, full path in the tooltip), then Clear.
    /// Built here rather than in XAML because a menu bound to a list cannot also hold the fixed Clear item without a proxy.
    /// </summary>
    private void BuildRecentMenu(MainViewModel vm)
    {
        RecentMenu.Items.Clear();
        foreach (var job in vm.RecentJobs)
            RecentMenu.Items.Add(new System.Windows.Controls.MenuItem
            {
                Header = job.MenuHeader,
                InputGestureText = job.MenuFolder,
                ToolTip = job.Path,
                Command = vm.OpenRecentJobCommand,
                CommandParameter = job.Path,
            });
        if (vm.RecentJobs.Count == 0) RecentMenu.Items.Add(new System.Windows.Controls.MenuItem { Header = "No recent jobs yet", IsEnabled = false });
        RecentMenu.Items.Add(new System.Windows.Controls.Separator());
        RecentMenu.Items.Add(new System.Windows.Controls.MenuItem { Header = "_Clear recent list", Command = vm.ClearRecentJobsCommand });
    }

    /// <summary>Set while the leave prompt (and any release) is running, so a second Alt+F4 does not start a second, concurrent release.</summary>
    private bool _resolvingClose;

    /// <summary>Disconnecting: list any overrides this session left and offer to release them first.</summary>
    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_resolvingClose)
        {
            e.Cancel = true;
            return;
        }
        // Nothing to ask about: close normally (calling Close() from inside OnClosing is not allowed).
        // A write still in progress counts too: it is only on the list once the device answers.
        if (_closeApproved || DataContext is not MainViewModel vm || (!vm.HasOverrides && !vm.IsWriting))
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true; // hold the window open while we ask (and possibly release)
        _resolvingClose = true;
        var approved = false;
        try
        {
            await Task.Yield();
            IsEnabled = false; // no new write while the releases go out; the prompts are their own windows
            approved = await vm.ResolveOverridesAsync();
        }
        catch (Exception ex)
        {
            // async void: an exception here would end the app with nothing released and nothing said. Ask instead.
            var file = CrashLog.Write(ex, "closing");
            approved = MessageBox.Show(this,
                $"BACprobe could not finish giving back what this session left in place: {ex.Message}" + Environment.NewLine + Environment.NewLine +
                "Likely cause: a bug, or the connection broke. Next step: choose No to stay and release them from each point, or Yes to close anyway " +
                "(the list is kept, and the next start reminds you)." + (file is null ? "" : $"{Environment.NewLine}{Environment.NewLine}Details: {file}"),
                "Close anyway?", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
        }
        finally
        {
            IsEnabled = true;
            _resolvingClose = false;
        }
        if (approved)
        {
            _closeApproved = true;
            Close();
        }
    }

    /// <summary>Set once the window has closed: posted notices that arrive after it are skipped (see ShowWriteLogProblem).</summary>
    private bool _closed;

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        (DataContext as IDisposable)?.Dispose();
        base.OnClosed(e);
    }
}
