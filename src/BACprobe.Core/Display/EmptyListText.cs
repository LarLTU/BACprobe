using BACprobe.Core.Shortcuts;

namespace BACprobe.Core.Display;

/// <summary>Where the Compare window is: what its point list can be empty for.</summary>
public enum CompareStage
{
    /// <summary>Opened, nothing compared yet.</summary>
    NotCompared,
    /// <summary>Reading both devices' points.</summary>
    Reading,
    /// <summary>The last compare threw (the status line says why).</summary>
    Failed,
    /// <summary>Compared; the rows are the result.</summary>
    Compared,
}

/// <summary>
/// The line a tool window shows over an empty list: why it is empty and what to do next. Empty text means the list has rows, or
/// the window's filter box is what hides them (the box says "No matches" itself), so nothing is drawn. Pure, so the choice of words
/// is tested; the windows only pass in what they know. Every text ends in a full stop and fits one or two lines at 1038 DIP.
/// </summary>
public static class EmptyListText
{
    /// <summary>The Find window: before a search, a search with no hits, or a Who-Has nobody answered.</summary>
    /// <param name="hasQuery">Words are typed.</param>
    /// <param name="results">Rows in the result list.</param>
    /// <param name="pointsSearched">Points read so far, on every device (what a search can find).</param>
    /// <param name="unreadDevices">Devices whose point list has not been read yet.</param>
    /// <param name="askedNetwork">The list holds Who-Has answers, not search results.</param>
    public static string Find(bool hasQuery, int results, int pointsSearched, int unreadDevices, bool askedNetwork)
    {
        if (results > 0) return "";
        if (askedNetwork) return "No device answered the Who-Has. The message below says what to try next.";
        var readAll = unreadDevices > 0
            ? $" {unreadDevices} device(s) have not been read yet: press Read all devices to include them."
            : "";
        if (!hasQuery)
            return pointsSearched == 0
                ? "No points have been read yet. Press Read all devices, or pick a device in the main window, then search."
                : "Type in the box above to search: a name, a type (av, ai:1), a value or is:problem." + readAll;
        return "No points match. Every word must match: try fewer words or another spelling." + readAll;
    }

    /// <summary>The Watch list with no points on it (connected or a saved job: the words are the same).</summary>
    public static string Watch(int points) => points > 0
        ? ""
        : $"No points on the watch list. Select a point in the main window and press Watch {Keys(ShortcutAction.WatchPoint)}, or right-click it.";

    /// <summary>The Compare window's point list.</summary>
    /// <param name="devices">Devices to choose from.</param>
    /// <param name="stage">Where the window is.</param>
    /// <param name="compared">Points lined up by the last compare (before Differences only and Set aside live inputs).</param>
    /// <param name="listed">Rows those two leave in the list (the filter box comes on top and speaks for itself).</param>
    /// <param name="differencesOnly">Differences only is ticked.</param>
    public static string Compare(int devices, CompareStage stage, int compared, int listed, bool differencesOnly)
    {
        if (devices < 2) return "Compare needs two devices. Scan, or open a job with two or more devices, then open Compare again.";
        return stage switch
        {
            CompareStage.NotCompared => "Pick device A and device B above, then press Compare.",
            CompareStage.Reading => listed > 0 ? "" : "Reading both devices' points...",
            CompareStage.Failed => "Nothing to show: the devices could not be read. The message below says why.",
            _ when listed > 0 => "",
            _ when compared == 0 => "Neither device listed any points to compare.",
            _ when differencesOnly => "No differences: the points are the same on both devices. Untick Differences only to list them all.",
            _ => "",
        };
    }

    /// <summary>The Alarms window's list.</summary>
    /// <param name="reading">A read is going on.</param>
    /// <param name="failed">The last read threw (the status line says why).</param>
    /// <param name="devicesAnswered">Devices asked without an error so far.</param>
    /// <param name="devicesWithErrors">Devices that could not be asked.</param>
    /// <param name="events">Events read, all devices.</param>
    /// <param name="listed">Rows Not acknowledged only leaves in the list (the filter box comes on top and speaks for itself).</param>
    public static string Alarms(bool reading, bool failed, int devicesAnswered, int devicesWithErrors, int events, int listed)
    {
        if (listed > 0) return "";
        if (failed) return "The alarms could not be read. The message below says why.";
        if (events > 0) return "Every alarm here is acknowledged. Untick Not acknowledged only to see them.";
        if (reading) return "Asking the devices for their alarms...";
        if (devicesAnswered == 0 && devicesWithErrors > 0)
            return "No device could be asked for its alarms. Could not check everything, below, says why.";
        if (devicesAnswered == 0) return "";
        return "Nothing to list: no device reports an alarm or an event waiting to be acknowledged. Press Refresh to look again.";
    }

    private static string Keys(ShortcutAction action) => $"({ShortcutTable.KeysFor(action)})";
}
