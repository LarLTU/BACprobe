using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using BACprobe.Core.Display;

namespace BACprobe.App;

/// <summary>
/// Keeps a window inside the work area of the monitor it belongs on. Window sizes in XAML are what looks right on a big screen; on
/// a 1366×768 laptop, or at 125% scaling, they would open taller than the screen with the title bar out of reach. Call after
/// InitializeComponent. The monitor is the owner's (in practice the window the tech clicked in), or wherever Windows put the
/// window: never simply the primary one, which pulled dialogs off a main window on a second screen.
/// </summary>
internal static class WindowFit
{
    public static void Apply(Window w)
    {
        // The owner is not set yet (object initialisers run after the constructor): size for the monitor of the window the tech
        // is working in. Loaded checks again against the monitor the window actually opened on.
        var near = Application.Current?.Windows.OfType<Window>().FirstOrDefault(x => x.IsActive) ?? Application.Current?.MainWindow;
        var area = (near is not null && !ReferenceEquals(near, w) ? WorkAreaOf(near) : null) ?? Primary();
        Clamp(w, area);
        w.Loaded += (_, _) => KeepOnScreen(w);
    }

    private static ScreenRect Primary()
    {
        var a = SystemParameters.WorkArea; // device-independent units, like Width/Height
        return new ScreenRect(a.Left, a.Top, a.Width, a.Height);
    }

    private static void Clamp(Window w, ScreenRect area)
    {
        w.MinWidth = Math.Min(w.MinWidth, ScreenFit.MaxSize(area.Width));
        w.MinHeight = Math.Min(w.MinHeight, ScreenFit.MaxSize(area.Height));
        w.Width = ScreenFit.Fit(w.Width, area.Width);
        w.Height = ScreenFit.Fit(w.Height, area.Height);
        w.MaxHeight = Math.Min(w.MaxHeight, area.Height); // a window that sizes to its content must still fit
    }

    /// <summary>
    /// A tool window brought forward again (<see cref="ToolWindows"/>): it may have been dragged past an edge, or left on a monitor
    /// that is no longer there. Pull it back inside the monitor it is on (or the nearest one), never over to the owner's: a tech who
    /// keeps the alarm list on a second screen keeps it there.
    /// </summary>
    public static void BringOnScreen(Window w)
    {
        if (w.WindowState != WindowState.Normal || WorkAreaOf(w) is not { } area) return;
        // Not Clamp: that caps at 95% and would shrink a window snapped to half the screen every time it is brought forward.
        var now = new ScreenRect(w.Left, w.Top, w.ActualWidth, w.ActualHeight);
        var fit = ScreenFit.BringInside(now, area);
        if (fit.Width != now.Width) w.Width = fit.Width;
        if (fit.Height != now.Height) w.Height = fit.Height;
        if (fit.Left != now.Left) w.Left = fit.Left;
        if (fit.Top != now.Top) w.Top = fit.Top;
    }

    /// <summary>Centring on the owner can still push a window past an edge: pull it back onto its own monitor so the title bar can be grabbed.</summary>
    private static void KeepOnScreen(Window w)
    {
        if (w.WindowState != WindowState.Normal) return;
        if (((w.Owner is { } owner ? WorkAreaOf(owner) : null) ?? WorkAreaOf(w)) is not { } area) return;
        Clamp(w, area); // the monitor it opened on may be smaller than the one Apply guessed
        w.UpdateLayout();
        var (left, top) = ScreenFit.KeepInside(new ScreenRect(w.Left, w.Top, w.ActualWidth, w.ActualHeight), area);
        if (left != w.Left) w.Left = left;
        if (top != w.Top) w.Top = top;
    }

    /// <summary>The work area of the monitor a window is on (most of it, or the nearest), in its device-independent units.</summary>
    private static ScreenRect? WorkAreaOf(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return null;
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return null;
        var toDip = PresentationSource.FromVisual(w)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var topLeft = toDip.Transform(new Point(info.Work.Left, info.Work.Top));
        var bottomRight = toDip.Transform(new Point(info.Work.Right, info.Work.Bottom));
        return new ScreenRect(topLeft.X, topLeft.Y, bottomRight.X - topLeft.X, bottomRight.Y - topLeft.Y);
    }

    private const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Win32Rect Monitor;
        public Win32Rect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
