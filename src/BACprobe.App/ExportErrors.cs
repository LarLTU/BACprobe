using BACprobe.Core.Export;

namespace BACprobe.App;

/// <summary>What an export command shows when saving failed: <see cref="ExportFailure"/>'s cause and next step, and for anything that is
/// not a file problem (a bug) a details file next to the write log, so it can be reported.</summary>
internal static class ExportErrors
{
    public static string Explain(Exception ex, string path)
    {
        var text = ExportFailure.Explain(ex, path);
        if (ExportFailure.IsFileProblem(ex)) return text;
        return CrashLog.Write(ex, $"export to {path}") is { } details ? $"{text} Details: {details}" : text;
    }
}
