namespace BACprobe.Core.Display;

/// <summary>A rectangle on the desktop, in the same units as the window's Left/Top/Width/Height.</summary>
public readonly record struct ScreenRect(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
}

/// <summary>
/// Keeping a window inside ONE monitor's work area: the monitor its owner is on, or wherever Windows put it. Not the primary
/// monitor's (<c>SystemParameters.WorkArea</c>): that pulled every dialog of a main window on a second screen across to the first.
/// Pure arithmetic; the app finds the monitor.
/// </summary>
public static class ScreenFit
{
    /// <summary>A window may take up to this share of the work area, so its edges stay visible.</summary>
    public const double Share = 0.95;

    /// <summary>The largest a window's width or height may be on a work area of this size.</summary>
    public static double MaxSize(double areaSize) => areaSize * Share;

    /// <summary>A size from XAML, made to fit (NaN, meaning "size to content", stays NaN).</summary>
    public static double Fit(double size, double areaSize) => double.IsNaN(size) ? size : Math.Min(size, MaxSize(areaSize));

    /// <summary>
    /// Where the window's top-left corner goes: unchanged when it is already inside the area, otherwise pulled back in. A window
    /// bigger than the area keeps its top-left (title bar and close button) on screen.
    /// </summary>
    public static (double Left, double Top) KeepInside(ScreenRect window, ScreenRect area) =>
        (Math.Max(area.Left, Math.Min(window.Left, area.Right - window.Width)),
         Math.Max(area.Top, Math.Min(window.Top, area.Bottom - window.Height)));
}
