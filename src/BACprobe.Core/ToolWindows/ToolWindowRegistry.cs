namespace BACprobe.Core.ToolWindows;

/// <summary>
/// The tool windows open now, by key: the part of "single-instance windows" that needs no WPF. The app adds a window when it opens
/// one, forgets it when it closes (its Closed event), asks <see cref="Find"/> before building a new one, and takes the
/// connection-bound ones out when the connection is replaced. Not thread-safe: the app uses it on the UI thread only.
/// </summary>
public sealed class ToolWindowRegistry<T> where T : class
{
    private readonly Dictionary<ToolWindowKey, T> _open = [];

    public int Count => _open.Count;

    /// <summary>The window open for this key, or null when there is none (never opened, closed, or forgotten on a reset).</summary>
    public T? Find(ToolWindowKey key) => _open.GetValueOrDefault(key);

    /// <summary>The key a window is open under, or null when it is not (or no longer) listed.</summary>
    public ToolWindowKey? KeyOf(T window)
    {
        foreach (var (k, w) in _open)
            if (ReferenceEquals(w, window)) return k;
        return null;
    }

    /// <summary>
    /// List a window under its key. A window that was already listed under that key is replaced (the caller closes it: a chart
    /// opened for other points); the same window is never listed twice.
    /// </summary>
    public void Add(ToolWindowKey key, T window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (KeyOf(window) is { } old) _open.Remove(old);
        _open[key] = window;
    }

    /// <summary>
    /// A window closed: forget it. Only when it is still the one listed: a replacement may have been listed under the same key before
    /// the old one's Closed event arrived, and that must stay. False when it was not listed (already forgotten on a reset).
    /// </summary>
    public bool Forget(T window)
    {
        if (KeyOf(window) is not { } key) return false;
        _open.Remove(key);
        return true;
    }

    /// <summary>
    /// The connection is being replaced: forget every connection-bound window at once and return them for the caller to close. Forgotten
    /// first, so a press right after the reset opens a window on the new connection even if a closing one is still on screen.
    /// </summary>
    public IReadOnlyList<T> TakeConnectionBound()
    {
        var bound = _open.Where(e => e.Key.UsesConnection).ToList();
        foreach (var e in bound) _open.Remove(e.Key);
        return [.. bound.Select(e => e.Value)];
    }
}
