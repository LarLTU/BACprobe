using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace BACprobe.App;

/// <summary>
/// The filter box every long list uses (devices, points, properties, watch list, alarms, compare, write log, network findings):
/// a placeholder ("Filter devices"), a clear (×) button, the "n of m" count, and "No matches. Clear the filter" when the text hides
/// every row. Esc in the box clears it; Esc in an empty box goes on to the window (a tool window then closes, see
/// <see cref="EscapeToClose"/>, which also clears a tool window's filter first when Esc is pressed elsewhere in it).
/// The matching and the count live in <see cref="ListFilter"/>; this is only the look.
/// </summary>
public partial class FilterBox : UserControl
{
    public static readonly DependencyProperty FilterProperty = DependencyProperty.Register(nameof(Filter), typeof(ListFilter), typeof(FilterBox),
        new PropertyMetadata(null, (d, e) => ((FilterBox)d).OnFilterChanged((ListFilter?)e.OldValue, (ListFilter?)e.NewValue)));

    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(nameof(Placeholder), typeof(string), typeof(FilterBox),
        new PropertyMetadata("Filter"));

    public static readonly DependencyProperty ToolTipTextProperty = DependencyProperty.Register(nameof(ToolTipText), typeof(string), typeof(FilterBox),
        new PropertyMetadata("Type a few letters to narrow the list. Every word must match. Esc clears."));

    /// <summary>The list this box filters: after the text changes, its selected row (if still shown) is scrolled back into view.</summary>
    public static readonly DependencyProperty TargetProperty = DependencyProperty.Register(nameof(Target), typeof(Selector), typeof(FilterBox));

    public ListFilter? Filter { get => (ListFilter?)GetValue(FilterProperty); set => SetValue(FilterProperty, value); }
    public string Placeholder { get => (string)GetValue(PlaceholderProperty); set => SetValue(PlaceholderProperty, value); }
    public string ToolTipText { get => (string)GetValue(ToolTipTextProperty); set => SetValue(ToolTipTextProperty, value); }
    public Selector? Target { get => (Selector?)GetValue(TargetProperty); set => SetValue(TargetProperty, value); }

    private Thickness _basePadding;
    private bool _paddingKnown;

    public FilterBox()
    {
        InitializeComponent();
        Box.TextChanged += (_, _) => UpdateParts();
        Loaded += (_, _) =>
        {
            if (!_paddingKnown)
            {
                _basePadding = Box.Padding; // the theme's own padding: the placeholder sits where typed text starts
                _paddingKnown = true;
                PlaceholderText.Margin = new Thickness(_basePadding.Left + Box.BorderThickness.Left, 0, RightSide.ActualWidth + 8, 0);
            }
            FitPadding();
            UpdateParts();
            Box.LayoutUpdated -= OnBoxLayoutUpdated; // Loaded can come twice without an Unloaded between
            Box.LayoutUpdated += OnBoxLayoutUpdated;
        };
        // LayoutUpdated fires on every layout pass anywhere in the app: listen only while the box is on screen.
        Unloaded += (_, _) => Box.LayoutUpdated -= OnBoxLayoutUpdated;
        UpdateParts();
    }

    private ControlTemplate? _templateSeen;

    private void OnBoxLayoutUpdated(object? sender, EventArgs e) => HideThemeClearButton();

    /// <summary>
    /// The Fluent theme's TextBox has its own delete button, shown only while the box has the focus, at the same spot as ours: two
    /// crosses on top of each other. Ours stays (it also shows when the box is not focused, next to the count), the theme's is hidden.
    /// Checked again whenever the template changes (a theme switch re-templates the box).
    /// </summary>
    private void HideThemeClearButton()
    {
        if (ReferenceEquals(Box.Template, _templateSeen) || VisualTreeHelper.GetChildrenCount(Box) == 0) return; // not built yet: next pass
        _templateSeen = Box.Template;
        var stack = new Stack<DependencyObject>();
        stack.Push(Box);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (d is ScrollViewer) continue; // the text host: its scroll bars are not the delete button
            if (d is ButtonBase b && !ReferenceEquals(d, Box)) { b.Visibility = Visibility.Collapsed; continue; }
            for (var i = VisualTreeHelper.GetChildrenCount(d) - 1; i >= 0; i--) stack.Push(VisualTreeHelper.GetChild(d, i));
        }
    }

    private void OnFilterChanged(ListFilter? old, ListFilter? now)
    {
        if (old is not null) old.PropertyChanged -= OnFilterPropertyChanged;
        if (now is not null) now.PropertyChanged += OnFilterPropertyChanged;
        Body.DataContext = now;
        UpdateParts();
    }

    private void OnFilterPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ListFilter.NoMatches)) UpdateParts();
        else if (e.PropertyName == nameof(ListFilter.Text)) KeepSelectionInView();
    }

    private void UpdateParts()
    {
        var typed = Box.Text.Length > 0;
        PlaceholderText.Visibility = typed ? Visibility.Collapsed : Visibility.Visible;
        ClearButton.Visibility = typed ? Visibility.Visible : Visibility.Collapsed;
        NoMatchLine.Visibility = Filter?.NoMatches == true ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The count and × sit inside the box: typed text stops before them.</summary>
    private void OnRightSizeChanged(object sender, SizeChangedEventArgs e) => FitPadding();

    private void FitPadding()
    {
        if (!_paddingKnown) return;
        Box.Padding = new Thickness(_basePadding.Left, _basePadding.Top, RightSide.ActualWidth + 6, _basePadding.Bottom);
        PlaceholderText.Margin = new Thickness(_basePadding.Left + Box.BorderThickness.Left, 0, RightSide.ActualWidth + 8, 0);
    }

    /// <summary>Esc in a box with text clears it, and goes no further (the window stays open). In an empty box Esc goes on as usual.</summary>
    private void OnBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None || Box.Text.Length == 0) return;
        Clear();
        e.Handled = true;
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        Clear();
        Box.Focus();
    }

    private void Clear()
    {
        if (Filter is { } f) f.Clear();
        else Box.Clear();
    }

    /// <summary>
    /// Filtering keeps the selected row selected while it still matches (the collection view keeps it), but a refilter can leave it
    /// scrolled out of sight: bring it back once the list has redrawn.
    /// </summary>
    private void KeepSelectionInView() => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
    {
        switch (Target)
        {
            case DataGrid { SelectedItem: { } item } grid: grid.ScrollIntoView(item); break;
            case ListBox { SelectedItem: { } item } list: list.ScrollIntoView(item); break;
        }
    });

    /// <summary>
    /// Esc in a tool window, away from its filter box: a filter with text is cleared first (true), and only an Esc with every box
    /// empty closes the window. Only boxes the tech can see count.
    /// </summary>
    public static bool ClearAnyIn(DependencyObject root)
    {
        var cleared = false;
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (d is FilterBox { IsVisible: true } box && box.Box.Text.Length > 0)
            {
                box.Clear();
                cleared = true;
                continue;
            }
            for (var i = VisualTreeHelper.GetChildrenCount(d) - 1; i >= 0; i--) stack.Push(VisualTreeHelper.GetChild(d, i));
        }
        return cleared;
    }

    /// <summary>The first filter box the tech can see under <paramref name="root"/>, in reading order; null when there is none.</summary>
    public static FilterBox? FirstVisibleIn(DependencyObject? root)
    {
        if (root is null) return null;
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (d is FilterBox { IsVisible: true } box) return box;
            for (var i = VisualTreeHelper.GetChildrenCount(d) - 1; i >= 0; i--) stack.Push(VisualTreeHelper.GetChild(d, i));
        }
        return null;
    }

    /// <summary>Put the cursor in the box with its text selected, so typing replaces the old filter.</summary>
    public void FocusText()
    {
        Box.Focus();
        Box.SelectAll();
    }

    /// <summary>
    /// The filter key (Ctrl+Shift+F, from <see cref="Core.Shortcuts.ShortcutTable"/>) in a tool window: its filter box (each has at most one).
    /// The main window picks the box of the pane being used itself (MainWindow.Shortcuts.cs), so it is skipped here.
    /// </summary>
    public static void RegisterShortcut() =>
        EventManager.RegisterClassHandler(typeof(Window), KeyDownEvent, new KeyEventHandler((sender, e) =>
        {
            if (e.Handled || sender is MainWindow || sender is not Window window
                || !ShortcutKeys.Matches(e, Core.Shortcuts.ShortcutAction.FilterList)) return;
            if (FirstVisibleIn(window) is not { } box) return;
            e.Handled = true;
            box.FocusText();
        }));
}
