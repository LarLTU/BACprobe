namespace BACprobe.Core.Shortcuts;

/// <summary>
/// What a keyboard shortcut does. Deliberately has no member that writes to a device on its own: the most a shortcut may do is
/// open a confirmation (<see cref="OpenWriteConfirmation"/>), which names the priority and starts with Cancel focused. Restart,
/// mute, out of service, releasing someone else's priority, acknowledging alarms, turning Read-only OFF and joining an MS/TP
/// trunk have no shortcut at all.
/// </summary>
public enum ShortcutAction
{
    Scan,
    OpenJob,
    SaveJob,
    ExportDevice,
    Find,
    Alarms,
    WatchList,
    WatchPoint,
    LiveValues,
    CheckDevice,
    FilterList,
    DevicesPane,
    PointsPane,
    DetailPane,
    NextPane,
    PreviousPane,
    OverrideValueBox,
    OpenWriteConfirmation,
    CopyDeviceAddress,
    CopyPointName,
    CopyPointValue,
    SelectAllPoints,
    ReadOnlyOn,
    Lessons,
    CloseDropDownOrWindow,
    CloseToolWindow,
}

/// <summary>Where a shortcut works. A gesture is used once per scope, and a main-window gesture is never reused in a scope inside it.</summary>
public enum ShortcutScope
{
    /// <summary>Anywhere in the main window, including from inside a list or a text box.</summary>
    MainWindow,

    /// <summary>The device list (left pane) has the focus.</summary>
    DeviceList,

    /// <summary>The point list (middle pane) has the focus.</summary>
    PointList,

    /// <summary>The override form's value and priority boxes, or the property Change box.</summary>
    ValueBox,

    /// <summary>A tool window (Find, Watch list, Alarms, trends, Compare, MS/TP, Lessons, this list...).</summary>
    ToolWindow,

    /// <summary>Every window, handled by EscapeToClose (drop-downs first).</summary>
    AnyWindow,
}

/// <summary>Our own modifier flags (Core has no WPF): the same bits as WPF's ModifierKeys.</summary>
[Flags]
public enum ShortcutModifiers
{
    None = 0,
    Alt = 1,
    Ctrl = 2,
    Shift = 4,
}

/// <summary>The keys the table uses, named as WPF's Key enum names them (D1 is the 1 key above the letters).</summary>
public enum ShortcutKey
{
    F1, F2, F5, F6,
    D1, D2, D3,
    A, C, D, E, F, K, L, O, R, S, W,
    Enter, Escape,
    // Not used by any shortcut: listed so the text-box keys below can be written down and tested against.
    V, X, Y, Z, Back, Delete, Home, End, Left, Right, Up, Down, Space, Tab,
}

/// <summary>A key plus modifiers.</summary>
public readonly record struct KeyChord(ShortcutKey Key, ShortcutModifiers Modifiers = ShortcutModifiers.None)
{
    /// <summary>As Windows menus write it: "Ctrl+Shift+F", "F5", "Ctrl+1", "Esc".</summary>
    public string Text
    {
        get
        {
            var parts = new List<string>(4);
            if (Modifiers.HasFlag(ShortcutModifiers.Ctrl)) parts.Add("Ctrl");
            if (Modifiers.HasFlag(ShortcutModifiers.Alt)) parts.Add("Alt");
            if (Modifiers.HasFlag(ShortcutModifiers.Shift)) parts.Add("Shift");
            parts.Add(Key switch
            {
                ShortcutKey.D1 => "1",
                ShortcutKey.D2 => "2",
                ShortcutKey.D3 => "3",
                ShortcutKey.Escape => "Esc",
                _ => Key.ToString(),
            });
            return string.Join("+", parts);
        }
    }

    public override string ToString() => Text;

    public static KeyChord Ctrl(ShortcutKey key) => new(key, ShortcutModifiers.Ctrl);
    public static KeyChord CtrlShift(ShortcutKey key) => new(key, ShortcutModifiers.Ctrl | ShortcutModifiers.Shift);
    public static KeyChord Shift(ShortcutKey key) => new(key, ShortcutModifiers.Shift);
}

/// <param name="Name">What it does, short, as the shortcuts list shows it.</param>
/// <param name="Detail">One plain sentence more: when it works, or what it does not do.</param>
/// <param name="Group">The heading it is listed under.</param>
public sealed record Shortcut(ShortcutAction Action, KeyChord Keys, ShortcutScope Scope, string Group, string Name, string Detail)
{
    /// <summary>Where it works, in words, for the shortcuts list.</summary>
    public string Where => ShortcutTable.WhereText(Scope);
}

/// <summary>
/// The app's keyboard shortcuts, in one place: the app builds its key bindings, the menu's gesture text, the "(F5)" in tooltips
/// and the Help > Keyboard shortcuts list from this table, so they cannot drift apart. Pure, so it is tested.
/// </summary>
public static class ShortcutTable
{
    public const string FilesGroup = "Site and files";
    public const string ToolsGroup = "Find, alarms and watch";
    public const string MoveGroup = "Moving around";
    public const string PointGroup = "The selected point or device";
    public const string WindowsGroup = "Windows and help";

    public static IReadOnlyList<Shortcut> All { get; } =
    [
        new(ShortcutAction.Scan, new(ShortcutKey.F5), ShortcutScope.MainWindow, FilesGroup,
            "Scan", "Find the devices again, on this network or on the MS/TP trunk you joined."),
        new(ShortcutAction.OpenJob, KeyChord.Ctrl(ShortcutKey.O), ShortcutScope.MainWindow, FilesGroup,
            "Open job...", "Open a saved .bacprobe file and browse it offline."),
        new(ShortcutAction.SaveJob, KeyChord.Ctrl(ShortcutKey.S), ShortcutScope.MainWindow, FilesGroup,
            "Save job...", "Save the devices, points, notes, watch list and write history to a job file."),
        new(ShortcutAction.ExportDevice, KeyChord.Ctrl(ShortcutKey.E), ShortcutScope.MainWindow, FilesGroup,
            "Export this device...", "Save the selected device's point list as Excel, CSV or EDE."),

        new(ShortcutAction.Find, KeyChord.Ctrl(ShortcutKey.F), ShortcutScope.MainWindow, ToolsGroup,
            "Find a point...", "Search every point on every device by name, description, type or value."),
        new(ShortcutAction.Alarms, KeyChord.CtrlShift(ShortcutKey.A), ShortcutScope.MainWindow, ToolsGroup,
            "Alarms...", "Open the alarm list. Acknowledging stays a button: no shortcut acknowledges."),
        new(ShortcutAction.WatchList, KeyChord.CtrlShift(ShortcutKey.D), ShortcutScope.MainWindow, ToolsGroup,
            "Watch list...", "Open the points you are keeping an eye on."),
        new(ShortcutAction.WatchPoint, KeyChord.Ctrl(ShortcutKey.D), ShortcutScope.MainWindow, ToolsGroup,
            "Watch or unwatch this point", "Put the selected point on the watch list, or take it off, like a bookmark. With several points selected: adds the ones not on it yet, or takes them all off."),
        new(ShortcutAction.LiveValues, KeyChord.Ctrl(ShortcutKey.L), ShortcutScope.MainWindow, ToolsGroup,
            "Live values on or off", "Keep the point list up to date by itself. Needs a live connection."),
        new(ShortcutAction.CheckDevice, KeyChord.Ctrl(ShortcutKey.K), ShortcutScope.MainWindow, ToolsGroup,
            "Check device...", "Is the selected device reachable, and how fast does it answer: ping, Who-Is and a few timed reads. Reads only."),

        new(ShortcutAction.DevicesPane, KeyChord.Ctrl(ShortcutKey.D1), ShortcutScope.MainWindow, MoveGroup,
            "Go to the devices", "Put the cursor in the device list, on the selected device."),
        new(ShortcutAction.PointsPane, KeyChord.Ctrl(ShortcutKey.D2), ShortcutScope.MainWindow, MoveGroup,
            "Go to the points", "Put the cursor in the point list, on the selected point."),
        new(ShortcutAction.DetailPane, KeyChord.Ctrl(ShortcutKey.D3), ShortcutScope.MainWindow, MoveGroup,
            "Go to the selected point", "Put the cursor in the right-hand pane (the point, or the device when no point is picked)."),
        new(ShortcutAction.NextPane, new(ShortcutKey.F6), ShortcutScope.MainWindow, MoveGroup,
            "Next pane", "Devices, then points, then the selected point, then back to the devices."),
        new(ShortcutAction.PreviousPane, KeyChord.Shift(ShortcutKey.F6), ShortcutScope.MainWindow, MoveGroup,
            "Previous pane", "The same, the other way round."),
        new(ShortcutAction.FilterList, KeyChord.CtrlShift(ShortcutKey.F), ShortcutScope.AnyWindow, MoveGroup,
            "Filter this list", "Put the cursor in the filter box of the list you are in (devices, points, properties, write log), or a tool window's filter."),

        new(ShortcutAction.OverrideValueBox, new(ShortcutKey.F2), ShortcutScope.MainWindow, PointGroup,
            "Go to the override value", "Put the cursor in the override form's value box. Not while Read-only is on."),
        new(ShortcutAction.OpenWriteConfirmation, KeyChord.Ctrl(ShortcutKey.Enter), ShortcutScope.ValueBox, PointGroup,
            "Write... or Change... (asks first)", "Open the confirmation for the value you typed. Nothing is sent until you confirm, and Cancel has the focus."),
        new(ShortcutAction.CopyPointName, KeyChord.Ctrl(ShortcutKey.C), ShortcutScope.PointList, PointGroup,
            "Copy the point name", "With several points selected, every name, one per line. In a text box, Ctrl+C copies the text as usual."),
        new(ShortcutAction.CopyPointValue, KeyChord.CtrlShift(ShortcutKey.C), ShortcutScope.PointList, PointGroup,
            "Copy the point value", "The value as the list shows it, with its units or state name; one per line for several points."),
        new(ShortcutAction.SelectAllPoints, KeyChord.Ctrl(ShortcutKey.A), ShortcutScope.PointList, PointGroup,
            "Select every point", "Every point the list shows, to watch, chart, copy or export together (Ctrl+click and Shift+click pick some). " +
            "Overrides and settings are still changed one point at a time."),
        new(ShortcutAction.CopyDeviceAddress, KeyChord.Ctrl(ShortcutKey.C), ShortcutScope.DeviceList, PointGroup,
            "Copy the device address", "The selected device's address, for a ticket or Wireshark."),

        new(ShortcutAction.ReadOnlyOn, KeyChord.CtrlShift(ShortcutKey.R), ShortcutScope.MainWindow, WindowsGroup,
            "Read-only on", "Lock out writes at once. No shortcut turns it off: that is a click on the toolbar."),
        new(ShortcutAction.Lessons, new(ShortcutKey.F1), ShortcutScope.MainWindow, WindowsGroup,
            "Lessons", "Short explanations of what BACprobe finds, and what to do about it."),
        new(ShortcutAction.CloseDropDownOrWindow, new(ShortcutKey.Escape), ShortcutScope.AnyWindow, WindowsGroup,
            "Close", "Closes an open drop-down first, otherwise the tool window. The main window never closes on Esc."),
        new(ShortcutAction.CloseToolWindow, KeyChord.Ctrl(ShortcutKey.W), ShortcutScope.ToolWindow, WindowsGroup,
            "Close this window", "The same as Esc in a tool window: one that would lose work asks first."),
    ];

    /// <summary>The headings, in the order the list shows them.</summary>
    public static IReadOnlyList<string> Groups { get; } = [FilesGroup, ToolsGroup, MoveGroup, PointGroup, WindowsGroup];

    /// <summary>The entry for an action. Every action has exactly one (tested).</summary>
    public static Shortcut For(ShortcutAction action) => All.First(s => s.Action == action);

    /// <summary>The keys for an action, as menus write them ("Ctrl+O").</summary>
    public static string KeysFor(ShortcutAction action) => For(action).Keys.Text;

    /// <summary>A tooltip with its shortcut on the end: "Find the BACnet devices... (F5)".</summary>
    public static string WithKeys(string tooltip, ShortcutAction action)
    {
        var text = tooltip.TrimEnd();
        var keys = $"({KeysFor(action)})";
        if (text.EndsWith(keys, StringComparison.Ordinal) || text.EndsWith($"{keys}.", StringComparison.Ordinal)) return text;
        if (text.EndsWith("...", StringComparison.Ordinal)) return $"{text} {keys}"; // a button label: "Find... (Ctrl+F)"
        var end = text.EndsWith('.') ? text[..^1] : text;
        return $"{end} {keys}{(text.EndsWith('.') ? "." : "")}";
    }

    /// <summary>The shortcuts under each heading, for the shortcuts list.</summary>
    public static IReadOnlyList<(string Group, IReadOnlyList<Shortcut> Entries)> Grouped() =>
        Groups.Select(g => (g, (IReadOnlyList<Shortcut>)All.Where(s => s.Group == g).ToList())).ToList();

    public static string WhereText(ShortcutScope scope) => scope switch
    {
        ShortcutScope.MainWindow => "Main window",
        ShortcutScope.DeviceList => "Device list",
        ShortcutScope.PointList => "Point list",
        ShortcutScope.ValueBox => "Override value or property Change box",
        ShortcutScope.ToolWindow => "Tool windows",
        ShortcutScope.AnyWindow => "Any window",
        _ => scope.ToString(),
    };

    /// <summary>
    /// Keys a text box (or a list) needs for itself: a main-window shortcut on one of these would take it away from the box the
    /// cursor is in. Scoped shortcuts on a list may reuse Ctrl+C there (no text to copy in a list).
    /// </summary>
    public static IReadOnlySet<KeyChord> TextEditingKeys { get; } = BuildTextEditingKeys();

    private static HashSet<KeyChord> BuildTextEditingKeys()
    {
        var keys = new HashSet<KeyChord>
        {
            new(ShortcutKey.Enter), KeyChord.Shift(ShortcutKey.Enter), KeyChord.Ctrl(ShortcutKey.Enter), new(ShortcutKey.Escape),
            new(ShortcutKey.Tab), KeyChord.Shift(ShortcutKey.Tab), KeyChord.Ctrl(ShortcutKey.Tab), new(ShortcutKey.Space),
        };
        // Select all, copy, cut, paste, undo, redo (Ctrl+Shift+Z too, as some programs have it).
        foreach (var k in new[] { ShortcutKey.A, ShortcutKey.C, ShortcutKey.X, ShortcutKey.V, ShortcutKey.Z, ShortcutKey.Y })
            keys.Add(KeyChord.Ctrl(k));
        keys.Add(KeyChord.CtrlShift(ShortcutKey.Z));
        // Editing and moving by character or word, with and without Shift to select.
        foreach (var k in new[] { ShortcutKey.Back, ShortcutKey.Delete, ShortcutKey.Home, ShortcutKey.End, ShortcutKey.Left, ShortcutKey.Right,
                     ShortcutKey.Up, ShortcutKey.Down })
        {
            keys.Add(new KeyChord(k));
            keys.Add(KeyChord.Shift(k));
            keys.Add(KeyChord.Ctrl(k));
            keys.Add(KeyChord.CtrlShift(k));
        }
        return keys;
    }

    /// <summary>The scopes that sit inside the main window, where a main-window gesture already applies.</summary>
    public static bool IsInsideMainWindow(ShortcutScope scope) =>
        scope is ShortcutScope.DeviceList or ShortcutScope.PointList or ShortcutScope.ValueBox;
}
