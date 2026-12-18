using BACprobe.Core.Discovery;

namespace BACprobe.Cli;

internal static partial class Program
{
    /// <summary>Exit code of a diagnostic command that found something worth fixing (also compare and alarms).</summary>
    private const int ExitProblemsFound = 5;

    /// <summary>
    /// "Check this device": ping, Who-Is for its number (sent to it and broadcast), a few timed reads, then a plain-English verdict.
    /// Reads and Who-Is only. Exit 0 = healthy, 5 = problems found (anything worse than a note).
    /// </summary>
    private static async Task<int> DeviceCheckAsync(Dictionary<string, string?> opts)
    {
        if (!opts.TryGetValue("device", out var text) || !uint.TryParse(text, out var instance) || instance > 4194302)
            throw new ArgumentException("Say which device with --device <instance number> (0-4194302). 'bacprobe discover' lists them.");
        int? count = opts.ContainsKey("count") ? IntOpt(opts, "count", DeviceCheckOptions.DefaultIpReads) : null;
        if (count is < 1 or > DeviceCheckOptions.MaxReads)
            throw new ArgumentException($"--count must be between 1 and {DeviceCheckOptions.MaxReads}.");
        var mstp = opts.ContainsKey("mstp");
        if (!DeviceCheckTarget.TryParseAddress(opts.GetValueOrDefault("address"), mstp, out var address, out var addressError))
            throw new ArgumentException(addressError);

        var (svc, error) = await OpenSessionAsync(opts);
        if (svc is null) return Fail(error!);
        using var _ = svc;

        var options = DeviceCheckOptions.For(svc.IsSharedMedium, count);
        var target = new DeviceCheckTarget(instance, address);
        Console.WriteLine($"Checking device {instance}{(target.AddressText is { } a ? $" at {a}" : "")}: " +
                          $"{(options.PingCount > 0 ? "ping, " : "")}Who-Is and {options.ReadCount} read{(options.ReadCount == 1 ? "" : "s")}, one at a time. Nothing is written.");
        if (address is null)
            Console.WriteLine($"  (No --address: the Who-Is sent straight to it is skipped{(options.PingCount > 0 ? ", and ping uses the address that answers the broadcast" : "")}.)");

        // Just joined an MS/TP trunk: nothing goes out until the ring hands BACprobe its first token, so the check's timed waits would
        // run out before its Who-Is is even sent. Wait until any device answers a Who-Is (proof BACprobe is in the ring), as mstp-discover does.
        if (svc.IsSharedMedium && !await WaitForTokenAsync(svc, IntOpt(opts, "wait", 30)))
            Console.WriteLine("  No device on the trunk answered a Who-Is yet, so BACprobe may not have the token: the check may say \"did not answer\" " +
                              "for that reason alone. Next step: if it does, run it again with a longer --wait 60.");

        // Print each step as it finishes. Progress<T> would post to the thread pool and could print out of order.
        var result = await svc.CreateDeviceChecker().RunAsync(target, options, new ConsoleSteps());

        Console.WriteLine();
        Console.WriteLine(result.Summary);
        PrintFindings(result.Findings);
        return result.Healthy ? 0 : ExitProblemsFound;
    }

    /// <summary>Ask Who-Is (every device) every few seconds until something answers or <paramref name="seconds"/> pass.</summary>
    private static async Task<bool> WaitForTokenAsync(DiscoveryService svc, int seconds)
    {
        Console.WriteLine($"  Waiting for the MS/TP token (up to {seconds} s): asking Who-Is until any device answers...");
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
            if ((await svc.WhoIsAsync(-1, -1, TimeSpan.FromSeconds(Math.Min(3, seconds)))).Count > 0) return true;
        return false;
    }

    private sealed class ConsoleSteps : IProgress<DeviceCheckStep>
    {
        public void Report(DeviceCheckStep step)
        {
            if (step.State is CheckStepState.Done or CheckStepState.Skipped) Console.WriteLine($"  {step.Title}: {step.Detail}");
        }
    }
}
