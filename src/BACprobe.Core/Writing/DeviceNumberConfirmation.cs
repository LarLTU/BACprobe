namespace BACprobe.Core.Writing;

public enum DeviceNumberCheck { GoAhead, Refused, AskAtPrompt }

/// <summary>What to do about a restart or mute from the command line; <see cref="Message"/> explains a refusal.</summary>
public sealed record DeviceNumberDecision(DeviceNumberCheck Check, string Message = "");

/// <summary>
/// The command line's typed confirmation for a restart or mute, as in the app: the device number must be typed, and --yes does NOT
/// skip that, so a script cannot restart the wrong device by a slip in --device. It is typed at the prompt, or given as
/// --confirm-device n, which must match the device the command reached. Pure.
/// </summary>
public static class DeviceNumberConfirmation
{
    /// <param name="expected">The device number the command reached.</param>
    /// <param name="confirmGiven">--confirm-device was on the command line (<paramref name="confirmValue"/> is what followed it).</param>
    public static DeviceNumberDecision Decide(string expected, bool confirmGiven, string? confirmValue, bool yes, bool inputRedirected)
    {
        if (confirmGiven)
        {
            if (string.Equals(confirmValue?.Trim(), expected, StringComparison.Ordinal)) return new(DeviceNumberCheck.GoAhead);
            if (string.IsNullOrWhiteSpace(confirmValue))
                return new(DeviceNumberCheck.Refused,
                    $"--confirm-device needs the device number after it, here {expected}. Nothing was sent.\n" +
                    "  Likely cause: the number was left out, or another option came straight after it.\n" +
                    $"  Next step:    add it: --confirm-device {expected}.");
            return new(DeviceNumberCheck.Refused,
                $"--confirm-device {confirmValue.Trim()} does not match device {expected}, the device this command reached. Nothing was sent.\n" +
                "  Likely cause: --device and --confirm-device name different devices (a typo, or a script pointed at the wrong one).\n" +
                $"  Next step:    check which device you mean; to go ahead with device {expected}, use --confirm-device {expected}.");
        }
        if (yes)
            return new(DeviceNumberCheck.Refused,
                "A restart or mute needs the device number typed to confirm, and --yes does not skip that. Nothing was sent.\n" +
                "  Likely cause: a script used --yes alone, as for other commands.\n" +
                $"  Next step:    add --confirm-device {expected} (it must match --device), or run it in a terminal and type the number.");
        if (inputRedirected)
            return new(DeviceNumberCheck.Refused,
                "This needs the device number typed to confirm, and there is no keyboard to type it on. Nothing was sent.\n" +
                "  Likely cause: the command was run from a script, or its input was redirected.\n" +
                $"  Next step:    run it in a terminal, or add --confirm-device {expected}.");
        return new(DeviceNumberCheck.AskAtPrompt);
    }

    /// <summary>What was typed at the prompt goes ahead only if it is the device number.</summary>
    public static bool Typed(string? typed, string expected) => string.Equals(typed?.Trim(), expected, StringComparison.Ordinal);
}
