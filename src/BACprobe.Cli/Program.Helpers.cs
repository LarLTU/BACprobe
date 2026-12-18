using BACprobe.Core.Writing;

namespace BACprobe.Cli;

internal static partial class Program
{
    /// <summary>What every command says when a device does not answer Who-Is.</summary>
    private static string NoWhoIsAnswer(string headline) =>
        headline + "\n" +
        "  Likely cause: wrong instance number, wrong adapter/subnet, or the device is behind a router/BBMD.\n" +
        "  Next step:    run 'bacprobe discover' to list the devices that do answer, or try a longer --wait.";

    private static string NoWhoIsAnswer(long instance) => NoWhoIsAnswer($"Device {instance} did not answer Who-Is.");

    /// <summary>
    /// The write log for one command. If the file cannot be written, that is said at once on stderr with a likely cause and next step;
    /// the device change is neither blocked nor undone, and the exit code still describes what happened on the device.
    /// </summary>
    private static WriteLog OpenWriteLog()
    {
        var log = new WriteLog(WriteLog.DefaultPath);
        log.FileFailed += p => Console.Error.WriteLine($"\nWARNING: {p.Full}\n");
        return log;
    }

    /// <summary>"Logged to ...", or that some or all of it was not (the warning above says why).</summary>
    private static string LoggedLine(WriteLog log) => log.UnsavedCount == 0
        ? $"Logged to {WriteLog.DefaultPath}"
        : log.UnsavedCount == log.Entries.Count
            ? $"NOT logged to {WriteLog.DefaultPath} (see the warning above)."
            : $"Logged to {WriteLog.DefaultPath}, except {log.UnsavedCount} entr{(log.UnsavedCount == 1 ? "y" : "ies")} (see the warning above).";

    /// <summary>
    /// For a restart or mute: the device number must be typed, as in the app, and --yes does NOT skip that, so a script cannot restart
    /// the wrong device by a slip in --device. It is typed at the prompt, or given as --confirm-device n (which must match the device
    /// the command reached). Null to go ahead, otherwise the exit code (0 cancelled, 1 refused).
    /// </summary>
    private static int? ConfirmDeviceNumber(Dictionary<string, string?> opts, string expected, string cancelled)
    {
        var decision = DeviceNumberConfirmation.Decide(expected, opts.TryGetValue("confirm-device", out var given), given,
            opts.ContainsKey("yes"), Console.IsInputRedirected);
        switch (decision.Check)
        {
            case DeviceNumberCheck.GoAhead: return null;
            case DeviceNumberCheck.Refused: return Fail(decision.Message);
        }
        Console.Write($"Type the device number ({expected}) to go ahead, anything else cancels: ");
        if (DeviceNumberConfirmation.Typed(Console.ReadLine(), expected)) return null;
        Console.WriteLine(cancelled);
        return 0;
    }

    private enum Consent { GoAhead, Cancelled, CannotAsk }

    /// <summary>
    /// Ask the person at the keyboard before something changes a device: --yes skips the question (scripts), and with no keyboard (input
    /// redirected) nobody can be asked, so it does not go ahead.
    /// </summary>
    private static Consent AskToGoAhead(Dictionary<string, string?> opts, string prompt, string expected = "y")
    {
        if (opts.ContainsKey("yes")) return Consent.GoAhead;
        if (Console.IsInputRedirected) return Consent.CannotAsk;
        Console.Write(prompt);
        return string.Equals(Console.ReadLine()?.Trim(), expected, StringComparison.OrdinalIgnoreCase) ? Consent.GoAhead : Consent.Cancelled;
    }

    /// <summary>
    /// <see cref="AskToGoAhead"/> for a command: null to go ahead, otherwise the exit code to return (0 cancelled, with
    /// <paramref name="cancelled"/> printed; 1 nobody to ask).
    /// </summary>
    private static int? ConfirmOrExit(Dictionary<string, string?> opts, string prompt, string cancelled, string expected = "y")
    {
        switch (AskToGoAhead(opts, prompt, expected))
        {
            case Consent.GoAhead:
                return null;
            case Consent.CannotAsk:
                return Fail("This needs a person to confirm. Run it in a terminal, or add --yes if you are scripting it.");
            default:
                Console.WriteLine(cancelled);
                return 0;
        }
    }
}
