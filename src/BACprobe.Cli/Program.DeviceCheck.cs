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
            Console.WriteLine("  (No --address: the Who-Is sent straight to it is skipped, and ping uses the address that answers the broadcast.)");

        // Print each step as it finishes. Progress<T> would post to the thread pool and could print out of order.
        var result = await svc.CreateDeviceChecker().RunAsync(target, options, new ConsoleSteps());

        Console.WriteLine();
        Console.WriteLine(result.Summary);
        PrintFindings(result.Findings);
        return result.Healthy ? 0 : ExitProblemsFound;
    }

    private sealed class ConsoleSteps : IProgress<DeviceCheckStep>
    {
        public void Report(DeviceCheckStep step)
        {
            if (step.State is CheckStepState.Done or CheckStepState.Skipped) Console.WriteLine($"  {step.Title}: {step.Detail}");
        }
    }
}
