using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using BACprobe.Core.Shortcuts;

namespace BACprobe.App;

/// <summary>What a tool window wants done when the tech presses Esc.</summary>
internal enum EscapeChoice
{
    /// <summary>Close, the same as the window's X button.</summary>
    Close,

    /// <summary>Stay open: something is running that closing would lose or break. The window says why in its own status.</summary>
    Ignore,
}

/// <summary>
/// A non-modal tool window (Find, Watch list, Compare, Alarms, trends, MS/TP...): Esc closes it, see <see cref="EscapeToClose"/>.
/// A window with work to lose overrides <see cref="OnEscape"/> to ask first (and close only if the tech agrees) or to ignore Esc.
/// </summary>
internal interface IToolWindow
{
    EscapeChoice OnEscape() => EscapeChoice.Close;
}

/// <summary>
/// Esc (and Ctrl+W in a tool window) for every window, in one place (registered once at startup); the keys come from <see cref="ShortcutTable"/>:
/// - an open drop-down or popup in the window takes Esc first and is closed (the window stays), so Esc in the main window's toolbar
///   drop-downs (Scan options, Job, the network check, More) closes just the drop-down; the main window itself never closes on Esc;
/// - in a tool window, a filter box with text is cleared first (from anywhere in the window; in the box itself the box does it), and
///   the window only closes on an Esc with every filter empty;
/// - a tool window (<see cref="IToolWindow"/>) closes, unless Esc is already in use: a control handled it (an open ComboBox, a DataGrid
///   cancelling an edit, a context menu), a modifier is held, the mouse is captured (a drag), or the window says no (<see cref="IToolWindow.OnEscape"/>).
/// While an IME is composing, Esc arrives as <see cref="Key.ImeProcessed"/> (the IME uses it to cancel the composition), so it never gets here as Escape.
/// Prompts are not tool windows: there Esc is the Cancel button (<see cref="PromptWindow"/>), never a confirm.
/// </summary>
internal static class EscapeToClose
{
    public static void Register() =>
        EventManager.RegisterClassHandler(typeof(Window), UIElement.KeyDownEvent, new KeyEventHandler(OnKeyDown));

    private static void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || sender is not Window window) return;
        if (ShortcutKeys.Matches(e, ShortcutAction.CloseToolWindow))
        {
            // Ctrl+W: the same close as Esc, minus the drop-down step (an open drop-down simply closes with its window).
            if (window is not IToolWindow closing || Mouse.Captured is not null || IsDropDownOpen(Keyboard.FocusedElement)) return;
            e.Handled = true;
            if (closing.OnEscape() == EscapeChoice.Close) window.Close();
            return;
        }
        if (!ShortcutKeys.Matches(e, ShortcutAction.CloseDropDownOrWindow)) return;

        if (OpenPopups(window) is { Count: > 0 } popups)
        {
            foreach (var p in popups) p.IsOpen = false;
            e.Handled = true;
            return;
        }
        if (window is not IToolWindow tool || Mouse.Captured is not null || IsDropDownOpen(Keyboard.FocusedElement)) return;

        e.Handled = true;
        if (FilterBox.ClearAnyIn(window)) return; // a filter with text is cleared first; the next Esc closes
        if (tool.OnEscape() == EscapeChoice.Close) window.Close();
    }

    /// <summary>
    /// Ask before closing on Esc, for a window that would lose work. The safe button ("keep") is focused and is the cancel button,
    /// so a second Esc or a stray Enter keeps the window open.
    /// </summary>
    public static EscapeChoice AskFirst(Window owner, string headline, string body, string closeLabel, string keepLabel) =>
        PromptWindow.Show(owner, new Core.Writing.PromptContent(owner.Title, headline, [], body),
            [new PromptButton(closeLabel), new PromptButton(keepLabel, IsCancel: true)], focusIndex: 1) == 0
            ? EscapeChoice.Close
            : EscapeChoice.Ignore;

    /// <summary>A ComboBox whose list is open has the focus (or an item of it): its own Esc closes the list. Belt and braces.</summary>
    private static bool IsDropDownOpen(IInputElement? focused)
    {
        for (var d = focused as DependencyObject; d is not null; d = Parent(d))
            if (d is ComboBox { IsDropDownOpen: true }) return true;
        return false;
    }

    private static DependencyObject? Parent(DependencyObject d) =>
        d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
            ? System.Windows.Media.VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d)
            : LogicalTreeHelper.GetParent(d);

    /// <summary>
    /// Popups of this window that are open, other than tooltips (a tooltip showing must not eat Esc). A popup is its own HWND, so it is
    /// found through the open presentation sources; its root's logical parent is the Popup element, which belongs to the window.
    /// </summary>
    private static List<Popup> OpenPopups(Window window)
    {
        var open = new List<Popup>();
        foreach (var source in PresentationSource.CurrentSources.OfType<HwndSource>())
        {
            if (source.RootVisual is not FrameworkElement root || root.Parent is not Popup { IsOpen: true } popup) continue;
            if (popup.Child is ToolTip || popup.Child is ContextMenu) continue; // a context menu closes itself on Esc
            if (popup.TemplatedParent is ComboBox) continue;                       // so does a ComboBox's list
            if (ReferenceEquals(Window.GetWindow(popup), window)) open.Add(popup);
        }
        return open;
    }
}
