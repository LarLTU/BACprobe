namespace BACprobe.Core.ToolWindows;

/// <summary>
/// The tool windows open now, each under the key it answers to: the part of "single-instance windows" that needs no WPF. The app adds
/// a window when it opens one, forgets it when it closes (its Closed event), asks <see cref="Find"/> before building a new one, and
/// takes the connection-bound ones out when the connection is replaced. Not thread-safe: the app uses it on the UI thread only.
/// Every open window is kept until it closes, even one whose key a newer window took over (<see cref="Add"/>), so a reset still
/// closes it.
/// </summary>
public sealed class ToolWindowRegistry<T> where T : class
{
    // Every open window with its key, oldest first. When two share a key the newest answers to it.
    private readonly List<(ToolWindowKey Key, T Window)> _open = [];

    /// <summary>Open windows tracked (including any whose key a newer window took over).</summary>
    public int Count => _open.Count;

    /// <summary>The window a press for this key brings forward, or null when there is none (never opened, closed, or taken on a reset).</summary>
    public T? Find(ToolWindowKey key)
    {
        for (var i = _open.Count - 1; i >= 0; i--)
            if (_open[i].Key == key) return _open[i].Window;
        return null;
    }

    /// <summary>The key a window is tracked under, or null when it is not (or no longer) tracked.</summary>
    public ToolWindowKey? KeyOf(T window)
    {
        var i = IndexOf(window);
        return i < 0 ? null : _open[i].Key;
    }

    /// <summary>
    /// Track a window under a key, or move a tracked one to a new key (a device check retyped to another device). A window already
    /// under that key stops answering to it but stays tracked until it closes (the caller closes a chart it replaces).
    /// </summary>
    public void Add(ToolWindowKey key, T window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var i = IndexOf(window);
        if (i >= 0) _open.RemoveAt(i);
        _open.Add((key, window));
    }

    /// <summary>A window closed: forget it. False when it was not tracked (already taken on a reset, or closed twice).</summary>
    public bool Forget(T window)
    {
        var i = IndexOf(window);
        if (i < 0) return false;
        _open.RemoveAt(i);
        return true;
    }

    /// <summary>
    /// The connection is being replaced: forget every connection-bound window at once and return them for the caller to close. Forgotten
    /// first, so a press right after the reset opens a window on the new connection even if a closing one is still on screen.
    /// </summary>
    public IReadOnlyList<T> TakeConnectionBound()
    {
        var bound = _open.Where(e => e.Key.UsesConnection).Select(e => e.Window).ToList();
        _open.RemoveAll(e => e.Key.UsesConnection);
        return bound;
    }

    private int IndexOf(T window) => _open.FindIndex(e => ReferenceEquals(e.Window, window));
}
