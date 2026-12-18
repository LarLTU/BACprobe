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
/// <para>
/// It also removes the adapter's echo. Some RS-485 adapters keep their receiver on while transmitting, so every frame BACprobe
/// sends comes straight back. The library would take its own echoed token for "the next station took it", and its own echoed
/// Poll For Master or request for "an unexpected frame", dropping the token every time. Only exact copies of the frames just
/// written, arriving first and in order, are removed: the moment the incoming bytes differ, everything held back is passed on
/// untouched and nothing more is expected, so an adapter that does not echo loses nothing.
/// </para>
/// </summary>
public sealed class MstpSerialGuard(IBacnetSerialTransport inner, string portName) : IBacnetSerialTransport
{
    /// <summary>Reads that fail in a row before the port counts as gone (one can be a hiccup; an unplugged port fails every time).</summary>
    public const int FailuresInARow = 3;

    private volatile bool _closing;
    private string? _lostReason;
    private int _failures;

    // Echo removal. Read and Write are both called only from the library's MS/TP thread, so no lock is needed.
    // The frames written and not yet heard back, oldest first: the library can send a frame and the token before it reads again.
    private readonly Queue<byte[]> _echoes = new();
    private const int MaxEchoes = 8;       // an adapter that does not echo never sends them back: do not keep them for ever
    private int _echoMatched;              // how much of the oldest one has come back so far
    private readonly Queue<byte> _ready = new(); // bytes to hand the library
    private readonly byte[] _scratch = new byte[1024];

    /// <summary>Frames of BACprobe's own that came back from the adapter and were removed.</summary>
    public int EchoesRemoved { get; private set; }

    /// <summary>Raised once, on the library's MS/TP thread, the first time an echo is removed: this adapter echoes what it sends.</summary>
    public event Action? EchoNoticed;

    public const string EchoNote = "This adapter echoes what it sends; BACprobe removes the echo, so this is fine.";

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
            try { return _ready.Count + inner.BytesToRead; }
            catch (Exception ex) when (IsPortError(ex)) { return 0; }
        }
    }

    public void Open() => inner.Open();

    public int Read(byte[] buffer, int offset, int length, int timeoutMs)
    {
        ThrowIfLost();
        var deadline = Environment.TickCount64 + Math.Max(0, timeoutMs);
        while (true)
        {
            if (_ready.Count > 0)
            {
                var n = 0;
                while (n < length && _ready.Count > 0) buffer[offset + n++] = _ready.Dequeue();
                return n;
            }
            var rx = ReadPort(_scratch, 0, _scratch.Length, (int)Math.Max(0, deadline - Environment.TickCount64));
            if (rx == -BacnetMstpProtocolTransport.ETIMEDOUT)
            {
                if (_echoMatched > 0) { NotAnEcho(); continue; } // the rest never came: it was the start of someone else's frame
                return rx;
            }
            if (rx <= 0) return rx;
            for (var i = 0; i < rx; i++) Accept(_scratch[i]);
            if (_ready.Count == 0 && Environment.TickCount64 >= deadline) return -BacnetMstpProtocolTransport.ETIMEDOUT; // it was all our echo
        }
    }

    private void Accept(byte b)
    {
        if (_echoes.TryPeek(out var echo))
        {
            if (b == echo[_echoMatched])
            {
                if (++_echoMatched == echo.Length) // our own frame came back: drop it
                {
                    _echoes.Dequeue();
                    _echoMatched = 0;
                    if (++EchoesRemoved == 1) EchoNoticed?.Invoke();
                }
                return;
            }
            NotAnEcho();
        }
        _ready.Enqueue(b);
    }

    /// <summary>The bytes held back as a possible echo were not one: pass them on as received, and expect no more echoes.</summary>
    private void NotAnEcho()
    {
        if (_echoes.TryPeek(out var echo))
            for (var i = 0; i < _echoMatched; i++) _ready.Enqueue(echo[i]);
        _echoes.Clear();
        _echoMatched = 0;
    }

    private int ReadPort(byte[] buffer, int offset, int length, int timeoutMs)
    {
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
        if (_echoes.Count == MaxEchoes) NotAnEcho(); // none came back: this adapter does not echo
        _echoes.Enqueue(buffer.AsSpan(offset, length).ToArray());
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
