using System.Net.Sockets;

namespace BACprobe.Core;

/// <summary>Sorts the errors that reach the "nobody observed this task" handler into bugs and known noise.</summary>
public static class BackgroundErrors
{
    /// <summary>
    /// The error is only a socket receive that was cut short because BACprobe closed the socket itself. It is not a problem
    /// and needs no crash file.
    /// </summary>
    /// <remarks>
    /// Where it comes from (checked with a small repro on .NET 10): the BACnet library (4.0.0) listens with
    /// <c>UdpClient.BeginReceive</c>, and closing the transport (every rescan, Open job, leaving) aborts that receive. The
    /// library's callback then calls <c>EndReceive</c>, which throws ObjectDisposedException BEFORE it reads the receive's
    /// task, so the task's SocketException (995, OperationAborted) is never observed and the finalizer reports it later.
    /// The library catches the ObjectDisposedException itself; the field holding the socket is private, so this cannot be
    /// fixed from outside. An aborted operation only ever means "the socket was closed under it": anything else (a real
    /// socket error, a mix of errors, anything that is not a socket error) is not matched.
    /// </remarks>
    public static bool IsClosedSocketNoise(Exception? ex)
    {
        if (ex is null) return false;
        var leaves = ex is AggregateException agg ? agg.Flatten().InnerExceptions : [ex];
        return leaves.Count > 0 && leaves.All(e => e is SocketException { SocketErrorCode: SocketError.OperationAborted });
    }
}
