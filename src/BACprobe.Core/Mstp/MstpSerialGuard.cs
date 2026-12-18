using System.IO.BACnet;

namespace BACprobe.Core.Mstp;

/// <summary>Thrown into the library's MS/TP thread once the adapter is gone: it stops that thread instead of letting it spin.</summary>
public sealed class MstpLinkLostException(string message) : IOException(message);

/// <summary>
/// Sits between the library's MS/TP master and the serial port, and notices when the adapter goes away.
/// Without it, an unplugged adapter makes the library's serial wrapper return -1 for every read, its idle loop retries at once,
/// and the MS/TP thread spins forever while every request just times out with no explanation. With it, a dead port raises
/// <see cref="Lost"/> once (with a likely cause and next step) and the library's thread stops.
/// A deliberate <see cref="Close"/> (leaving the trunk) never counts as lost.
/// </summary>
public sealed class MstpSerialGuard(IBacnetSerialTransport inner, string portName) : IBacnetSerialTransport
{
    /// <summary>Reads that fail in a row before the port counts as gone (one can be a hiccup; an unplugged port fails every time).</summary>
    public const int FailuresInARow = 3;

    private volatile bool _closing;
    private string? _lostReason;
    private int _failures;

    /// <summary>Raised once, on the library's MS/TP thread, when the adapter stops working. The text has a likely cause and next step.</summary>
    public event Action<string>? Lost;

    /// <summary>The <see cref="Lost"/> text, or null while the port works.</summary>
    public string? LostText { get; private set; }

    public bool IsLost => Volatile.Read(ref _lostReason) is not null;

    public int BytesToRead
    {
        get
        {
            if (IsLost) return 0;
            try { return inner.BytesToRead; }
            catch (Exception ex) when (IsPortError(ex)) { return 0; }
        }
    }

    public void Open() => inner.Open();

    public int Read(byte[] buffer, int offset, int length, int timeoutMs)
    {
        ThrowIfLost();
        int rx;
        try { rx = inner.Read(buffer, offset, length, timeoutMs); }
        catch (Exception ex) when (IsPortError(ex)) { throw Fail(ex.Message); }

        if (rx > 0 || rx == -BacnetMstpProtocolTransport.ETIMEDOUT)
        {
            _failures = 0;
            return rx;
        }
        // -1 is the library's "the port threw", 0 "the port is closed". While leaving, that is expected.
        if (_closing) return rx;
        if (++_failures >= FailuresInARow) throw Fail("the port stopped returning data");
        return rx;
    }

    public void Write(byte[] buffer, int offset, int length)
    {
        ThrowIfLost();
        try { inner.Write(buffer, offset, length); }
        catch (Exception ex) when (IsPortError(ex)) { throw Fail(ex.Message); }
    }

    public void Close()
    {
        _closing = true;
        try { inner.Close(); }
        catch (Exception ex) when (IsPortError(ex)) { } // closing an unplugged port can throw: it is closed either way
    }

    public void Dispose()
    {
        _closing = true;
        try { inner.Dispose(); }
        catch (Exception ex) when (IsPortError(ex)) { }
    }

    public override string ToString() => portName;

    private void ThrowIfLost()
    {
        if (Volatile.Read(ref _lostReason) is { } reason) throw new MstpLinkLostException(reason);
    }

    private MstpLinkLostException Fail(string reason)
    {
        if (_closing) return new MstpLinkLostException("The port was closed.");
        if (Interlocked.CompareExchange(ref _lostReason, reason, null) is null)
        {
            LostText = LostMessage(portName, reason);
            Lost?.Invoke(LostText);
        }
        return new MstpLinkLostException(LostText ?? reason);
    }

    private static bool IsPortError(Exception ex) =>
        ex is (IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException or ObjectDisposedException)
            and not MstpLinkLostException;

    /// <summary>What to tell the tech when the adapter goes while joined.</summary>
    public static string LostMessage(string port, string reason) =>
        $"Lost the MS/TP adapter on {port} ({reason.TrimEnd('.')}). BACprobe is no longer on the trunk; the other masters carry on without it within a second. " +
        "Likely cause: the USB adapter was unplugged, its cable or the trunk connector came loose, or Windows switched the USB port off to save power. " +
        "Next step: plug the adapter back in, check it appears in Device Manager with the same COM port, then connect to the trunk again (it listens first, as before).";
}
