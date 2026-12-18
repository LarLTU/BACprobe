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

    private static int SkipConstructed(byte[] b, int pos, int end) => BacnetTags.SkipConstructed(b, pos, end);

    private static bool TryRead(byte[] b, int pos, int end, out BacnetTags.Tag tag) => BacnetTags.TryRead(b, pos, end, out tag);
}
