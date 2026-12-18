using System.Runtime.CompilerServices;
using System.Windows;
using BACprobe.Core.ToolWindows;

namespace BACprobe.App;

/// <summary>
/// Single-instance tool windows: one Find, one Alarms, one live trend per point... (the rules are <see cref="ToolWindowRules"/>).
/// A press for a window that is open brings it forward (restored, activated, back on screen) instead of opening a second copy, so
/// a tech who presses Alarms twice gets the one list, not two sessions that disagree and double the traffic. The bookkeeping is
/// Core's <see cref="ToolWindowRegistry{T}"/>; this is the WPF part. UI thread only.
/// </summary>
internal static class ToolWindows
{
    private static readonly ToolWindowRegistry<Window> Open = new();

    // The state a window had before it was minimised, so bringing it back restores a maximised window as maximised.
    private static readonly ConditionalWeakTable<Window, StrongBox<WindowState>> LastShown = new();

    /// <summary>The window open under this key, if any.</summary>
    public static Window? Find(ToolWindowKey key) => Open.Find(key);

    /// <summary>The key a window is listed under (null when it is not, or no longer).</summary>
    public static ToolWindowKey? KeyOf(Window window) => Open.KeyOf(window);

    /// <summary>Bring the window open under this key forward. False when there is none, so the caller opens one.</summary>
    public static bool BringForward(ToolWindowKey key)
    {
        if (Open.Find(key) is not { } w) return false;
        Focus(w);
        (w as IReusedToolWindow)?.BroughtForward();
        return true;
    }

    /// <summary>
    /// Show a new window and list it under its key, forgotten again when it closes. A window already listed under the key is
    /// closed (a chart replaced by one for other points); callers that must not lose one ask <see cref="BringForward"/> first.
    /// </summary>
    public static void Show(ToolWindowKey key, Window window)
    {
        var replaced = Open.Find(key);
        Open.Add(key, window);
        window.Closed += (_, _) => Open.Forget(window);
        window.StateChanged += (_, _) =>
        {
            if (window.WindowState != WindowState.Minimized) LastShown.AddOrUpdate(window, new StrongBox<WindowState>(window.WindowState));
        };
        try { window.Show(); }
        catch
        {
            Open.Forget(window); // never shown, so no Closed event would forget it; the one it was to replace answers to the key again
            throw;
        }
        replaced?.Close();
    }

    /// <summary>
    /// An open window now stands for something else (a device check retyped to another device): a press for the new key brings it
    /// forward, and one for the old key opens a fresh window. Does nothing for a window that is not tracked (closed, or taken on a reset).
    /// </summary>
    public static void Rekey(Window window, ToolWindowKey key)
    {
        if (Open.KeyOf(window) is { } old && old != key) Open.Add(key, window);
    }

    /// <summary>
    /// The connection is being replaced: forget every window built on it at once (so the next press opens one on the new
    /// connection), then close them.
    /// </summary>
    public static void CloseConnectionBound()
    {
        foreach (var w in Open.TakeConnectionBound()) w.Close();
    }

    /// <summary>Restore (to its state before it was minimised), show, activate and pull back onto a screen.</summary>
    public static void Focus(Window w)
    {
        if (w.WindowState == WindowState.Minimized)
            w.WindowState = LastShown.TryGetValue(w, out var last) ? last.Value : WindowState.Normal;
        if (!w.IsVisible) w.Show();
        WindowFit.BringOnScreen(w);
        if (w.Activate()) return;
        // Windows refused to activate it (another program has the foreground, e.g. the press came from a menu that was still
        // closing): at least put it on top of the other windows, so it is not left hidden behind another tool window.
        w.Topmost = true;
        w.Topmost = false;
    }
}

/// <summary>A tool window that reacts when a press brings it forward instead of opening a new one (focus its search box, say what changed).</summary>
internal interface IReusedToolWindow
{
    void BroughtForward();
}
