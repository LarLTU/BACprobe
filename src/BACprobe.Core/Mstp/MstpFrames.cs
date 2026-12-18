namespace BACprobe.Core.Mstp;

/// <summary>
/// MS/TP frame types (ASHRAE 135 clause 9.3). 8-31 are reserved; 32 and up to 127 are the extended frames added in 135-2016, whose
/// data is COBS-encoded with a 32-bit CRC (32 and 33 carry BACnet, 34 IPv6); 128-255 are vendor-defined.
/// </summary>
public enum MstpFrameType : byte
{
    Token = 0,
    PollForMaster = 1,
    ReplyToPollForMaster = 2,
    TestRequest = 3,
    TestResponse = 4,
    BacnetDataExpectingReply = 5,
    BacnetDataNotExpectingReply = 6,
    ReplyPostponed = 7,
    ExtendedDataExpectingReply = 32,
    ExtendedDataNotExpectingReply = 33,
    Ipv6Encapsulation = 34,
}

/// <summary>One valid MS/TP frame as seen on the wire.</summary>
/// <param name="Timestamp">When the last byte of the frame arrived (stopwatch ticks, see <see cref="System.Diagnostics.Stopwatch"/>).</param>
/// <param name="WireBytes">Preamble, header, data and CRCs: what the frame occupied on the bus.</param>
/// <param name="Data">
/// The data field. For an extended frame (<see cref="IsExtended"/>) it is everything after the header exactly as sent:
/// COBS-encoded data and its encoded 32-bit CRC, not decoded.
/// </param>
public sealed record MstpFrame(long Timestamp, byte Type, byte Destination, byte Source, byte[] Data, int WireBytes)
{
    public const byte Broadcast = 255;

    public bool IsKnownType => Type <= (byte)MstpFrameType.ReplyPostponed;
    public bool IsVendorType => Type >= 128;

    /// <summary>A 135-2016 extended frame (types 32-127): COBS-encoded data with a 32-bit CRC, which BACprobe skips without decoding.</summary>
    public bool IsExtended => IsExtendedType(Type);

    public static bool IsExtendedType(byte type) => type is >= 32 and <= 127;

    /// <summary>The frame as it was on the wire, preamble to last byte (for the Wireshark export).</summary>
    public byte[] WireImage()
    {
        if (!IsExtended) return MstpCrc.Encode(Type, Destination, Source, Data);
        // An extended frame's Length field is two less than what follows the header, so older receivers that add their
        // 16-bit CRC to it skip exactly the right number of bytes.
        var length = Data.Length - 2;
        var header = new byte[] { Type, Destination, Source, (byte)(length >> 8), (byte)(length & 0xFF) };
        return [0x55, 0xFF, .. header, MstpCrc.HeaderCrc(header), .. Data];
    }
    public bool IsTokenOrPoll => Type is (byte)MstpFrameType.Token or (byte)MstpFrameType.PollForMaster;

    /// <summary>The frame type in words, for a tech: "Token", "Poll For Master", "BACnet data (expects reply)".</summary>
    public string TypeName => Type switch
    {
        (byte)MstpFrameType.Token => "Token",
        (byte)MstpFrameType.PollForMaster => "Poll For Master",
        (byte)MstpFrameType.ReplyToPollForMaster => "Reply To Poll For Master",
        (byte)MstpFrameType.TestRequest => "Test Request",
        (byte)MstpFrameType.TestResponse => "Test Response",
        (byte)MstpFrameType.BacnetDataExpectingReply => "BACnet data (expects reply)",
        (byte)MstpFrameType.BacnetDataNotExpectingReply => "BACnet data",
        (byte)MstpFrameType.ReplyPostponed => "Reply Postponed",
        (byte)MstpFrameType.ExtendedDataExpectingReply => "Extended BACnet data (expects reply)",
        (byte)MstpFrameType.ExtendedDataNotExpectingReply => "Extended BACnet data",
        (byte)MstpFrameType.Ipv6Encapsulation => "IPv6 over MS/TP",
        >= 32 and <= 127 => $"Extended frame type {Type}",
        >= 128 => $"Vendor frame {Type}",
        _ => $"Reserved type {Type}",
    };

    /// <summary>One line of plain English: "MAC 3 passes the token to MAC 4".</summary>
    public string Meaning
    {
        get
        {
            var to = Destination == Broadcast ? "everyone" : $"MAC {Destination}";
            return Type switch
            {
                (byte)MstpFrameType.Token => $"MAC {Source} passes the token to {to}",
                (byte)MstpFrameType.PollForMaster => $"MAC {Source} asks whether {to} is a master that wants the token",
                (byte)MstpFrameType.ReplyToPollForMaster => $"MAC {Source} answers {to}: yes, I am a master",
                (byte)MstpFrameType.TestRequest => $"MAC {Source} sends a link test to {to}",
                (byte)MstpFrameType.TestResponse => $"MAC {Source} answers the link test from {to}",
                (byte)MstpFrameType.BacnetDataExpectingReply => $"MAC {Source} sends {Data.Length} bytes of BACnet to {to} and wants an answer",
                (byte)MstpFrameType.BacnetDataNotExpectingReply => $"MAC {Source} sends {Data.Length} bytes of BACnet to {to}",
                (byte)MstpFrameType.ReplyPostponed => $"MAC {Source} tells {to}: I need longer to answer",
                >= 32 and <= 127 => $"MAC {Source} sends a {TypeName} frame to {to} ({Data.Length} bytes, encoded; not decoded)",
                _ => $"MAC {Source} sends a {TypeName} to {to}",
            };
        }
    }
}

public enum MstpErrorKind
{
    /// <summary>The header looked like a frame but its CRC did not match: noise, bad termination, wrong baud rate, or a collision.</summary>
    HeaderCrc,
    /// <summary>The header was fine but the data CRC did not match.</summary>
    DataCrc,
    /// <summary>The header claimed more data than any MS/TP frame carries.</summary>
    BadLength,
    /// <summary>The sender stopped part-way through a frame (the line went quiet, then a new frame began): T_frame_abort.</summary>
    Truncated,
}

public sealed record MstpError(long Timestamp, MstpErrorKind Kind);

/// <summary>The two checksums MS/TP uses (ASHRAE 135 Annex G). Pure, so they can be tested against the spec's own check values.</summary>
public static class MstpCrc
{
    public const byte HeaderResidual = 0x55;
    public const ushort DataResidual = 0xF0B8;

    public static byte Header(byte crc, byte data)
    {
        int c = crc ^ data;
        c = c ^ (c << 1) ^ (c << 2) ^ (c << 3) ^ (c << 4) ^ (c << 5) ^ (c << 6) ^ (c << 7);
        return (byte)((c & 0xFE) ^ ((c >> 8) & 1));
    }

    public static ushort Data(ushort crc, byte data)
    {
        var low = (crc & 0xFF) ^ data;
        return (ushort)((crc >> 8) ^ (low << 8) ^ (low << 3) ^ (low << 12) ^ (low >> 4) ^ (low & 0x0F) ^ ((low & 0x0F) << 7));
    }

    /// <summary>The CRC byte to send after the five header bytes (type, destination, source, length hi, length lo).</summary>
    public static byte HeaderCrc(ReadOnlySpan<byte> header)
    {
        byte crc = 0xFF;
        foreach (var b in header) crc = Header(crc, b);
        return (byte)~crc;
    }

    /// <summary>The two CRC bytes to send after the data: low byte first.</summary>
    public static (byte Low, byte High) DataCrc(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data) crc = Data(crc, b);
        crc = (ushort)~crc;
        return ((byte)(crc & 0xFF), (byte)(crc >> 8));
    }

    /// <summary>Build a complete frame (preamble to last CRC byte). Used by tests and the recorder's self-checks.</summary>
    public static byte[] Encode(byte type, byte destination, byte source, ReadOnlySpan<byte> data)
    {
        var header = new byte[] { type, destination, source, (byte)(data.Length >> 8), (byte)(data.Length & 0xFF) };
        var frame = new List<byte> { 0x55, 0xFF };
        frame.AddRange(header);
        frame.Add(HeaderCrc(header));
        if (data.Length > 0)
        {
            frame.AddRange(data.ToArray());
            var (lo, hi) = DataCrc(data);
            frame.Add(lo);
            frame.Add(hi);
        }
        return [.. frame];
    }
}

/// <summary>
/// Turns a stream of bytes from a passive listener into frames and errors. Feed it whatever the serial port returns;
/// it hunts for the 0x55 0xFF preamble, checks both CRCs, and after a bad frame rescans from the next byte so one
/// burst of noise costs one frame, not the rest of the capture.
/// </summary>
public sealed class MstpFrameParser
{
    /// <summary>The longest data field a frame may carry (clause 9.3: 501 bytes for MS/TP; some devices send up to 1497).</summary>
    public const int MaxData = 1497;

    /// <summary>
    /// The longest Length an extended frame may claim: 1497 bytes of data grow a little with COBS and the encoded 32-bit CRC.
    /// Generous on purpose (the header CRC already vouches for the length); the exact limit was not checked against the standard.
    /// </summary>
    public const int MaxExtendedData = 2047;

    private const int HeaderLength = 8; // 55 FF type dst src lenHi lenLo crc
    // One reusable buffer holding the bytes not yet consumed: no per-read copy, and the leftover is moved down once per Feed.
    private byte[] _buf = new byte[4096];
    private int _count;
    private readonly byte[] _header = new byte[5];
    private readonly long _abortTicks;
    private long _lastTimestamp;

    /// <param name="abortTicks">
    /// Silence, in timestamp ticks, after which a half-received frame may be abandoned (the standard's T_frame_abort). 0 never
    /// abandons one, for recordings, whose timestamps are made up. See <see cref="Feed"/>.
    /// </param>
    public MstpFrameParser(long abortTicks = 0) => _abortTicks = abortTicks;

    /// <summary>
    /// The silence that abandons a half-received frame: the standard's minimum T_frame_abort of 60 bit times, but at least 5 ms
    /// so a USB adapter delivering a frame in pieces is not mistaken for a sender that stopped.
    /// </summary>
    public static long AbortTicksFor(int baud, long ticksPerSecond) => Math.Max(60L * ticksPerSecond / baud, ticksPerSecond / 200);

    /// <summary>Bytes thrown away while hunting for a preamble: line noise or a sender that is not MS/TP at this baud rate.</summary>
    public long DiscardedBytes { get; private set; }

    /// <summary>
    /// 0xFF pad octets straight after a frame. The standard lets a sender add one (clause 9.3), so it is not noise and is not
    /// counted in <see cref="DiscardedBytes"/>.
    /// </summary>
    public long PadBytes { get; private set; }

    private bool _afterFrame; // the last bytes consumed ended a frame: one 0xFF next is a pad

    /// <summary>Add bytes and return the frames and errors they completed, in order.</summary>
    /// <remarks>
    /// A frame cut off part-way (the sender reset or lost the line) would otherwise swallow the frames after it as its data, and
    /// then all of them would be thrown away as one damaged frame. So when the line was quiet for longer than T_frame_abort and the
    /// new bytes begin with a valid frame header, the half frame is given up as <see cref="MstpErrorKind.Truncated"/>. Both are
    /// needed: a quiet gap alone can be the PC being slow to read, and the rest of a frame almost never starts with a valid header.
    /// </remarks>
    public IReadOnlyList<object> Feed(ReadOnlySpan<byte> bytes, long timestamp)
    {
        var found = new List<object>();
        if (_abortTicks > 0 && _count > 0 && timestamp - _lastTimestamp > _abortTicks && StartsWithValidHeader(bytes))
        {
            if (_count >= 2 && _buf[0] == 0x55 && _buf[1] == 0xFF) found.Add(new MstpError(_lastTimestamp, MstpErrorKind.Truncated));
            else DiscardedBytes += _count;
            _count = 0;
            _afterFrame = false;
        }
        _lastTimestamp = timestamp;

        if (_count + bytes.Length > _buf.Length) Array.Resize(ref _buf, Math.Max(_buf.Length * 2, _count + bytes.Length));
        bytes.CopyTo(_buf.AsSpan(_count));
        _count += bytes.Length;

        var pos = 0;

        while (true)
        {
            if (_afterFrame && pos < _count)
            {
                if (_buf[pos] == 0xFF) { pos++; PadBytes++; }
                _afterFrame = false;
            }

            // Find the preamble.
            var window = _buf.AsSpan(pos, _count - pos);
            var at = -1;
            for (var i = 0; i + 1 < window.Length; i++)
                if (window[i] == 0x55 && window[i + 1] == 0xFF) { at = i; break; }

            if (at < 0)
            {
                // Keep a trailing 0x55: its 0xFF may be in the next read.
                var keep = window.Length > 0 && window[^1] == 0x55 ? 1 : 0;
                DiscardedBytes += window.Length - keep;
                pos = _count - keep;
                break;
            }
            DiscardedBytes += at;
            pos += at;

            if (_count - pos < HeaderLength) break; // wait for the rest of the header

            Array.Copy(_buf, pos + 2, _header, 0, 5);
            if (MstpCrc.HeaderCrc(_header) != _buf[pos + 7])
            {
                found.Add(new MstpError(timestamp, MstpErrorKind.HeaderCrc));
                pos++; // rescan from the next byte
                continue;
            }

            var length = (_header[3] << 8) | _header[4];
            var extended = MstpFrame.IsExtendedType(_header[0]);
            if (length > (extended ? MaxExtendedData : MaxData))
            {
                found.Add(new MstpError(timestamp, MstpErrorKind.BadLength));
                pos++;
                continue;
            }

            var total = HeaderLength + (length == 0 ? 0 : length + 2);
            if (_count - pos < total) break; // wait for the data

            if (extended && length > 0)
            {
                // COBS-encoded with a 32-bit CRC: kept as sent, not checked (the header CRC vouches for the length).
                found.Add(new MstpFrame(timestamp, _header[0], _header[1], _header[2], _buf.AsSpan(pos + HeaderLength, length + 2).ToArray(), total));
                pos += total;
                _afterFrame = true;
                continue;
            }

            var data = length == 0 ? [] : _buf.AsSpan(pos + HeaderLength, length).ToArray();
            if (length > 0)
            {
                var (lo, hi) = MstpCrc.DataCrc(data);
                if (lo != _buf[pos + HeaderLength + length] || hi != _buf[pos + HeaderLength + length + 1])
                {
                    found.Add(new MstpError(timestamp, MstpErrorKind.DataCrc));
                    pos += total; // the header CRC vouches for the length, so skip the whole damaged frame
                    _afterFrame = true;
                    continue;
                }
            }

            found.Add(new MstpFrame(timestamp, _header[0], _header[1], _header[2], data, total));
            pos += total;
            _afterFrame = true;
        }

        if (pos > 0)
        {
            Buffer.BlockCopy(_buf, pos, _buf, 0, _count - pos);
            _count -= pos;
        }
        return found;
    }

    private static bool StartsWithValidHeader(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= HeaderLength && bytes[0] == 0x55 && bytes[1] == 0xFF && MstpCrc.HeaderCrc(bytes.Slice(2, 5)) == bytes[7];
}
