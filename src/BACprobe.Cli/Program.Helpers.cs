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
        if (opts.TryGetValue("confirm-device", out var given))
        {
            if (string.Equals(given?.Trim(), expected, StringComparison.Ordinal)) return null;
            if (string.IsNullOrWhiteSpace(given))
                return Fail($"--confirm-device needs the device number after it, here {expected}. Nothing was sent.\n" +
                            "  Likely cause: the number was left out, or another option came straight after it.\n" +
                            $"  Next step:    add it: --confirm-device {expected}.");
            return Fail($"--confirm-device {given} does not match device {expected}, the device this command reached. Nothing was sent.\n" +
                        "  Likely cause: --device and --confirm-device name different devices (a typo, or a script pointed at the wrong one).\n" +
                        $"  Next step:    check which device you mean; to go ahead with device {expected}, use --confirm-device {expected}.");
        }
        if (opts.ContainsKey("yes"))
            return Fail("A restart or mute needs the device number typed to confirm, and --yes does not skip that. Nothing was sent.\n" +
                        "  Likely cause: a script used --yes alone, as for other commands.\n" +
                        $"  Next step:    add --confirm-device {expected} (it must match --device), or run it in a terminal and type the number.");
        if (Console.IsInputRedirected)
            return Fail($"This needs the device number typed to confirm, and there is no keyboard to type it on. Nothing was sent.\n" +
                        "  Likely cause: the command was run from a script, or its input was redirected.\n" +
                        $"  Next step:    run it in a terminal, or add --confirm-device {expected}.");
        Console.Write($"Type the device number ({expected}) to go ahead, anything else cancels: ");
        if (string.Equals(Console.ReadLine()?.Trim(), expected, StringComparison.Ordinal)) return null;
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
