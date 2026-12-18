using System.IO.BACnet;
using System.IO.BACnet.Serialize;
using BACprobe.Core.Alarms;
using BACprobe.Core.Discovery;
using BACprobe.Core.Writing;

namespace BACprobe.Core.Tests;

/// <summary>
/// An acknowledgement must carry the event's time stamp exactly as the device sent it. These tests work on the bytes: what the device
/// sends is kept, and the AcknowledgeAlarm request carries it back unchanged.
/// </summary>
public class AlarmStampBytesTests
{
    private static readonly BacnetObjectId Ai1 = new(BacnetObjectTypes.OBJECT_ANALOG_INPUT, 1);
    private static readonly BacnetObjectId Msi1 = new(BacnetObjectTypes.OBJECT_MULTI_STATE_INPUT, 1);

    // Date-time 2022-10-05 14:02:11.37 with the day of the week unspecified (X'FF'): the library would send a computed weekday back.
    private static readonly byte[] WeekdayUnspecified = [0x2E, 0xA4, 0x7A, 0x0A, 0x05, 0xFF, 0xB4, 0x0E, 0x02, 0x0B, 0x25, 0x2F];

    // Date with the month unspecified: a DateTime cannot hold it, so the library would send 1/1/1 (X'FF FF FF FF' or 1901-01-01).
    private static readonly byte[] MonthUnspecified = [0x2E, 0xA4, 0x7A, 0xFF, 0x05, 0xFF, 0xB4, 0x08, 0x00, 0x00, 0x00, 0x2F];

    // Unspecified date, time of day 12:30:00.00: the library would re-encode the date as 1901-01-01.
    private static readonly byte[] DateUnspecified = [0x2E, 0xA4, 0xFF, 0xFF, 0xFF, 0xFF, 0xB4, 0x0C, 0x1E, 0x00, 0x00, 0x2F];

    // A wrong weekday from the device's own clock (2022-10-05 was a Wednesday = 3; it says Friday = 5).
    private static readonly byte[] WrongWeekday = [0x2E, 0xA4, 0x7A, 0x0A, 0x05, 0x05, 0xB4, 0x0E, 0x02, 0x0B, 0x00, 0x2F];

    private static readonly byte[] Sequence300 = [0x1A, 0x01, 0x2C];
    private static readonly byte[] TimeHourOnly = [0x0C, 0x0E, 0xFF, 0xFF, 0xFF];
    private static readonly byte[] Never = [0x2E, 0xA4, 0xFF, 0xFF, 0xFF, 0xFF, 0xB4, 0xFF, 0xFF, 0xFF, 0xFF, 0x2F];
    private static readonly byte[] Null = [0x00];

    public static TheoryData<byte[]> AllStamps => [WeekdayUnspecified, MonthUnspecified, DateUnspecified, WrongWeekday, Sequence300, TimeHourOnly, Never, Null];

    [Theory]
    [MemberData(nameof(AllStamps))]
    public void A_stamp_is_kept_as_the_bytes_the_device_sent(byte[] sent)
    {
        byte[] buffer = [.. sent, 0x99]; // whatever follows is not part of it
        Assert.True(EventWire.TryReadStamp(buffer, 0, buffer.Length, out var stamp, out var next));
        Assert.Equal(sent, stamp.Bytes);
        Assert.Equal(sent.Length, next);
    }

    [Fact]
    public void The_decoded_stamp_is_still_there_for_showing_it()
    {
        var b = WeekdayUnspecified;
        Assert.True(EventWire.TryReadStamp(b, 0, b.Length, out var stamp, out _));
        Assert.Equal(BacnetTimestampTags.TIME_STAMP_DATETIME, stamp.Decoded.Tag);
        Assert.Equal(new DateTime(2022, 10, 5, 14, 2, 11, 370), stamp.Decoded.Time); // hundredths included

        Assert.True(EventWire.TryReadStamp(Sequence300, 0, Sequence300.Length, out var seq, out _));
        Assert.Equal(300, seq.Decoded.Sequence);
        Assert.Equal("event #300", EventText.FormatStamp(seq.Decoded));

        Assert.True(EventWire.TryReadStamp(Never, 0, Never.Length, out var never, out _));
        Assert.True(EventText.IsNever(never.Decoded));
    }

    [Fact]
    public void Bytes_that_are_not_a_time_stamp_are_refused()
    {
        byte[][] bad =
        [
            [0x3C, 0, 0, 0, 1],                    // context tag 3: not one of the three choices
            [0x0B, 0x0E, 0x02, 0x0B],              // a time with only 3 octets
            [0x2E, 0xA4, 0x7A, 0x0A, 0x05, 0x03],  // date-time cut short
            [0x2E, 0xB4, 0x0E, 0x02, 0x0B, 0x00, 0xA4, 0x7A, 0x0A, 0x05, 0x03, 0x2F], // time before date
            [0x21, 0x05],                          // an application unsigned
        ];
        foreach (var b in bad) Assert.False(EventWire.TryReadStamp(b, 0, b.Length, out _, out _));
    }

    /// <summary>One GetEventInformation entry, the way a device writes it.</summary>
    private static byte[] Entry(BacnetObjectId id, byte state, byte ackedBits, params byte[][] stamps)
    {
        var b = new EncodeBuffer();
        ASN1.encode_context_object_id(b, 0, id.type, id.instance);
        ASN1.encode_context_enumerated(b, 1, state);
        byte[] acked = [0x2A, 0x05, ackedBits]; // [2] bit string, 3 bits used
        b.Add(acked, acked.Length);
        ASN1.encode_opening_tag(b, 3);
        foreach (var s in stamps) b.Add(s, s.Length);
        ASN1.encode_closing_tag(b, 3);
        ASN1.encode_context_enumerated(b, 4, 0);
        byte[] rest = [0x5A, 0x05, 0xE0, 0x6E, 0x21, 0x64, 0x21, 0x64, 0x21, 0xC8, 0x6F]; // [5] event enable, [6] priorities 100, 100, 200
        b.Add(rest, rest.Length);
        return b.buffer.AsSpan(0, b.offset).ToArray();
    }

    private static byte[] EventInformationAck(bool more, params byte[][] entries) =>
        [0x0E, .. entries.SelectMany(e => e), 0x0F, 0x19, (byte)(more ? 1 : 0)];

    [Fact]
    public void An_alarm_list_keeps_every_stamp_as_sent()
    {
        var ack = EventInformationAck(true,
            Entry(Ai1, 3, 0x60, WeekdayUnspecified, Never, Null), // high limit, to-alarm unacknowledged
            Entry(Msi1, 0, 0x40, MonthUnspecified, Never, DateUnspecified)); // back to normal, to-alarm and to-normal unacknowledged

        Assert.True(EventWire.TryDecodeEventInformation(ack, out var events, out var more));
        Assert.True(more);
        Assert.Equal(2, events.Count);
        Assert.Equal(Ai1, events[0].Point);
        Assert.Equal(BacnetEventStates.EVENT_STATE_HIGH_LIMIT, events[0].State);
        Assert.Equal([false, true, true], EventText.AckedFrom(events[0].Acked));
        Assert.Equal([100u, 100u, 200u], events[0].Priorities);
        Assert.Equal(BacnetNotifyTypes.NOTIFY_ALARM, events[0].NotifyType);
        Assert.Equal([WeekdayUnspecified, Never, Null], events[0].Stamps.Select(s => s.Bytes));
        Assert.Equal([MonthUnspecified, Never, DateUnspecified], events[1].Stamps.Select(s => s.Bytes));
    }

    [Fact]
    public void A_damaged_alarm_list_is_refused_rather_than_half_read()
    {
        var good = EventInformationAck(false, Entry(Ai1, 3, 0x60, WeekdayUnspecified, Never, Never));
        Assert.True(EventWire.TryDecodeEventInformation(good, out _, out var more));
        Assert.False(more);
        Assert.False(EventWire.TryDecodeEventInformation(good[..^3], out _, out _)); // no closing tag or moreEvents
        Assert.False(EventWire.TryDecodeEventInformation(good[1..], out _, out _));  // no opening tag
    }

    [Fact]
    public void The_property_read_of_the_stamps_is_kept_as_sent_too()
    {
        byte[] value = [0x3E, .. WrongWeekday, .. Sequence300, .. Never, 0x3F];
        Assert.True(EventWire.TryReadPropertyStamps(value, out var stamps));
        Assert.Equal([WrongWeekday, Sequence300, Never], stamps.Select(s => s.Bytes));

        byte[] withIndex = [0x29, 0x00, .. value]; // an array index [2] in front
        Assert.True(EventWire.TryReadPropertyStamps(withIndex, out stamps));
        Assert.Equal(3, stamps.Count);
    }

    [Theory]
    [MemberData(nameof(AllStamps))]
    public void The_acknowledgement_carries_the_stamp_back_byte_for_byte(byte[] sent)
    {
        var request = EventWire.AcknowledgeAlarmRequest(Ai1, BacnetEventStates.EVENT_STATE_HIGH_LIMIT, sent, "BACprobe (test)",
            new DateTime(2026, 12, 18, 9, 15, 30, 450));

        // [0] process id, [1] object, [2] state, then [3] opening, the stamp exactly, [3] closing.
        var pos = BacnetTags.SkipElement(request, 0, request.Length);
        pos = BacnetTags.SkipElement(request, pos, request.Length);
        pos = BacnetTags.SkipElement(request, pos, request.Length);
        Assert.Equal(0x3E, request[pos]);
        Assert.Equal(sent, request.AsSpan(pos + 1, sent.Length).ToArray());
        Assert.Equal(0x3F, request[pos + 1 + sent.Length]);

        // And the whole request is well formed: the library (as a device would) decodes every field. (It has no decoder for a Null
        // stamp, which is not a BACnetTimeStamp; the reader never passes one here, see A_null_stamp_is_acknowledged_as_never.)
        if (sent.SequenceEqual(Null)) return;
        Assert.True(Services.DecodeAlarmAcknowledge(request, 0, request.Length, out var processId, out var point, out var state, out var source,
            out _, out var ackStamp) > 0);
        Assert.Equal(EventWire.AckProcessId, processId);
        Assert.Equal(Ai1, point);
        Assert.Equal((uint)BacnetEventStates.EVENT_STATE_HIGH_LIMIT, state);
        Assert.Equal("BACprobe (test)", source);
        Assert.Equal(new DateTime(2026, 12, 18, 9, 15, 30, 450), ackStamp.Time);
    }

    [Fact]
    public void A_stamp_built_by_hand_is_encoded_and_never_left_empty()
    {
        Assert.Equal(Never, EventWire.EncodeStamp(EventText.Never));
        Assert.Equal(Never, EventWire.EncodeStamp(new BacnetGenericTime { Tag = BacnetTimestampTags.TIME_STAMP_NONE }));
        Assert.Equal(Never, EventWire.EncodeStamp(new BacnetGenericTime(new DateTime(1, 1, 1), BacnetTimestampTags.TIME_STAMP_DATETIME)));
        Assert.Equal(Sequence300, EventWire.EncodeStamp(new BacnetGenericTime(default, BacnetTimestampTags.TIME_STAMP_SEQUENCE, 300)));

        var target = new AckTarget(EventTransition.ToOffnormal, BacnetEventStates.EVENT_STATE_OFFNORMAL, EventText.Never);
        Assert.Equal(Never, target.WireStamp);
        Assert.Equal(WrongWeekday, (target with { StampBytes = WrongWeekday }).WireStamp);
    }

    [Fact]
    public async Task Reading_then_acknowledging_sends_the_devices_own_stamp_bytes()
    {
        var wire = new FakeTransport();
        var device = new DiscoveredDevice
        {
            InstanceId = 5001, Address = FakeTransport.Ip("10.0.0.1:47808"), MaxApdu = 1476,
            Segmentation = BacnetSegmentations.SEGMENTATION_BOTH, VendorId = 999,
        };
        // Two pages: the reader must follow "more events" with the last object it received.
        var page1 = EventInformationAck(true, Entry(Ai1, 3, 0x60, WeekdayUnspecified, Never, Never));
        var page2 = EventInformationAck(false, Entry(Msi1, 0, 0x40, MonthUnspecified, Never, DateUnspecified));
        var acks = new List<byte[]>();
        wire.OnSend = sent =>
        {
            if (sent.Pdu != BacnetPduTypes.PDU_TYPE_CONFIRMED_SERVICE_REQUEST) return;
            var data = sent.Apdu[sent.ServiceOffset..];
            byte[] reply = (BacnetConfirmedServices)sent.Service switch
            {
                BacnetConfirmedServices.SERVICE_CONFIRMED_GET_EVENT_INFORMATION => FakeTransport.ComplexAck(
                    BacnetConfirmedServices.SERVICE_CONFIRMED_GET_EVENT_INFORMATION, sent.InvokeId, data.Length == 0 ? page1 : page2),
                BacnetConfirmedServices.SERVICE_CONFIRMED_ACKNOWLEDGE_ALARM => Record(data, sent),
                _ => FakeTransport.Error(sent), // names and limits: not needed here
            };
            _ = Task.Run(() => wire.Deliver(reply, device.Address));
        };
        byte[] Record(byte[] data, FakeTransport.Sent sent)
        {
            lock (acks) acks.Add(data);
            return FakeTransport.SimpleAck(BacnetConfirmedServices.SERVICE_CONFIRMED_ACKNOWLEDGE_ALARM, sent.InvokeId);
        }

        using var client = new BacnetClient(wire, 500, 1);
        client.Start();
        var result = await new AlarmReader(client).ReadAsync(device);
        Assert.Null(result.Error);
        Assert.Equal(AlarmSource.EventInformation, result.Source);
        var msi = Assert.Single(result.Events, e => e.Point.Equals(Msi1));
        Assert.Single(result.Events, e => e.Point.Equals(Ai1));

        // The second request continued after the first page's last object.
        var requests = wire.Outbox.Where(s => s.Service == (byte)BacnetConfirmedServices.SERVICE_CONFIRMED_GET_EVENT_INFORMATION).ToList();
        Assert.Equal(2, requests.Count);
        Assert.Equal(EventWire.EventInformationRequest(Ai1), requests[1].Apdu[requests[1].ServiceOffset..]);

        var writer = new DeviceWriter(client, new WriteLog(), new OverrideTracker()) { ReadOnly = false };
        var outcome = await writer.AcknowledgeAsync(new AlarmAckRequest(msi, "AHU-1", "BACprobe (test)"));
        Assert.True(outcome.Success, outcome.Message);

        // Cleared alarm: two acknowledgements, each echoing its transition's bytes exactly.
        Assert.Equal(2, acks.Count);
        Assert.Equal(MonthUnspecified, StampIn(acks[0]));
        Assert.Equal(DateUnspecified, StampIn(acks[1]));

        static byte[] StampIn(byte[] request)
        {
            var pos = 0;
            for (var i = 0; i < 3; i++) pos = BacnetTags.SkipElement(request, pos, request.Length);
            var end = BacnetTags.SkipConstructed(request, pos, request.Length);
            return request[(pos + 1)..(end - 1)];
        }
    }

    [Fact]
    public async Task A_null_stamp_is_acknowledged_as_never()
    {
        // A device that sends Null for a transition's stamp gets the "never" stamp back, not the Null: an ack carrying [3] Null [3]
        // is not a BACnetTimeStamp and a strict device rejects it as malformed.
        var wire = new FakeTransport();
        var device = new DiscoveredDevice
        {
            InstanceId = 5001, Address = FakeTransport.Ip("10.0.0.1:47808"), MaxApdu = 1476,
            Segmentation = BacnetSegmentations.SEGMENTATION_BOTH, VendorId = 999,
        };
        var page = EventInformationAck(false, Entry(Ai1, 3, 0x60, Null, Never, Never));
        var acks = new List<byte[]>();
        wire.OnSend = sent =>
        {
            if (sent.Pdu != BacnetPduTypes.PDU_TYPE_CONFIRMED_SERVICE_REQUEST) return;
            var data = sent.Apdu[sent.ServiceOffset..];
            byte[] reply = (BacnetConfirmedServices)sent.Service switch
            {
                BacnetConfirmedServices.SERVICE_CONFIRMED_GET_EVENT_INFORMATION =>
                    FakeTransport.ComplexAck(BacnetConfirmedServices.SERVICE_CONFIRMED_GET_EVENT_INFORMATION, sent.InvokeId, page),
                BacnetConfirmedServices.SERVICE_CONFIRMED_ACKNOWLEDGE_ALARM => Record(data, sent),
                _ => FakeTransport.Error(sent),
            };
            _ = Task.Run(() => wire.Deliver(reply, device.Address));
        };
        byte[] Record(byte[] data, FakeTransport.Sent sent)
        {
            lock (acks) acks.Add(data);
            return FakeTransport.SimpleAck(BacnetConfirmedServices.SERVICE_CONFIRMED_ACKNOWLEDGE_ALARM, sent.InvokeId);
        }

        using var client = new BacnetClient(wire, 500, 1);
        client.Start();
        var result = await new AlarmReader(client).ReadAsync(device);
        var ai = Assert.Single(result.Events);
        var outcome = await new DeviceWriter(client, new WriteLog(), new OverrideTracker()) { ReadOnly = false }
            .AcknowledgeAsync(new AlarmAckRequest(ai, "AHU-1", "BACprobe (test)"));
        Assert.True(outcome.Success, outcome.Message);

        var request = Assert.Single(acks);
        var pos = 0;
        for (var i = 0; i < 3; i++) pos = BacnetTags.SkipElement(request, pos, request.Length);
        var end = BacnetTags.SkipConstructed(request, pos, request.Length);
        Assert.Equal(Never, request[(pos + 1)..(end - 1)]);
    }

    [Fact]
    public void A_null_with_contents_is_not_a_stamp()
    {
        Assert.True(EventWire.TryReadStamp([0x00], 0, 1, out var ok, out _));
        Assert.True(ok.IsNull);
        Assert.False(EventWire.TryReadStamp([0x01, 0x00], 0, 2, out _, out _)); // application Null with a length: malformed
    }

    [Fact]
    public void The_fallback_keeps_each_stamp_in_its_transitions_slot()
    {
        var alarm = new BacnetGenericTime(new DateTime(2026, 12, 18, 9, 0, 0), BacnetTimestampTags.TIME_STAMP_DATETIME);
        var normal = new BacnetGenericTime(new DateTime(2026, 12, 18, 9, 30, 0), BacnetTimestampTags.TIME_STAMP_DATETIME);
        // Raw read failed; the library decoded [to-alarm, Null, to-normal]: to-normal must stay third, not slide into to-fault.
        IList<BacnetValue> decoded =
        [
            new(BacnetApplicationTags.BACNET_APPLICATION_TAG_TIMESTAMP, alarm),
            new(BacnetApplicationTags.BACNET_APPLICATION_TAG_NULL, null),
            new(BacnetApplicationTags.BACNET_APPLICATION_TAG_TIMESTAMP, normal),
        ];
        var (times, bytes) = AlarmReader.ChooseStamps(null, decoded);
        Assert.Equal(alarm.Time, times[0].Time);
        Assert.True(EventText.IsNever(times[1]));
        Assert.Equal(normal.Time, times[2].Time);
        Assert.Null(bytes); // no bytes: the ack encodes the decoded stamps

        // Raw read worked: its bytes win, a Null among them is acked as never.
        Assert.True(EventWire.TryReadPropertyStamps([0x3E, .. WrongWeekday, .. Null, .. Sequence300, 0x3F], out var raw));
        (times, bytes) = AlarmReader.ChooseStamps(raw, decoded);
        Assert.NotNull(bytes);
        Assert.Equal(WrongWeekday, bytes[0]);
        Assert.Null(bytes[1]);
        Assert.Equal(Sequence300, bytes[2]);
    }
}
