using System.Buffers.Binary;
using System.IO.BACnet;

namespace BACprobe.Core.Trends;

/// <summary>
/// Finds where one BACnetLogRecord ends by walking its tags, without understanding its value: [0] timestamp (constructed),
/// [1] log datum (constructed, one context-tagged choice inside), then an optional [2] status-flags bit string. Knowing the
/// length lets a record the library cannot decode be skipped, instead of losing the rest of the page. Pure.
/// </summary>
public static class LogRecordFraming
{
    /// <summary>Where the datum's value sits inside the record: its context tag number and the bytes of its contents.</summary>
    public readonly record struct Datum(int Tag, int Offset, int Length, BacnetStatusFlags? StatusFlags);

    private readonly record struct Tag(int Number, bool Context, bool Opening, bool Closing, int HeaderLength, int ValueLength)
    {
        public int Size => HeaderLength + ValueLength;
    }

    /// <summary>Length in bytes of the record at <paramref name="offset"/>, or -1 if the bytes there are not a whole log record.</summary>
    public static int Length(byte[] b, int offset, int end, out Datum datum)
    {
        datum = new(-1, 0, 0, null);
        var pos = offset;
        if (!TryRead(b, pos, end, out var t) || !t.Opening || t.Number != 0) return -1;
        pos = SkipConstructed(b, pos, end);
        if (pos < 0) return -1;

        if (!TryRead(b, pos, end, out t) || !t.Opening || t.Number != 1) return -1;
        var datumStart = pos + t.HeaderLength;
        var datumEnd = SkipConstructed(b, pos, end);
        if (datumEnd < 0) return -1;
        // Inside [1]: one context tag. A primitive one holds its value; a constructed one ([8] failure, [10] any) holds tags.
        var tag = -1;
        int valueOffset = datumStart, valueLength = 0;
        if (TryRead(b, datumStart, datumEnd, out var inner) && inner.Context && !inner.Closing)
        {
            tag = inner.Number;
            valueOffset = datumStart + inner.HeaderLength;
            valueLength = inner.Opening ? Math.Max(0, datumEnd - 1 - valueOffset - inner.HeaderLength) : inner.ValueLength;
        }
        pos = datumEnd;

        BacnetStatusFlags? flags = null;
        if (pos < end && TryRead(b, pos, end, out t) && t.Context && !t.Opening && !t.Closing && t.Number == 2)
        {
            if (t.ValueLength >= 2) flags = (BacnetStatusFlags)(ReverseBits(b[pos + t.HeaderLength + 1]) & 0x0F);
            pos += t.Size;
        }
        datum = new(tag, valueOffset - offset, valueLength, flags);
        return pos - offset;
    }

    // BACnet bit strings put bit 0 in the most significant bit of the first data byte.
    private static int ReverseBits(byte v)
    {
        var r = 0;
        for (var i = 0; i < 8; i++) if ((v & (1 << i)) != 0) r |= 0x80 >> i;
        return r;
    }

    /// <summary>From an opening tag at <paramref name="pos"/>, the position just past its matching closing tag; -1 if it never closes.</summary>
    private static int SkipConstructed(byte[] b, int pos, int end)
    {
        if (!TryRead(b, pos, end, out var open) || !open.Opening) return -1;
        var depth = 1;
        pos += open.HeaderLength;
        while (pos < end)
        {
            if (!TryRead(b, pos, end, out var t)) return -1;
            pos += t.Size;
            if (t.Opening) depth++;
            else if (t.Closing && --depth == 0) return t.Number == open.Number ? pos : -1;
        }
        return -1;
    }

    private static bool TryRead(byte[] b, int pos, int end, out Tag tag)
    {
        tag = default;
        if (pos >= end) return false;
        var first = b[pos];
        var number = first >> 4;
        var context = (first & 0x08) != 0;
        var lvt = first & 0x07;
        var header = 1;
        if (number == 0x0F)
        {
            if (pos + 1 >= end) return false;
            number = b[pos + 1];
            header = 2;
        }
        if (context && lvt == 6) { tag = new(number, true, true, false, header, 0); return true; }
        if (context && lvt == 7) { tag = new(number, true, false, true, header, 0); return true; }

        long length;
        if (!context && number == (int)BacnetApplicationTags.BACNET_APPLICATION_TAG_BOOLEAN) length = 0; // its value is in the tag itself
        else if (lvt < 5) length = lvt;
        else
        {
            if (pos + header >= end) return false;
            var ext = b[pos + header++];
            if (ext < 254) length = ext;
            else if (ext == 254)
            {
                if (pos + header + 2 > end) return false;
                length = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(pos + header, 2));
                header += 2;
            }
            else
            {
                if (pos + header + 4 > end) return false;
                length = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(pos + header, 4));
                header += 4;
            }
        }
        if (pos + header + length > end) return false;
        tag = new(number, context, false, false, header, (int)length);
        return true;
    }
}
