namespace BACprobe.Core;

/// <summary>Classifies the library's plain exceptions.</summary>
public static class BacnetFailure
{
    /// <summary>
    /// The device did not answer (as opposed to answering "no"). After a timeout, trying the same device again with
    /// smaller requests only waits out more timeouts.
    /// </summary>
    /// <remarks>
    /// What the library (BACnet 4.0.0) throws when nothing came back, checked against its source:
    /// <list type="bullet">
    /// <item>most *Async methods: <see cref="TimeoutException"/> ("Failed to ... on/from ...") once every retry has timed out;</item>
    /// <item><c>ReadPropertyAsync</c> and the params-array <c>ReadPropertyMultipleAsync</c>: a plain <see cref="Exception"/>
    /// "Failed to read property ..." / "Failed to read multiple properties ..." with no "timeout" in it;</item>
    /// <item>the older Begin/End and synchronous methods: "Wait Timeout"; a send the transport could not finish: an
    /// <see cref="IOException"/> "Write Timeout".</item>
    /// </list>
    /// Anything the device itself sent back ("Error from device: ...", "Abort from device ...", "Reject from device ...") is an answer,
    /// even when its code mentions a timeout (ERROR_CODE_TIMEOUT, ABORT TSM_TIMEOUT): the device is there and talking.
    /// </remarks>
    public static bool IsTimeout(Exception ex)
    {
        if (ex is AggregateException { InnerExceptions.Count: 1 } one) return IsTimeout(one.InnerExceptions[0]);
        if (IsDeviceAnswer(ex)) return false;
        return ex is TimeoutException || IsTimeoutMessage(ex.Message);
    }

    /// <summary>The same test on a message alone (for callers that only kept the text). A device's own error is never a timeout.</summary>
    public static bool IsTimeoutMessage(string message) =>
        message is "Wait Timeout" or "Write Timeout"
        || message.StartsWith("Failed to read property ", StringComparison.Ordinal)
        || message.StartsWith("Failed to read multiple properties ", StringComparison.Ordinal)
        || message.StartsWith("The device stopped answering", StringComparison.Ordinal); // BACprobe's own, after MaxTimeoutsInARow

    /// <summary>The device answered with an error, abort or reject (the library's wording for each).</summary>
    public static bool IsDeviceAnswer(Exception ex) =>
        ex.Message.StartsWith("Error from device", StringComparison.Ordinal)
        || ex.Message.StartsWith("Abort from device", StringComparison.Ordinal)
        || ex.Message.StartsWith("Reject from device", StringComparison.Ordinal);

    /// <summary>
    /// The device aborted the request, which for a read almost always means the answer would not fit in what it can
    /// send (no segmentation, or a small max APDU). Asking for less usually works.
    /// </summary>
    public static bool IsAbort(Exception ex) => ex.Message.Contains("abort", StringComparison.OrdinalIgnoreCase);

    /// <summary>After this many timeouts in a row from one device, treat it as not answering instead of waiting out every request.</summary>
    public const int MaxTimeoutsInARow = 3;
}
