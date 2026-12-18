namespace BACprobe.Core.Export;

/// <summary>
/// Why saving an export (point list, trend, chart) failed, worded for the tech with a likely cause and a next step. Any exception:
/// besides the file system's own (open in Excel, read-only folder, full disk, a drive that went), the writer itself can fail
/// (ClosedXML rejects some values), and none of that may reach the app's last-resort crash handler.
/// </summary>
public static class ExportFailure
{
    // HRESULTs for "disk full" (ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL).
    private const int DiskFull = unchecked((int)0x80070070), HandleDiskFull = unchecked((int)0x80070027);

    /// <summary>True when the problem is the file or the folder, so trying another place can help; false for a bug in BACprobe.</summary>
    public static bool IsFileProblem(Exception ex) => ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    public static string Explain(Exception ex, string path)
    {
        var what = $"Could not save {Path.GetFileName(path)}: {ex.Message.TrimEnd()}";
        if (!what.EndsWith('.')) what += ".";
        return ex switch
        {
            UnauthorizedAccessException or System.Security.SecurityException =>
                $"{what} Likely cause: the folder is protected or read-only, or the file is marked read-only. " +
                "Next step: save to another folder, such as Documents.",
            DirectoryNotFoundException or DriveNotFoundException =>
                $"{what} Likely cause: the folder was removed, or the USB drive or network share it was on went away. " +
                "Next step: choose another location.",
            IOException io when io.HResult is DiskFull or HandleDiskFull =>
                $"{what} Likely cause: the disk is full. Next step: free some space, or save to another drive.",
            PathTooLongException =>
                $"{what} Likely cause: the folder and file name together are too long for Windows. Next step: use a shorter name or a folder nearer the drive's root.",
            IOException =>
                $"{what} Likely cause: the file is open in Excel or another program. Next step: close it there, or save under another name.",
            _ =>
                $"{what} Likely cause: something in the data that BACprobe could not write into this kind of file (a bug in BACprobe). " +
                "Nothing was saved. Next step: try the other file type (CSV instead of Excel), and report the problem with the details file if one is named.",
        };
    }
}
