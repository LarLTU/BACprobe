using System.IO.BACnet;
using System.IO.BACnet.Serialize;
using BACprobe.Core.Browsing;
using BACprobe.Core.Discovery;

namespace BACprobe.Core.Alarms;

/// <summary>
/// Reads the active and unacknowledged alarms of devices: GetEventInformation where the device supports it, otherwise the
/// points whose Status_Flags say in alarm or fault. Then reads each alarmed point's name, value and limits so the event can
/// be explained. Reads only.
/// </summary>
public sealed class AlarmReader(BacnetClient client, bool sharedMedium = false)
{
    // One device at a time on MS/TP: requests would only queue behind the single token and time out.
    private readonly int Parallel = DiscoveryService.ParallelismFor(sharedMedium);

    private static readonly BacnetPropertyIds[] EventProps =
        [BacnetPropertyIds.PROP_EVENT_STATE, BacnetPropertyIds.PROP_ACKED_TRANSITIONS, BacnetPropertyIds.PROP_EVENT_TIME_STAMPS];

    private static readonly BacnetPropertyIds[] LimitProps =
        [BacnetPropertyIds.PROP_HIGH_LIMIT, BacnetPropertyIds.PROP_LOW_LIMIT, BacnetPropertyIds.PROP_DEADBAND];

    /// <summary>Every device, a few at a time. Each result is reported as it arrives; the list comes back in device order.</summary>
    public async Task<IReadOnlyList<DeviceAlarms>> ReadAllAsync(IReadOnlyList<DiscoveredDevice> devices, IProgress<DeviceAlarms>? progress = null,
        CancellationToken ct = default)
    {
        using var gate = new SemaphoreSlim(Parallel);
        var tasks = devices.Select(async d =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var r = await ReadAsync(d, ct);
                progress?.Report(r);
                return r;
            }
            finally { gate.Release(); }
        }).ToList();
        return await Task.WhenAll(tasks);
    }

    /// <summary>
    /// One device's alarms. Never throws for a device problem: the result says what went wrong. Always reads fresh, never from a
    /// saved point list: a stale Status_Flags would hide an alarm that started since.
    /// </summary>
    public async Task<DeviceAlarms> ReadAsync(DiscoveredDevice device, CancellationToken ct = default)
    {
        List<ActiveEvent> events;
        AlarmSource source;
        try
        {
            var list = await ReadEventInformationAsync(device, ct);
            events = list.Select(e => FromEventInformation(device, e)).ToList();
            source = AlarmSource.EventInformation;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            if (BacnetFailure.IsTimeout(ex)) return new DeviceAlarms(device, [], null, "The device did not answer.", TimedOut: true);
            // Refused (or an answer that could not be decoded): look at the points instead.
            try
            {
                events = await FromStatusFlagsAsync(device, ct);
                source = AlarmSource.StatusFlags;
            }
            catch (Exception inner) when (!ct.IsCancellationRequested)
            {
                return BacnetFailure.IsTimeout(inner)
                    ? new DeviceAlarms(device, [], null, "The device stopped answering.", TimedOut: true)
                    : new DeviceAlarms(device, [], null, $"It refused the alarm list ({ex.Message}) and reading its points ({inner.Message}).");
            }
        }

        try { await DescribeAsync(device, events, ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { /* the events still stand without names and limits */ }
        return new DeviceAlarms(device, EventText.Sort(events), source);
    }

    /// <summary>The same events read again (after an acknowledgement), or none if the device no longer lists it.</summary>
    public async Task<ActiveEvent?> RereadAsync(ActiveEvent e, CancellationToken ct = default)
    {
        var r = await ReadAsync(e.Device, ct);
        if (r.TimedOut) throw new TimeoutException(r.Error);
        return r.Events.FirstOrDefault(x => x.Point.Equals(e.Point));
    }

    /// <summary>A device that keeps saying "more events" without moving on is not followed for ever.</summary>
    private const int MaxEventPages = 500;

    /// <summary>
    /// GetEventInformation, page by page (moreEvents), sent and decoded by BACprobe itself so each time stamp is kept as the device's
    /// bytes (<see cref="EventWire"/>). A refusal throws the device's own answer; an answer that cannot be decoded throws too, so the
    /// caller falls back to reading the points.
    /// </summary>
    private async Task<List<EventSummary>> ReadEventInformationAsync(DiscoveredDevice device, CancellationToken ct)
    {
        var all = new List<EventSummary>();
        BacnetObjectId? last = null;
        for (var page = 0; page < MaxEventPages; page++)
        {
            var answer = await RawConfirmedRequest.SendAsync(client, device.Address, BacnetConfirmedServices.SERVICE_CONFIRMED_GET_EVENT_INFORMATION,
                EventWire.EventInformationRequest(last), ct);
            if (!EventWire.TryDecodeEventInformation(answer, out var events, out var more))
                throw new InvalidDataException("The device's alarm list (GetEventInformation) could not be decoded.");
            all.AddRange(events);
            if (!more || events.Count == 0 || (last is { } l && events[^1].Point.Equals(l))) break;
            last = events[^1].Point;
        }
        return all;
    }

    private static ActiveEvent FromEventInformation(DiscoveredDevice device, EventSummary e) => new()
    {
        Device = device,
        Point = e.Point,
        State = e.State,
        Acked = EventText.AckedFrom(e.Acked),
        TimeStamps = ThreeStamps(e.Stamps),
        StampBytes = ThreeStampBytes(e.Stamps),
        NotifyType = e.NotifyType,
        Priorities = e.Priorities.Count > 0 ? e.Priorities : null,
        Source = AlarmSource.EventInformation,
    };

    /// <summary>Always three stamps; a missing one counts as "never happened" (all unspecified, as BACnet sends it).</summary>
    private static BacnetGenericTime[] ThreeStamps(IReadOnlyList<WireTimeStamp>? stamps) =>
        [.. Enumerable.Range(0, 3).Select(i => stamps is not null && i < stamps.Count ? stamps[i].Decoded : EventText.Never)];

    /// <summary>
    /// The device's bytes for each of the three stamps; null for one it did not send, and for a Null (not a BACnetTimeStamp, so
    /// echoing it would make the acknowledgement malformed: the "never" stamp is sent instead).
    /// </summary>
    private static byte[]?[]? ThreeStampBytes(IReadOnlyList<WireTimeStamp>? stamps) =>
        stamps is null ? null : [.. Enumerable.Range(0, 3).Select(i => i < stamps.Count && !stamps[i].IsNull ? stamps[i].Bytes : null)];

    /// <summary>The fallback: points that say they are in alarm or fault, with their event properties where the device has them.</summary>
    private async Task<List<ActiveEvent>> FromStatusFlagsAsync(DiscoveredDevice device, CancellationToken ct)
    {
        var browser = new DeviceBrowser(client, device);
        var ids = (await browser.ReadObjectListAsync(ct)).Where(id => BacnetNames.HasLivePresentValue(id.type)).ToList();
        var points = await browser.ReadSummariesAsync(ids, ct: ct);

        var events = new List<ActiveEvent>();
        foreach (var p in points.Where(p => p.IsInAlarm || p.IsFault))
        {
            var props = await ReadPropsAsync(device, p.Id, EventProps, ct);
            var state = props.TryGetValue(BacnetPropertyIds.PROP_EVENT_STATE, out var s) && s is [{ Value: IConvertible c }]
                && s[0].Tag == BacnetApplicationTags.BACNET_APPLICATION_TAG_ENUMERATED
                ? (BacnetEventStates)Convert.ToUInt32(c, System.Globalization.CultureInfo.InvariantCulture)
                : p.IsFault ? BacnetEventStates.EVENT_STATE_FAULT : BacnetEventStates.EVENT_STATE_OFFNORMAL;
            var acked = props.TryGetValue(BacnetPropertyIds.PROP_ACKED_TRANSITIONS, out var a) && a is [{ Value: BacnetBitString bits }]
                ? EventText.AckedFrom(bits)
                : [true, true, true]; // no event properties: nothing BACprobe can acknowledge
            // The stamps again as the device's own bytes, so an acknowledgement can echo them exactly; the decoded ones are the fallback.
            var stamps = props.ContainsKey(BacnetPropertyIds.PROP_EVENT_TIME_STAMPS) ? await ReadStampBytesAsync(device, p.Id, ct) : null;
            props.TryGetValue(BacnetPropertyIds.PROP_EVENT_TIME_STAMPS, out var decoded);
            var (times, bytes) = ChooseStamps(stamps, decoded);
            events.Add(new ActiveEvent
            {
                Device = device,
                Point = p.Id,
                State = state,
                Acked = acked,
                TimeStamps = times,
                StampBytes = bytes,
                Source = AlarmSource.StatusFlags,
            });
        }
        return events;
    }

    /// <summary>
    /// The three stamps of a point read in the fallback: the device's own bytes when the raw read worked (<paramref name="raw"/>), else
    /// what the library decoded, position for position (an element that is not a time stamp, such as a Null, counts as "never" and
    /// keeps its place, so the next transition's stamp does not slide into its slot). Without bytes the ack re-encodes the decoded stamp.
    /// </summary>
    public static (BacnetGenericTime[] Times, byte[]?[]? Bytes) ChooseStamps(IReadOnlyList<WireTimeStamp>? raw, IList<BacnetValue>? decoded)
    {
        if (raw is not null) return (ThreeStamps(raw), ThreeStampBytes(raw));
        return ([.. Enumerable.Range(0, 3).Select(i =>
            decoded is not null && i < decoded.Count && decoded[i].Value is BacnetGenericTime g ? g : EventText.Never)], null);
    }

    /// <summary>Event_Time_Stamps read without the library decoding it, so the bytes are the device's; null if that read fails (the decoded ones are used then).</summary>
    private async Task<List<WireTimeStamp>?> ReadStampBytesAsync(DiscoveredDevice device, BacnetObjectId id, CancellationToken ct)
    {
        try
        {
            var value = await client.RawEncodedDecodedPropertyConfirmedAsync(device.Address, id, BacnetPropertyIds.PROP_EVENT_TIME_STAMPS,
                BacnetConfirmedServices.SERVICE_CONFIRMED_READ_PROPERTY, cancellationToken: ct);
            return value is not null && EventWire.TryReadPropertyStamps(value, out var stamps) ? stamps : null;
        }
        // Any failure, a timeout included: the stamps were already read decoded, so an extra read must not cost the whole list.
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }
    }

    /// <summary>Name, value, status and (for limit alarms) the limits of each event's point.</summary>
    private async Task DescribeAsync(DiscoveredDevice device, List<ActiveEvent> events, CancellationToken ct)
    {
        if (events.Count == 0) return;
        var ids = events.Select(e => e.Point).Distinct().ToList();
        var known = (await new DeviceBrowser(client, device).ReadSummariesAsync(ids, ct: ct)).ToDictionary(s => s.Id);

        foreach (var e in events)
        {
            if (known.TryGetValue(e.Point, out var s))
            {
                e.Name = s.Name;
                e.ValueText = s.ValueText;
                e.Units = s.Units;
                e.StatusFlags = s.StatusFlags;
                e.Reliability = s.Reliability;
            }
            if (e.State is BacnetEventStates.EVENT_STATE_HIGH_LIMIT or BacnetEventStates.EVENT_STATE_LOW_LIMIT)
            {
                var limits = await ReadPropsAsync(device, e.Point, LimitProps, ct);
                e.HighLimit = Real(limits, BacnetPropertyIds.PROP_HIGH_LIMIT);
                e.LowLimit = Real(limits, BacnetPropertyIds.PROP_LOW_LIMIT);
                e.Deadband = Real(limits, BacnetPropertyIds.PROP_DEADBAND);
            }
        }
    }

    private static float? Real(Dictionary<BacnetPropertyIds, IList<BacnetValue>> props, BacnetPropertyIds p) =>
        props.TryGetValue(p, out var v) && v is [{ Value: float f }] ? f : null;

    /// <summary>
    /// A few properties of one object: ReadPropertyMultiple, else one at a time. Properties the object does not have are
    /// left out; a device that stops answering throws.
    /// </summary>
    private async Task<Dictionary<BacnetPropertyIds, IList<BacnetValue>>> ReadPropsAsync(DiscoveredDevice device, BacnetObjectId id,
        IReadOnlyList<BacnetPropertyIds> props, CancellationToken ct)
    {
        var result = new Dictionary<BacnetPropertyIds, IList<BacnetValue>>();
        static bool IsError(IList<BacnetValue>? v) => v is null || v.Count == 0 || v[0].Tag == BacnetApplicationTags.BACNET_APPLICATION_TAG_ERROR;
        try
        {
            var spec = new BacnetReadAccessSpecification(id, props.Select(p => new BacnetPropertyReference(p, ASN1.BACNET_ARRAY_ALL)).ToList());
            foreach (var r in await client.ReadPropertyMultipleAsync(device.Address, [spec], cancellationToken: ct))
                foreach (var pv in r.values)
                    if (!IsError(pv.value)) result[(BacnetPropertyIds)pv.property.propertyIdentifier] = pv.value;
            return result;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && !BacnetFailure.IsTimeout(ex)) { /* refused: one at a time */ }

        foreach (var p in props)
        {
            try
            {
                var v = await client.ReadPropertyAsync(device.Address, id, p, cancellationToken: ct);
                if (!IsError(v)) result[p] = v;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && !BacnetFailure.IsTimeout(ex)) { /* the object does not have it */ }
        }
        return result;
    }
}
