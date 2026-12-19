using System.IO.BACnet;
using BACprobe.Core.Discovery;

namespace BACprobe.Core.ToolWindows;

/// <summary>The tool windows the main window opens (each press of a tool button, menu item or shortcut asks for one).</summary>
public enum ToolKind
{
    Find,
    Alarms,
    Watch,
    Compare,
    BbmdCheck,
    /// <summary>The one MS/TP window: listen, and from there join or leave.</summary>
    Mstp,
    Shortcuts,
    Lessons,
    Trend,
    LiveTrend,
    DeviceCheck,
    Chart,
}

/// <summary>How many of a kind may be open at once; a press for one that is open brings that one forward instead.</summary>
public enum ToolScope
{
    /// <summary>One for the whole app (Find, Alarms, Watch list...).</summary>
    OnePerApp,

    /// <summary>One per point: device (number AND address) plus object (View trend, Trend live).</summary>
    OnePerPoint,

    /// <summary>One per device, number AND address (Check device; one more for "no device picked").</summary>
    OnePerDevice,

    /// <summary>One per window or list that opened it (a chart from the watch list, a chart from the point list).</summary>
    OnePerOpener,
}

/// <summary>Which scope each kind has, and which kinds are built on the connection (closed and forgotten when it is replaced).</summary>
public static class ToolWindowRules
{
    public static ToolScope ScopeOf(ToolKind kind) => kind switch
    {
        ToolKind.Trend or ToolKind.LiveTrend => ToolScope.OnePerPoint,
        ToolKind.DeviceCheck => ToolScope.OnePerDevice,
        ToolKind.Chart => ToolScope.OnePerOpener,
        _ => ToolScope.OnePerApp,
    };

    /// <summary>
    /// Built on the current connection and its device list: a scan, Open job or an MS/TP join/leave closes these. The BBMD check
    /// (its own socket on the adapter), the MS/TP window (its own COM port while listening; it follows the join instead of closing), Lessons and Keyboard shortcuts do not use it.
    /// </summary>
    public static bool UsesConnection(ToolKind kind) => kind switch
    {
        ToolKind.Find or ToolKind.Alarms or ToolKind.Watch or ToolKind.Compare or ToolKind.Trend or ToolKind.LiveTrend
            or ToolKind.DeviceCheck or ToolKind.Chart => true,
        _ => false,
    };
}

/// <summary>
/// Names one tool window: its kind plus whatever its scope keys on. Two requests with equal keys mean "the same window": the
/// second brings the first forward. Build keys with the factory for the kind's scope, never by hand.
/// </summary>
public readonly record struct ToolWindowKey
{
    public ToolKind Kind { get; }
    public DeviceKey? Device { get; }
    public BacnetObjectId? Point { get; }
    public string? Opener { get; }

    private ToolWindowKey(ToolKind kind, DeviceKey? device, BacnetObjectId? point, string? opener)
    {
        Kind = kind;
        Device = device;
        Point = point;
        Opener = opener;
    }

    /// <summary>Openers of a chart: the watch list and the main window's point list.</summary>
    public const string WatchListOpener = "watch-list";
    public const string PointListOpener = "point-list";

    public static ToolWindowKey ForApp(ToolKind kind) =>
        Expect(kind, ToolScope.OnePerApp, new ToolWindowKey(kind, null, null, null));

    public static ToolWindowKey ForPoint(ToolKind kind, DeviceKey device, BacnetObjectId point) =>
        Expect(kind, ToolScope.OnePerPoint, new ToolWindowKey(kind, device, point, null));

    /// <param name="device">The device picked, or null for the one window opened with no device picked.</param>
    public static ToolWindowKey ForDevice(ToolKind kind, DeviceKey? device) =>
        Expect(kind, ToolScope.OnePerDevice, new ToolWindowKey(kind, device, null, null));

    public static ToolWindowKey ForOpener(ToolKind kind, string opener) =>
        Expect(kind, ToolScope.OnePerOpener, new ToolWindowKey(kind, null, null, opener));

    public bool UsesConnection => ToolWindowRules.UsesConnection(Kind);

    private static ToolWindowKey Expect(ToolKind kind, ToolScope scope, ToolWindowKey key) =>
        ToolWindowRules.ScopeOf(kind) == scope
            ? key
            : throw new ArgumentException($"{kind} is {ToolWindowRules.ScopeOf(kind)}, not {scope}.", nameof(kind));

    public override string ToString() =>
        Kind + (Device is { } d ? $" {d}" : "") + (Point is { } p ? $" {p}" : "") + (Opener is { } o ? $" from {o}" : "");
}
