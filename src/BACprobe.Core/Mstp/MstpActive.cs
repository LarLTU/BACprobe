using System.IO.BACnet;
using BACprobe.Core.Discovery;

namespace BACprobe.Core.Mstp;

/// <summary>Joining was refused before anything was transmitted. The message carries the likely cause and next step.</summary>
public sealed class MstpJoinRefusedException(string message) : InvalidOperationException(message);

/// <summary>What the passive survey heard, and whether it is safe to join.</summary>
public sealed record MstpSurveyResult(MstpSnapshot Survey, MstpJoinPlan Plan);

/// <summary>
/// Becoming a master on a live MS/TP trunk (Phase 3). Always starts with a passive survey, never transmits until the plan says it is
/// safe, and uses the library's own MS/TP master state machine for the token handling. Windows only (serial ports and the FTDI check).
/// </summary>
public static class MstpActive
{
    /// <summary>Listen for <paramref name="seconds"/> and decide whether, and at which MAC, to join.</summary>
    public static async Task<MstpSurveyResult> SurveyAsync(string port, int baud, byte? requestedMac, int seconds,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var monitor = new MstpMonitor(baud);
        progress?.Report($"Listening on {port} at {baud} baud for {seconds} s before transmitting anything...");
        string? failed = null;
        using (var capture = new MstpPortCapture(port, monitor))
        {
            using var lost = CancellationTokenSource.CreateLinkedTokenSource(ct);
            capture.Failed += message => { failed = message; lost.Cancel(); };
            capture.Start();
            try { await Task.Delay(TimeSpan.FromSeconds(seconds), lost.Token); }
            catch (OperationCanceledException) when (failed is not null && !ct.IsCancellationRequested) { }
            finally { capture.Stop(); } // frees the port: the library opens it again to join
        }
        // A survey cut short by an unplugged adapter must not be judged on what it heard before: the adapter is gone.
        if (failed is not null)
            throw new IOException($"The adapter on {port} stopped answering during the listen, so the listen was abandoned. Nothing was transmitted. " +
                                  "Likely cause: it was unplugged or its cable came loose. Next step: plug it back in, check the COM port in Device Manager, and listen again.");
        var survey = monitor.Snapshot();
        int? latencyMs = OperatingSystem.IsWindows()
            ? FtdiLatency.ReadAll().FirstOrDefault(l => string.Equals(l.PortName, port, StringComparison.OrdinalIgnoreCase))?.LatencyMs
            : null; // null: unknown, which the plan warns about
        return new MstpSurveyResult(survey, MstpJoinPlanner.Plan(survey, baud, requestedMac, latencyMs));
    }

    /// <summary>
    /// Join the trunk as a master and return a connection that works like the IP one. The caller must already have shown the user the
    /// plan and got a yes. Throws <see cref="MstpJoinRefusedException"/> if the plan says not to join or is too old to trust.
    /// </summary>
    /// <param name="linkLost">
    /// Called once, on the library's MS/TP thread, if the adapter goes away while joined (see <see cref="MstpSerialGuard"/>);
    /// the text has a likely cause and next step. After it, nothing more reaches the trunk: dispose the connection.
    /// </param>
    /// <param name="echoNoticed">Called once, on the library's thread, if the adapter turns out to echo what BACprobe sends (handled).</param>
    public static DiscoveryService Join(string port, int baud, MstpJoinPlan plan, Action<string>? linkLost = null, Action? echoNoticed = null)
    {
        CheckPlan(plan); // before the serial transport is even made
        return JoinOver(new BacnetSerialPortTransport(port, baud), port, plan, linkLost, echoNoticed);
    }

    /// <summary>
    /// <see cref="Join(string, int, MstpJoinPlan, Action{string}?, Action?)"/> over a given serial transport (tests use an in-memory wire).
    /// Same checks; if starting fails, the connection is disposed, which closes the serial transport, so the port is free for the next try.
    /// </summary>
    public static DiscoveryService JoinOver(IBacnetSerialTransport serial, string port, MstpJoinPlan plan, Action<string>? linkLost = null, Action? echoNoticed = null)
    {
        CheckPlan(plan);
        var guard = new MstpSerialGuard(serial, port);
        if (linkLost is not null) guard.Lost += linkLost;
        if (echoNoticed is not null) guard.EchoNoticed += echoNoticed;
        var transport = new BacnetMstpProtocolTransport(guard, plan.Mac, plan.MaxMaster, maxInfoFrames: 1);
        var svc = DiscoveryService.ForTransport(transport, timeoutMs: 4000, retries: 1); // 4 s: a reply can wait a token loop
        try
        {
            svc.Start();
            return svc;
        }
        catch
        {
            svc.Dispose();
            // In case the library left the port open: closing twice is harmless, and the guard swallows port errors.
            guard.Close();
            guard.Dispose();
            throw;
        }
    }

    private static void CheckPlan(MstpJoinPlan plan)
    {
        if (!plan.CanJoin)
            throw new MstpJoinRefusedException("Not joining: the listen said it is not safe to join this trunk. Likely cause: one of the reasons listed with the plan. " +
                                               "Next step: fix that, listen again, and join only when the plan allows it. Nothing was transmitted.");
        if (plan.IsExpired(DateTimeOffset.UtcNow)) throw new MstpJoinRefusedException(plan.ExpiredText(DateTimeOffset.UtcNow));
    }

    /// <summary>The plain-English confirmation a tech must agree to before BACprobe transmits on the trunk.</summary>
    public static string ConfirmationText(string port, int baud, MstpJoinPlan plan) =>
        $"BACprobe will now TRANSMIT on the MS/TP trunk on {port} at {baud} baud, as master MAC {plan.Mac} with Max_Master {plan.MaxMaster}.\n" +
        "It answers Poll For Master, takes the token, passes it on and sends your reads. A wrong address or a slow adapter can disturb the equipment on this trunk.\n" +
        "Only continue if MAC " + plan.Mac + " is not used by any device on it.";
}
