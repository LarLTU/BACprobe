using System.IO;
using BACprobe.Core.Writing;

namespace BACprobe.App;

/// <summary>
/// Writes an unexpected error to a dated file next to the write log, so a bug report can include it. Local only; the file can hold
/// device and point names from the error text, so it is worth a look before sharing.
/// </summary>
internal static class CrashLog
{
    public static string Folder => Path.GetDirectoryName(WriteLog.DefaultPath)!;

    /// <summary>Returns the file written, or null if even that failed.</summary>
    public static string? Write(Exception? ex, string where)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var path = Path.Combine(Folder, $"crash-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            File.AppendAllText(path,
                $"BACprobe {typeof(CrashLog).Assembly.GetName().Version} - {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} - {where}{Environment.NewLine}" +
                $"{ex}{Environment.NewLine}{Environment.NewLine}");
            return path;
        }
        catch (Exception) { return null; }
    }
}
