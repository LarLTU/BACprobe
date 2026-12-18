using System.Globalization;
using System.Windows.Data;

namespace BACprobe.App;

/// <summary>
/// Height for a panel inside a ScrollViewer that should fill the visible area when there is room, yet never squeeze its
/// last row below a minimum: max(viewport height, heights of the fixed parts + minimum). Values: the ScrollViewer's
/// ViewportHeight, then the ActualHeight of each fixed part (the part above, a box that opens below the list...);
/// the parameter is the minimum for the rest (default 240).
/// Used by the point detail pane, so on a short screen the whole pane scrolls instead of cutting off the properties.
/// </summary>
public sealed class FillHeightConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        var viewport = values.Length > 0 && values[0] is double v && !double.IsNaN(v) ? v : 0;
        var above = values.Skip(1).Sum(x => x is double a && !double.IsNaN(a) ? a : 0);
        var min = parameter is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var m) ? m : 240;
        return Math.Max(viewport, above + min);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
