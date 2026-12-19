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
    /// <param name="readingAll">Read all devices is running (its button is disabled meanwhile, so the text must not name it).</param>
    /// <param name="offline">A saved job is open: Read all devices can only use the points the job saved, so the way to more is a scan.</param>
    public static string Find(bool hasQuery, int results, int pointsSearched, int unreadDevices, bool askedNetwork, bool readingAll = false,
        bool offline = false)
    {
        if (results > 0) return "";
        if (readingAll) return "Reading every device's points... The search runs again when the read finishes.";
        if (askedNetwork) return "No device answered the Who-Has. The message below says what to try next.";
        if (pointsSearched == 0)
            return offline
                ? "This saved job holds no points to search. Scan to connect and read the devices, then search."
                : "No points have been read yet. Press Read all devices, or pick a device in the main window, then search.";
        var unread = UnreadHint(unreadDevices, offline);
        var more = unread.Length > 0 ? " " + unread : "";
        if (!hasQuery) return "Type in the box above to search: a name, a type (av, ai:1), a value or is:problem." + more;
        return "No points match. Every word must match: try fewer words or another spelling." + more;
    }

    /// <summary>
    /// What Find says about devices whose points it cannot search yet (also on its status line): connected, Read all devices reads them;
    /// from a saved job they were not saved, and only a scan can read them. Empty when every device is searched.
    /// </summary>
    public static string UnreadHint(int unreadDevices, bool offline) => unreadDevices <= 0 ? ""
        : offline
            ? $"{unreadDevices} device(s) have no points saved in this job: Scan to read them."
            : $"{unreadDevices} device(s) have not been read yet: press Read all devices to include them.";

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
    /// <param name="setAside">Live-input differences that Set aside live inputs hides: they DO differ, so the text must never say "the same".</param>
    public static string Compare(int devices, CompareStage stage, int compared, int listed, bool differencesOnly, int setAside = 0)
    {
        if (devices < 2) return "Compare needs two devices. Scan, or open a job with two or more devices, then open Compare again.";
        return stage switch
        {
            CompareStage.NotCompared => "Pick device A and device B above, then press Compare.",
            CompareStage.Reading => listed > 0 ? "" : "Reading both devices' points...",
            CompareStage.Failed => "Nothing to show: the devices could not be read. The message below says why.",
            _ when listed > 0 => "",
            _ when compared == 0 => "Neither device listed any points to compare.",
            _ when setAside > 0 && differencesOnly =>
                $"Only live inputs differ ({setAside} set aside). Untick Set aside live inputs to see them, or Differences only to list every point.",
            _ when setAside > 0 => $"Every point here is a live input that differs ({setAside} set aside). Untick Set aside live inputs to see them.",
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
        // A device that gives no Acked_Transitions counts as acknowledged (EventText), so this says "nothing waits", not "all acknowledged".
        if (events > 0) return "No alarm here is waiting to be acknowledged. Untick Not acknowledged only to see them all.";
        if (reading) return "Asking the devices for their alarms...";
        if (devicesAnswered == 0 && devicesWithErrors > 0)
            return "No device could be asked for its alarms. Could not check everything, below, says why.";
        if (devicesAnswered == 0) return "";
        if (devicesWithErrors > 0)
            return $"Nothing to list from the {devicesAnswered} device(s) that answered, but {devicesWithErrors} could not be asked: " +
                   "Could not check everything, below, says why.";
        return "Nothing to list: no device reports an alarm or an event waiting to be acknowledged. Press Refresh to look again.";
    }

    private static string Keys(ShortcutAction action) => $"({ShortcutTable.KeysFor(action)})";
}
