using BACprobe.Core.Writing;

namespace BACprobe.Core.Jobs;

/// <summary>
/// The recent job files list (File > Open recent, the Job drop-down, the start page): the last <see cref="Max"/> files opened or
/// saved, most recent first, each once. Paths are compared case-insensitively after <see cref="Path.GetFullPath(string)"/>, as Windows does.
/// Nothing here looks at the disk: an entry on a network drive that is offline today stays listed, and is only removed when the tech says so.
/// </summary>
public static class RecentJobs
{
    public const int Max = 10;

    /// <summary>The list with <paramref name="path"/> moved (or added) to the top, capped at <see cref="Max"/>. Unchanged if the path is not usable.</summary>
    public static IReadOnlyList<string> Add(IEnumerable<string?>? list, string path) =>
        Normalize(path) is { } full ? Clean([full, .. list ?? []]) : Clean(list);

    /// <summary>The list without <paramref name="path"/> (however it is spelled).</summary>
    public static IReadOnlyList<string> Remove(IEnumerable<string?>? list, string path)
    {
        var full = Normalize(path);
        return Clean((list ?? []).Where(p => full is null || Normalize(p) is not { } q || !Same(q, full)));
    }

    /// <summary>
    /// A list as it came from settings.json: blanks and unusable paths dropped, each path made full, repeats removed (the first, most recent,
    /// wins), capped at <see cref="Max"/>. A missing list is empty.
    /// </summary>
    public static IReadOnlyList<string> Clean(IEnumerable<string?>? list)
    {
        var result = new List<string>();
        foreach (var p in list ?? [])
        {
            if (result.Count == Max) break;
            if (Normalize(p) is { } full && !result.Any(r => Same(r, full))) result.Add(full);
        }
        return result;
    }

    /// <summary>True when both name the same file (case-insensitive, after making them full paths).</summary>
    public static bool SamePath(string a, string b) => Normalize(a) is { } x && Normalize(b) is { } y && Same(x, y);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>The full path, or null for a blank or malformed one.</summary>
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetFullPath(path.Trim()); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>The file name, as messages name it.</summary>
    public static string FileName(string path) => Path.GetFileName(path) is { Length: > 0 } name ? name : path;

    /// <summary>What a list shows first: the file name, without the .bacprobe every job file has (any other extension is kept).</summary>
    public static string DisplayName(string path) =>
        string.Equals(Path.GetExtension(path), JobFile.Extension, StringComparison.OrdinalIgnoreCase) && Path.GetFileNameWithoutExtension(path) is { Length: > 0 } bare
            ? bare
            : FileName(path);

    /// <summary>The folder, shortened from the middle (drive or share kept, then the last folders) to about <paramref name="maxChars"/>.</summary>
    public static string ShortFolder(string path, int maxChars = 40)
    {
        var folder = Path.GetDirectoryName(path) ?? "";
        if (folder.Length <= maxChars) return folder;
        var root = Path.GetPathRoot(folder) ?? "";
        var parts = folder[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var tail = "";
        var kept = 0;
        for (var i = parts.Length - 1; i >= 0; i--)
        {
            var next = parts[i] + (tail.Length > 0 ? Path.DirectorySeparatorChar + tail : "");
            if (tail.Length > 0 && root.Length + 2 + next.Length > maxChars) break;
            tail = next;
            kept++;
        }
        if (kept == parts.Length) return folder; // nothing would be left out: the list trims the end instead
        return root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar + "…" + Path.DirectorySeparatorChar + tail;
    }

    /// <summary>
    /// Why a recent job file is not there, judged from which part of its path still exists. <paramref name="folderExists"/> is asked about the
    /// file's folder and its drive or share (it is Directory.Exists in the app; tests pass a fake).
    /// </summary>
    public static RecentJobProblem ExplainMissing(string path, Func<string, bool> folderExists)
    {
        var folder = Path.GetDirectoryName(path) ?? "";
        var root = Path.GetPathRoot(path) ?? "";
        if (root.Length > 0 && !folderExists(root))
        {
            var where = root.StartsWith(@"\\", StringComparison.Ordinal) ? $"the network share {root.TrimEnd('\\')}" : $"drive {root.TrimEnd('\\')}";
            return new RecentJobProblem(path, $"Cannot reach {where}",
                $"The job is on {where}, which is not connected now: a USB drive that is unplugged, a network drive that is offline, or a VPN that is not up.",
                $"Connect {where}, then open the job again. Keep it in the list unless it is gone for good.",
                DriveMissing: true);
        }
        if (folder.Length > 0 && !folderExists(folder))
            return new RecentJobProblem(path, "The job's folder is not there",
                "Its folder was moved, renamed or deleted (the drive itself is there), or your Windows account is not allowed to open it.",
                "Use Open job... to find the file where it is now; that adds it to the list again. Then remove the old entry.");
        return new RecentJobProblem(path, "The job file is not there",
            "The file was moved, renamed or deleted (its folder is still there), or your Windows account is not allowed to read it.",
            "Use Open job... to find the file where it is now; that adds it to the list again. Then remove the old entry. " +
            "If it is still there, ask whoever looks after that folder for read access.");
    }

    /// <summary>A recent job file that is there but would not open; <paramref name="error"/> is the job file's own message (it names the cause).</summary>
    public static RecentJobProblem ExplainUnreadable(string path, string error) =>
        new(path, "The job file would not open",
            string.Join("\n", error.Split('\n').Select(l => string.Join(' ', l.Split(' ', StringSplitOptions.RemoveEmptyEntries))).Where(l => l.Length > 0)),
            "", Unreadable: true);
}

/// <summary>Why a recent job could not be opened, with a likely cause and a next step. The app offers to remove it from the list.</summary>
/// <param name="DriveMissing">The drive or share is not connected: the file is probably fine.</param>
/// <param name="Unreadable">The file is there but is not a job this version can read; <see cref="Cause"/> holds the job file's own explanation.</param>
public sealed record RecentJobProblem(string Path, string Headline, string Cause, string NextStep, bool DriveMissing = false, bool Unreadable = false)
{
    public PromptContent Prompt => new("Recent job",
        Headline,
        [
            new ConfirmFact("File", RecentJobs.FileName(Path)),
            new ConfirmFact("Folder", System.IO.Path.GetDirectoryName(Path) ?? ""),
            .. Unreadable ? Array.Empty<ConfirmFact>() : [new ConfirmFact("Likely cause", Cause), new ConfirmFact("Next step", NextStep)],
        ],
        Unreadable
            ? Cause + "\n\nIf this file is damaged for good, remove it from the recent list."
            : DriveMissing
                ? "BACprobe keeps the entry until you remove it, so an offline drive never empties the list."
                : "Remove it from the recent list if you no longer need it there.");
}
