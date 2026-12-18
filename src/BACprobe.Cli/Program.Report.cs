using System.Text;
using BACprobe.Core.Reporting;

namespace BACprobe.Cli;

internal static partial class Program
{
    /// <summary>
    /// 'report --job f.bacprobe [--out r.html] [--force]': a handover report from a saved job, with no network traffic. A live report
    /// (with the network check, alarms and what this session left in place) is made in the app: File > Handover report.
    /// </summary>
    private static int Report(Dictionary<string, string?> opts)
    {
        if (!opts.TryGetValue("job", out var jobPath) || jobPath is null)
            return Fail("Name the saved job: bacprobe report --job <site.bacprobe> [--out <report.html>].\n" +
                        "  A live report (network check, alarms, what is still overridden) is made in the app: File > Handover report.");

        var job = LoadJob(jobPath);
        var path = opts.TryGetValue("out", out var o) && o is { Length: > 0 }
            ? o
            : $"{SafeName(job.Info.Name.Length > 0 ? job.Info.Name : "bacprobe")}-handover-{DateTime.Now:yyyy-MM-dd}.html";
        if (!path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)) path += ".html";
        if (File.Exists(path) && !opts.ContainsKey("force"))
            return Fail($"{path} already exists.\n  Next step: pick another name with --out, or add --force to overwrite it.");

        var input = HandoverInput.FromJob(job, DateTimeOffset.Now, typeof(Program).Assembly.GetName().Version?.ToString() ?? "");
        var report = HandoverReport.Build(input);
        try
        {
            File.WriteAllText(path, HandoverHtml.Render(report), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail($"Could not write {path}: {ex.Message}\n" +
                        "  Likely cause: the file is open in another program, or the folder is read-only.\n" +
                        "  Next step:    close the file or choose another place with --out.");
        }

        Console.WriteLine($"Saved the handover report for \"{job.Info.Name}\" to {Path.GetFullPath(path)}.");
        Console.WriteLine($"  {report.DeviceCount} device(s), {report.Problems.Count} point(s) to look at, {report.WriteCount} change(s) logged.");
        Console.WriteLine("  Made from a saved job: no network check, alarms or record of what BACprobe left in place (the report lists what is missing).");
        return 0;
    }

    private static string SafeName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var safe = new string([.. name.Trim().Select(c => bad.Contains(c) ? '-' : c)]);
        return safe.Length == 0 ? "bacprobe" : safe;
    }
}
