using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace BACprobe.App;

/// <summary>
/// Lays its children out left to right on one line, like a toolbar, and makes room when the line is too short
/// (a 1366×768 laptop at 125% scaling is only about 1093 DIPs wide):
/// first the child marked <c>Shrink</c> gives up width down to its MinWidth, then children with a <c>HidePriority</c>
/// above 0 are hidden, highest first, and the child marked <c>IsMoreButton</c> (a "More" drop-down offering the same commands)
/// appears. If even that is too wide (the window at its minimum width with a long job name), children marked <c>ShrinkLast</c>
/// give up width down to their MinWidth. Hidden children keep their size for measuring and are only set to Hidden, so the result
/// never feeds back into itself.
/// </summary>
public sealed class OverflowPanel : Panel
{
    public static readonly DependencyProperty HidePriorityProperty = DependencyProperty.RegisterAttached(
        "HidePriority", typeof(int), typeof(OverflowPanel), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsParentMeasure));
    public static int GetHidePriority(UIElement e) => (int)e.GetValue(HidePriorityProperty);
    public static void SetHidePriority(UIElement e, int value) => e.SetValue(HidePriorityProperty, value);

    public static readonly DependencyProperty ShrinkProperty = DependencyProperty.RegisterAttached(
        "Shrink", typeof(bool), typeof(OverflowPanel), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));
    public static bool GetShrink(UIElement e) => (bool)e.GetValue(ShrinkProperty);
    public static void SetShrink(UIElement e, bool value) => e.SetValue(ShrinkProperty, value);

    public static readonly DependencyProperty ShrinkLastProperty = DependencyProperty.RegisterAttached(
        "ShrinkLast", typeof(bool), typeof(OverflowPanel), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));
    public static bool GetShrinkLast(UIElement e) => (bool)e.GetValue(ShrinkLastProperty);
    public static void SetShrinkLast(UIElement e, bool value) => e.SetValue(ShrinkLastProperty, value);

    public static readonly DependencyProperty IsMoreButtonProperty = DependencyProperty.RegisterAttached(
        "IsMoreButton", typeof(bool), typeof(OverflowPanel), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));
    public static bool GetIsMoreButton(UIElement e) => (bool)e.GetValue(IsMoreButtonProperty);
    public static void SetIsMoreButton(UIElement e, bool value) => e.SetValue(IsMoreButtonProperty, value);

    private double[] _widths = [];
    private bool[] _shown = [];

    protected override Size MeasureOverride(Size availableSize)
    {
        var n = InternalChildren.Count;
        _widths = new double[n];
        _shown = new bool[n];
        double used = 0, height = 0, moreWidth = 0;
        for (var i = 0; i < n; i++)
        {
            var c = InternalChildren[i];
            c.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            _widths[i] = c.DesiredSize.Width;
            height = Math.Max(height, c.DesiredSize.Height);
            if (GetIsMoreButton(c)) moreWidth += _widths[i];
            else if (c.Visibility != Visibility.Collapsed)
            {
                _shown[i] = true;
                used += _widths[i];
            }
        }

        var room = availableSize.Width;
        var natural = (double[])_widths.Clone();
        if (used > room)
        {
            // 1. The stretchy child (the adapter box) gives up width, down to its MinWidth.
            used = ShrinkMarked(GetShrink, used, room, availableSize.Height);
        }
        if (used > room)
        {
            // 2. Hide the least needed children, highest HidePriority first, and show the More drop-down instead.
            used += moreWidth;
            var order = Enumerable.Range(0, n).Where(i => _shown[i] && GetHidePriority(InternalChildren[i]) > 0)
                                  .OrderByDescending(i => GetHidePriority(InternalChildren[i])).ThenByDescending(i => i);
            foreach (var i in order)
            {
                if (used <= room) break;
                _shown[i] = false;
                used -= _widths[i];
            }
            for (var i = 0; i < n; i++) if (GetIsMoreButton(InternalChildren[i])) _shown[i] = true;

            // 3. Hiding a whole button can free more than was missing: give that back to the stretchy child, up to its natural width.
            for (var i = 0; i < n && used < room; i++)
            {
                if (!_shown[i] || !GetShrink(InternalChildren[i]) || _widths[i] >= natural[i]) continue;
                var give = Math.Min(natural[i] - _widths[i], room - used);
                _widths[i] += give;
                used += give;
                InternalChildren[i].Measure(new Size(_widths[i], availableSize.Height));
            }

            // 4. Last resort: what is left gives up width too (the pre-flight label ends in an ellipsis).
            if (used > room) used = ShrinkMarked(GetShrinkLast, used, room, availableSize.Height);
        }
        return new Size(double.IsInfinity(room) ? used : Math.Min(used, room), height);
    }

    /// <summary>Takes width from the shown children the test picks, each down to its MinWidth, until the line fits; returns the new total.</summary>
    private double ShrinkMarked(Func<UIElement, bool> marked, double used, double room, double height)
    {
        for (var i = 0; i < InternalChildren.Count && used > room; i++)
        {
            if (InternalChildren[i] is not FrameworkElement f || !marked(f) || !_shown[i]) continue;
            var floor = f.MinWidth + f.Margin.Left + f.Margin.Right;
            var take = Math.Min(Math.Max(0, _widths[i] - floor), used - room);
            _widths[i] -= take;
            used -= take;
            f.Measure(new Size(_widths[i], height));
        }
        return used;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var c = InternalChildren[i];
            if (i >= _shown.Length) break;
            if (c.Visibility == Visibility.Collapsed) continue;
            if (!_shown[i])
            {
                // Hidden keeps its measured size, so hiding never changes the next measure; nothing is drawn, clicked or tabbed to.
                c.Visibility = Visibility.Hidden;
                // The More button going away (the window grew) must not leave its drop-down floating with nothing under it.
                if (GetIsMoreButton(c)) foreach (var p in LogicalTreeHelper.GetChildren(c).OfType<Popup>()) p.IsOpen = false;
                c.Arrange(new Rect(x, 0, 0, finalSize.Height));
                continue;
            }
            if (c.Visibility == Visibility.Hidden) c.Visibility = Visibility.Visible;
            c.Arrange(new Rect(x, 0, _widths[i], finalSize.Height));
            x += _widths[i];
        }
        return finalSize;
    }
}

/// <summary>
/// For an entry in the More drop-down, bound to the Visibility of its toolbar twin: shown only while the OverflowPanel has
/// hidden that twin, so the drop-down lists just the commands that did not fit.
/// </summary>
public sealed class OverflowedToVisibilityConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is Visibility.Hidden ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}
