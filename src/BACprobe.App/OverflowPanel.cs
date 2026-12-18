using System.Windows;
using System.Windows.Controls;

namespace BACprobe.App;

/// <summary>
/// Lays its children out left to right on one line, like a toolbar, and makes room when the line is too short
/// (a 1366×768 laptop at 125% scaling is only about 1093 DIPs wide):
/// first the child marked <c>Shrink</c> gives up width down to its MinWidth, then children with a <c>HidePriority</c>
/// above 0 are hidden, highest first, and the child marked <c>IsMoreButton</c> (a "More" drop-down offering the same commands)
/// appears. Hidden children keep their size for measuring and are only set to Hidden, so the result never feeds back into itself.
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

    public static readonly DependencyProperty IsMoreButtonProperty = DependencyProperty.RegisterAttached(
        "IsMoreButton", typeof(bool), typeof(OverflowPanel), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));
    public static bool GetIsMoreButton(UIElement e) => (bool)e.GetValue(IsMoreButtonProperty);
    public static void SetIsMoreButton(UIElement e, bool value) => e.SetValue(IsMoreButtonProperty, value);

    private double[] _widths = [];
    private bool[] _shown = [];

    protected override Size MeasureOverride(Size available)
    {
        var n = InternalChildren.Count;
        _widths = new double[n];
        _shown = new bool[n];
        double used = 0, height = 0, moreWidth = 0;
        for (var i = 0; i < n; i++)
        {
            var c = InternalChildren[i];
            c.Measure(new Size(double.PositiveInfinity, available.Height));
            _widths[i] = c.DesiredSize.Width;
            height = Math.Max(height, c.DesiredSize.Height);
            if (GetIsMoreButton(c)) moreWidth += _widths[i];
            else if (c.Visibility != Visibility.Collapsed)
            {
                _shown[i] = true;
                used += _widths[i];
            }
        }

        var room = available.Width;
        if (used > room)
        {
            // 1. The stretchy child (the adapter box) gives up width, down to its MinWidth.
            for (var i = 0; i < n && used > room; i++)
            {
                if (InternalChildren[i] is not FrameworkElement f || !GetShrink(f) || !_shown[i]) continue;
                var floor = f.MinWidth + f.Margin.Left + f.Margin.Right;
                var take = Math.Min(Math.Max(0, _widths[i] - floor), used - room);
                _widths[i] -= take;
                used -= take;
                f.Measure(new Size(_widths[i], available.Height));
            }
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
        }
        return new Size(double.IsInfinity(room) ? used : Math.Min(used, room), height);
    }

    protected override Size ArrangeOverride(Size final)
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
                c.Arrange(new Rect(x, 0, 0, final.Height));
                continue;
            }
            if (c.Visibility == Visibility.Hidden) c.Visibility = Visibility.Visible;
            c.Arrange(new Rect(x, 0, _widths[i], final.Height));
            x += _widths[i];
        }
        return final;
    }
}
