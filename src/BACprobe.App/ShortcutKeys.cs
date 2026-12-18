using System.Windows.Input;
using System.Windows.Markup;
using BACprobe.Core.Shortcuts;

namespace BACprobe.App;

/// <summary>The Core shortcut table (<see cref="ShortcutTable"/>) in WPF terms: key gestures, and matching a key press.</summary>
internal static class ShortcutKeys
{
    public static Key ToKey(ShortcutKey key) => key switch
    {
        ShortcutKey.F1 => Key.F1,
        ShortcutKey.F2 => Key.F2,
        ShortcutKey.F5 => Key.F5,
        ShortcutKey.F6 => Key.F6,
        ShortcutKey.D1 => Key.D1,
        ShortcutKey.D2 => Key.D2,
        ShortcutKey.D3 => Key.D3,
        ShortcutKey.A => Key.A,
        ShortcutKey.C => Key.C,
        ShortcutKey.D => Key.D,
        ShortcutKey.E => Key.E,
        ShortcutKey.F => Key.F,
        ShortcutKey.K => Key.K,
        ShortcutKey.L => Key.L,
        ShortcutKey.O => Key.O,
        ShortcutKey.R => Key.R,
        ShortcutKey.S => Key.S,
        ShortcutKey.W => Key.W,
        ShortcutKey.Enter => Key.Enter,
        ShortcutKey.Escape => Key.Escape,
        ShortcutKey.V => Key.V,
        ShortcutKey.X => Key.X,
        ShortcutKey.Y => Key.Y,
        ShortcutKey.Z => Key.Z,
        ShortcutKey.Back => Key.Back,
        ShortcutKey.Delete => Key.Delete,
        ShortcutKey.Home => Key.Home,
        ShortcutKey.End => Key.End,
        ShortcutKey.Left => Key.Left,
        ShortcutKey.Right => Key.Right,
        ShortcutKey.Up => Key.Up,
        ShortcutKey.Down => Key.Down,
        ShortcutKey.Space => Key.Space,
        ShortcutKey.Tab => Key.Tab,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "No WPF key for this shortcut key."),
    };

    public static ModifierKeys ToModifiers(ShortcutModifiers m) =>
        (m.HasFlag(ShortcutModifiers.Ctrl) ? ModifierKeys.Control : ModifierKeys.None)
        | (m.HasFlag(ShortcutModifiers.Shift) ? ModifierKeys.Shift : ModifierKeys.None)
        | (m.HasFlag(ShortcutModifiers.Alt) ? ModifierKeys.Alt : ModifierKeys.None);

    /// <summary>The gesture for a table entry, with the table's own display text ("Ctrl+1", not "Ctrl+D1").</summary>
    public static KeyGesture Gesture(Shortcut s) => new(ToKey(s.Keys.Key), ToModifiers(s.Keys.Modifiers), s.Keys.Text);

    /// <summary>Whether a key press is this action's keys, with exactly its modifiers.</summary>
    public static bool Matches(KeyEventArgs e, ShortcutAction action)
    {
        var keys = ShortcutTable.For(action).Keys;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        return key == ToKey(keys.Key) && Keyboard.Modifiers == ToModifiers(keys.Modifiers);
    }
}

/// <summary>Bound text with an action's keys on the end ("Watch list (3)... (Ctrl+Shift+D)"): a Binding's StringFormat does nothing on a Button's object Content.</summary>
internal sealed class WithKeysConverter(ShortcutAction action) : System.Windows.Data.IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        ShortcutTable.WithKeys(value as string ?? "", action);

    public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>A menu item's gesture text from the shortcut table: <c>InputGestureText="{app:Gesture OpenJob}"</c>.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class GestureExtension(ShortcutAction action) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => ShortcutTable.KeysFor(action);
}

/// <summary>
/// A tooltip with its shortcut on the end, from the shortcut table:
/// <c>ToolTip="{app:Tip Scan, Text='Find the BACnet devices on this network.'}"</c> shows "Find the BACnet devices on this network (F5)."
/// </summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TipExtension(ShortcutAction action) : MarkupExtension
{
    public string Text { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) => ShortcutTable.WithKeys(Text, action);
}
