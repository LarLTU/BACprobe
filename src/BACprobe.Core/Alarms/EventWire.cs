using System.IO.BACnet;
using System.IO.BACnet.Serialize;

namespace BACprobe.Core.Alarms;

/// <summary>
/// One event time stamp exactly as the device sent it (<see cref="Bytes"/>: the whole BACnetTimeStamp CHOICE, tag included), and what
/// the library decoded from those bytes (for showing and sorting). An acknowledgement echoes <see cref="Bytes"/>, never a re-encoding.
/// </summary>
public sealed record WireTimeStamp(BacnetGenericTime Decoded, byte[] Bytes)
{
    /// <summary>The device sent an application Null instead of a time stamp (some do for a transition that never happened).</summary>
    public bool IsNull => Bytes is [0x00];
}

/// <summary>One entry of a GetEventInformation answer, with its time stamps kept as sent.</summary>
public sealed record EventSummary(BacnetObjectId Point, BacnetEventStates State, BacnetBitString Acked, IReadOnlyList<WireTimeStamp> Stamps,
    BacnetNotifyTypes NotifyType, IReadOnlyList<uint> Priorities);

/// <summary>
/// The bytes of alarm time stamps and acknowledgements, read and written by hand. Pure.
/// <para>
/// Why by hand: an AcknowledgeAlarm must carry the event's time stamp exactly as the device has it, and the library (BACnet 4.0.0)
/// decodes a date into a DateTime and re-encodes it, which changes the bytes. It recomputes the day of the week (a device that sends
/// X'FF' "unspecified", or a wrong weekday, gets a different octet back), and a date with an unspecified field (year X'FF', month X'FF',
/// odd/even months, last day of month) cannot be held in a DateTime at all: it decodes to 1/1/1 and goes back as X'FF FF FF FF', or as
/// 1901-01-01 when the time of day is set. Time-only stamps, sequence numbers, hundredths of a second and partially unspecified times
/// do survive the library's round trip; keeping the bytes covers all of them the same way.
/// </para>
/// </summary>
public static class EventWire
{
    /// <summary>The ack process identifier BACprobe sends (any value is allowed; this is what the library sent before).</summary>
    public const uint AckProcessId = 57;

    /// <summary>
    /// The BACnetTimeStamp CHOICE at <paramref name="pos"/>: time [0], sequence number [1] or date-time [2]. Some devices send an
    /// application Null for a transition that never happened; that is kept too (decoded as an empty stamp, <see cref="WireTimeStamp.IsNull"/>).
    /// </summary>
    public static bool TryReadStamp(byte[] b, int pos, int end, out WireTimeStamp stamp, out int next)
    {
        stamp = null!;
        next = -1;
        if (!BacnetTags.TryRead(b, pos, end, out var t) || t.Closing) return false;
        if (!t.Context)
        {
            // A Null has no contents: X'00' exactly. Anything longer is malformed, and the whole answer counts as undecodable.
            if (t.Number != (int)BacnetApplicationTags.BACNET_APPLICATION_TAG_NULL || t.Opening || t.ValueLength != 0) return false;
            next = pos + t.Size;
            stamp = new WireTimeStamp(new BacnetGenericTime { Tag = BacnetTimestampTags.TIME_STAMP_NONE }, b[pos..next]);
            return true;
        }
        var choiceOk = t.Number switch
        {
            0 => t.Primitive && t.ValueLength == 4,
            1 => t.Primitive && t.ValueLength is >= 1 and <= 4,
            2 => t.Opening,
            _ => false,
        };
        if (!choiceOk) return false;
        next = t.Opening ? BacnetTags.SkipConstructed(b, pos, end) : pos + t.Size;
        if (next < 0) return false;
        if (t.Number == 2 && !IsDateTime(b, pos + t.HeaderLength, next - 1)) return false;

        var bytes = b[pos..next];
        if (ASN1.bacapp_decode_timestamp(bytes, 0, out var decoded) != bytes.Length) return false;
        stamp = new WireTimeStamp(decoded, bytes);
        return true;
    }

    // [2] holds exactly an application Date (4 octets) then an application Time (4 octets).
    private static bool IsDateTime(byte[] b, int pos, int end) =>
        BacnetTags.TryRead(b, pos, end, out var d) && !d.Context && d.Number == (int)BacnetApplicationTags.BACNET_APPLICATION_TAG_DATE && d.ValueLength == 4
        && BacnetTags.TryRead(b, pos + d.Size, end, out var t) && !t.Context && t.Number == (int)BacnetApplicationTags.BACNET_APPLICATION_TAG_TIME
        && t.ValueLength == 4 && pos + d.Size + t.Size == end;

    /// <summary>The stamps between an opening tag at <paramref name="pos"/> and its closing tag (Event_Time_Stamps, eventTimeStamps [3]).</summary>
    public static bool TryReadStampList(byte[] b, int pos, int end, int tagNumber, out List<WireTimeStamp> stamps, out int next)
    {
        stamps = [];
        next = -1;
        if (!BacnetTags.TryRead(b, pos, end, out var open) || !open.Opening || open.Number != tagNumber) return false;
        pos += open.HeaderLength;
        while (true)
        {
            if (!BacnetTags.TryRead(b, pos, end, out var t)) return false;
            if (t.Closing)
            {
                if (t.Number != tagNumber) return false;
                next = pos + t.Size;
                return true;
            }
            if (!TryReadStamp(b, pos, end, out var stamp, out pos)) return false;
            stamps.Add(stamp);
        }
    }

    /// <summary>
    /// The value of a ReadProperty answer for Event_Time_Stamps, as the library's raw request hands it over (after the object and
    /// property identifiers): an optional array index [2], then [3] with the stamps.
    /// </summary>
    public static bool TryReadPropertyStamps(byte[] b, out List<WireTimeStamp> stamps)
    {
        stamps = [];
        var pos = 0;
        if (BacnetTags.TryRead(b, pos, b.Length, out var t) && t.Context && t.Primitive && t.Number == 2) pos += t.Size;
        return TryReadStampList(b, pos, b.Length, 3, out stamps, out _);
    }

    /// <summary>The GetEventInformation request: empty for the first page, else the last object received [0].</summary>
    public static byte[] EventInformationRequest(BacnetObjectId? lastReceived)
    {
        var buffer = new EncodeBuffer();
        if (lastReceived is { } last) ASN1.encode_context_object_id(buffer, 0, last.type, last.instance);
        return Bytes(buffer);
    }

    /// <summary>
    /// A GetEventInformation-ACK (the service data, after the APDU header): listOfEventSummaries [0], moreEvents [1].
    /// False if it is not one, so the caller can fall back to reading the points.
    /// </summary>
    public static bool TryDecodeEventInformation(byte[] b, out List<EventSummary> events, out bool moreEvents)
    {
        events = [];
        moreEvents = false;
        var end = b.Length;
        if (!BacnetTags.TryRead(b, 0, end, out var list) || !list.Opening || list.Number != 0) return false;
        var pos = list.HeaderLength;
        while (true)
        {
            if (!BacnetTags.TryRead(b, pos, end, out var t)) return false;
            if (t.Closing)
            {
                if (t.Number != 0) return false;
                pos += t.Size;
                break;
            }
            if (!TryDecodeSummary(b, ref pos, end, out var summary)) return false;
            events.Add(summary);
        }
        if (!Primitive(b, pos, end, 1, out var more, out var valuePos) || more.ValueLength != 1) return false;
        moreEvents = b[valuePos] != 0;
        return true;
    }

    private static bool TryDecodeSummary(byte[] b, ref int pos, int end, out EventSummary summary)
    {
        summary = null!;
        if (!Primitive(b, pos, end, 0, out var t, out var at) || t.ValueLength != 4) return false;
        ASN1.decode_object_id(b, at, out BacnetObjectTypes type, out uint instance);
        pos = at + t.ValueLength;

        if (!Primitive(b, pos, end, 1, out t, out at)) return false;
        ASN1.decode_unsigned(b, at, (uint)t.ValueLength, out uint state);
        pos = at + t.ValueLength;

        if (!Primitive(b, pos, end, 2, out t, out at)) return false;
        ASN1.decode_bitstring(b, at, (uint)t.ValueLength, out var acked);
        pos = at + t.ValueLength;

        if (!TryReadStampList(b, pos, end, 3, out var stamps, out pos)) return false;

        if (!Primitive(b, pos, end, 4, out t, out at)) return false;
        ASN1.decode_unsigned(b, at, (uint)t.ValueLength, out uint notify);
        pos = at + t.ValueLength;

        if (!Primitive(b, pos, end, 5, out t, out at)) return false; // eventEnable: not needed
        pos = at + t.ValueLength;

        if (!BacnetTags.TryRead(b, pos, end, out t) || !t.Opening || t.Number != 6) return false;
        pos += t.HeaderLength;
        var priorities = new List<uint>();
        while (BacnetTags.TryRead(b, pos, end, out t) && !t.Closing)
        {
            if (t.Context || t.Opening || t.Number != (int)BacnetApplicationTags.BACNET_APPLICATION_TAG_UNSIGNED_INT) return false;
            ASN1.decode_unsigned(b, pos + t.HeaderLength, (uint)t.ValueLength, out uint p);
            priorities.Add(p);
            pos += t.Size;
        }
        if (!t.Closing || t.Number != 6) return false;
        pos += t.Size;

        summary = new EventSummary(new BacnetObjectId(type, instance), (BacnetEventStates)state, acked, stamps, (BacnetNotifyTypes)notify, priorities);
        return true;
    }

    private static bool Primitive(byte[] b, int pos, int end, int number, out BacnetTags.Tag tag, out int valuePos)
    {
        valuePos = -1;
        if (!BacnetTags.TryRead(b, pos, end, out tag) || !tag.Context || !tag.Primitive || tag.Number != number) return false;
        valuePos = pos + tag.HeaderLength;
        return true;
    }

    /// <summary>
    /// A stamp for which BACprobe has no bytes from the device (built by hand), encoded by the library, except that the "never"
    /// stamp (all unspecified, or the library's empty stamp) is written as X'FF' date and time: the library writes nothing at all
    /// for a DATETIME of 1/1/1 without <c>PartialTime</c>, which would leave the request malformed.
    /// </summary>
    public static byte[] EncodeStamp(BacnetGenericTime stamp)
    {
        if (stamp.Tag == BacnetTimestampTags.TIME_STAMP_NONE
            || stamp is { Tag: BacnetTimestampTags.TIME_STAMP_DATETIME, PartialTime: null } && stamp.Time == new DateTime(1, 1, 1))
            stamp = EventText.Never;
        var buffer = new EncodeBuffer();
        ASN1.bacapp_encode_timestamp(buffer, stamp);
        return Bytes(buffer);
    }

    /// <summary>
    /// The AcknowledgeAlarm service data: process id [0], the point [1], the state acknowledged [2], the event's time stamp [3]
    /// (<paramref name="eventStamp"/>, copied byte for byte), who acknowledged it [4], and when [5].
    /// </summary>
    public static byte[] AcknowledgeAlarmRequest(BacnetObjectId point, BacnetEventStates stateAcked, byte[] eventStamp, string ackSource,
        DateTime ackTime)
    {
        var buffer = new EncodeBuffer();
        ASN1.encode_context_unsigned(buffer, 0, AckProcessId);
        ASN1.encode_context_object_id(buffer, 1, point.type, point.instance);
        ASN1.encode_context_enumerated(buffer, 2, (uint)stateAcked);
        ASN1.encode_opening_tag(buffer, 3);
        buffer.Add(eventStamp, eventStamp.Length);
        ASN1.encode_closing_tag(buffer, 3);
        ASN1.encode_context_character_string(buffer, 4, ackSource);
        ASN1.bacapp_encode_context_timestamp(buffer, 5, new BacnetGenericTime(ackTime, BacnetTimestampTags.TIME_STAMP_DATETIME));
        return Bytes(buffer);
    }

    private static byte[] Bytes(EncodeBuffer buffer) => buffer.buffer.AsSpan(0, buffer.offset).ToArray();
}
