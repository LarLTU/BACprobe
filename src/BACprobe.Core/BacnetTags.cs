using System.Buffers.Binary;
using System.IO.BACnet;

namespace BACprobe.Core;

/// <summary>
/// Walks BACnet-encoded bytes tag by tag without understanding the values (ASHRAE 135 clause 20.2.1), so an element can be measured,
/// skipped or copied exactly as it was sent. Pure.
/// </summary>
public static class BacnetTags
{
    /// <summary>One tag: its number, class, whether it opens or closes a constructed element, and how long its header and contents are.</summary>
    public readonly record struct Tag(int Number, bool Context, bool Opening, bool Closing, int HeaderLength, int ValueLength)
    {
        public int Size => HeaderLength + ValueLength;
        public bool Primitive => !Opening && !Closing;
    }

    /// <summary>The tag at <paramref name="pos"/>, or false if the bytes up to <paramref name="end"/> do not hold a whole one.</summary>
    public static bool TryRead(byte[] b, int pos, int end, out Tag tag)
    {
        tag = default;
        if (pos < 0 || pos >= end || end > b.Length) return false;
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
        else if (lvt > 5) return false; // 6 and 7 are opening/closing for context tags only; on an application tag they are reserved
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

    /// <summary>From an opening tag at <paramref name="pos"/>, the position just past its matching closing tag; -1 if it never closes.</summary>
    public static int SkipConstructed(byte[] b, int pos, int end)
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

    /// <summary>The position just past the element at <paramref name="pos"/> (one primitive tag, or a whole constructed one); -1 if malformed.</summary>
    public static int SkipElement(byte[] b, int pos, int end)
    {
        if (!TryRead(b, pos, end, out var t) || t.Closing) return -1;
        return t.Opening ? SkipConstructed(b, pos, end) : pos + t.Size;
    }
}
