using System.Globalization;
using System.IO.BACnet;
using System.IO.BACnet.Serialize;
using BACprobe.Core.Browsing;

namespace BACprobe.Core.Trends;

public enum TrendRecordKind
{
    /// <summary>A sampled value (real, binary, enumerated, integer).</summary>
    Value,
    /// <summary>The log's own state changed (started, stopped, buffer purged...).</summary>
    Status,
    /// <summary>The device could not read the source point when it logged.</summary>
    Error,
    /// <summary>The device's clock was changed.</summary>
    TimeChange,
    Other,
}

/// <summary>One entry in a trend log. <see cref="Time"/> is the device's own clock (BACnet logs carry no time zone).</summary>
/// <param name="Text">As shown on screen (numbers rounded for reading).</param>
public sealed record TrendRecord(DateTime Time, TrendRecordKind Kind, string Text, double? Number, string Flags)
{
    public bool IsValue => Kind == TrendRecordKind.Value;

    /// <summary>The value at the device's full precision, for exports; null when it is the same as <see cref="Text"/>.</summary>
    public string? FullText { get; init; }

    /// <summary><see cref="FullText"/> when there is one, otherwise <see cref="Text"/>.</summary>
    public string ExactText => FullText ?? Text;
}

/// <summary>What a trend log says about itself. Anything the device would not tell us is null.</summary>
public sealed record TrendLogInfo(
    string? Name,
    uint? RecordCount,
    uint? TotalRecordCount,
    uint? BufferSize,
    bool? Enabled,
    TimeSpan? LogInterval,
    string? Source,
    string? Units,
    bool? StopWhenFull)
{
    /// <summary>Records that have scrolled out of a full buffer and are gone for good.</summary>
    public uint? Overwritten => TotalRecordCount is { } t && RecordCount is { } c && t > c ? t - c : null;
}

/// <summary>What one ReadRange answer held.</summary>
/// <param name="Records">Every record that could be told apart, in order. One BACprobe cannot decode is kept as <see cref="TrendRecordKind.Other"/>
/// with its raw bytes, so the list never silently skips one.</param>
/// <param name="UnreadableBytes">Bytes at the end that could not even be split into records (damaged data): whatever records they held are lost.</param>
public sealed record TrendPage(IReadOnlyList<TrendRecord> Records, int UnreadableBytes)
{
    /// <summary>
    /// How far this page moves the read position (<paramref name="itemCount"/> is how many records the device said it sent), and how
    /// many of those records are lost. Bytes that could not be split into records hold at least one, so the position always moves
    /// past them: otherwise the next page would start on the same bad record again.
    /// </summary>
    public (uint Advance, int Lost) Account(uint itemCount)
    {
        var sent = Math.Max(itemCount, (uint)Records.Count);
        if (UnreadableBytes > 0 && sent == Records.Count) sent++;
        return (sent, (int)(sent - (uint)Records.Count));
    }
}

/// <summary>A trend log's history as read, with a count of what could not be shown.</summary>
/// <param name="Lost">Records the device sent that could not be decoded at all (missing from <see cref="Records"/>).</param>
public sealed record TrendHistory(IReadOnlyList<TrendRecord> Records, int Lost)
{
    /// <summary>Records listed, but holding a kind of value BACprobe cannot show (raw bytes in their text).</summary>
    public int NotShown => Records.Count(r => r.Kind == TrendRecordKind.Other);

    /// <summary>What went wrong while decoding, with likely cause and next step; null when every record decoded.</summary>
    public string? Problem
    {
        get
        {
            var parts = new List<string>();
            if (Lost > 0)
                parts.Add($"{Lost} record(s) could not be decoded and are missing from the list. " +
                          "Likely cause: the device sent damaged or vendor-specific log data. " +
                          "Next step: read the log again; if they stay missing, look at them with the device's own tool.");
            if (NotShown > 0)
                parts.Add($"{NotShown} record(s) hold a kind of value BACprobe cannot show; they are listed with their raw bytes. " +
                          "Likely cause: the log records something other than a number or on/off state. " +
                          "Next step: if you need those values, look at them with the device's own tool.");
            return parts.Count == 0 ? null : string.Join(" ", parts);
        }
    }
}

public static class TrendRecordDecoder
{
    private const int MaxRecordsPerAnswer = 100_000;
    private const int MaxRawBytesShown = 24;

    /// <summary>Turn the bytes of a ReadRange answer into records. Never throws on odd device data.</summary>
    public static IReadOnlyList<TrendRecord> Decode(byte[] range) => DecodePage(range).Records;

    /// <summary>
    /// Split a ReadRange answer into records by their tags (each record is [0] timestamp, [1] value, optional [2] status flags),
    /// then decode each one on its own. A record the library cannot decode (an "any value" record, a null, a vendor type) is kept
    /// as raw bytes and the rest of the page still decodes. Only bytes that cannot be split at all end the page, and are counted.
    /// </summary>
    public static TrendPage DecodePage(byte[] range)
    {
        if (range is null || range.Length == 0) return new([], 0);
        var result = new List<TrendRecord>();
        var offset = 0;
        while (offset < range.Length && result.Count < MaxRecordsPerAnswer)
        {
            var length = LogRecordFraming.Length(range, offset, range.Length, out var datum);
            if (length <= 0) return new(result, range.Length - offset);
            result.Add(DecodeOne(range, offset, length, datum));
            offset += length;
        }
        return new(result, 0);
    }

    private static TrendRecord DecodeOne(byte[] range, int offset, int length, LogRecordFraming.Datum datum)
    {
        // The library gets exactly this record's bytes, so a mistake in its decoding cannot spill into the next record.
        var one = range.AsSpan(offset, length).ToArray();
        try
        {
            var used = Services.DecodeLogRecord(one, 0, one.Length, 1, out var records);
            if (used == length && records is { Length: 1 }) return From(records[0]);
        }
        catch (Exception ex) when (ex is NotImplementedException or IndexOutOfRangeException or ArgumentException or InvalidCastException
                                       or NullReferenceException or OverflowException)
        {
            // TL_TYPE_ANY throws NotImplementedException in the library; anything else odd ends up here too
        }
        return Undecoded(one, datum);
    }

    /// <summary>A record the library could not decode: its time and flags if they can be read, and its value as raw bytes.</summary>
    private static TrendRecord Undecoded(byte[] one, LogRecordFraming.Datum datum)
    {
        var time = DateTime.MinValue;
        try
        {
            // [0] holds an application date (5 bytes) then an application time (5 bytes)
            if (ASN1.decode_application_date(one, 1, out var date) == 5 && ASN1.decode_application_time(one, 6, out var t) == 5)
                time = ASN1.combine_date_and_time(date, t);
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException) { /* no usable time */ }

        var flags = datum.StatusFlags is { } f ? FlagsText(f) : "";
        var raw = one.AsSpan(datum.Offset, datum.Length);
        var hex = raw.Length == 0 ? "none"
            : Convert.ToHexString(raw[..Math.Min(raw.Length, MaxRawBytesShown)]) + (raw.Length > MaxRawBytesShown ? "..." : "");
        var text = datum.Tag switch
        {
            (int)BacnetTrendLogValueType.TL_TYPE_NULL => "no value (the device logged a null)",
            (int)BacnetTrendLogValueType.TL_TYPE_ANY => $"not shown: a value of a type BACprobe cannot show (raw {hex})",
            _ => $"not shown: a record BACprobe could not decode (type {datum.Tag}, raw {hex})",
        };
        return new(time, TrendRecordKind.Other, text, null, flags);
    }

    /// <summary>Convert one library record into display form.</summary>
    public static TrendRecord From(BacnetLogRecord r)
    {
        var flags = FlagsText(r.statusFlags);
        switch (r.type)
        {
            case BacnetTrendLogValueType.TL_TYPE_REAL:
                var f = Convert.ToSingle(r.Value, CultureInfo.InvariantCulture);
                var full = NumberText.Full(f);
                return new(r.timestamp, TrendRecordKind.Value, NumberText.ForDisplay(full), f, flags) { FullText = full };
            case BacnetTrendLogValueType.TL_TYPE_BOOL:
                var on = r.Value is true or 1 or 1u;
                return new(r.timestamp, TrendRecordKind.Value, on ? "Active" : "Inactive", on ? 1 : 0, flags);
            case BacnetTrendLogValueType.TL_TYPE_ENUM or BacnetTrendLogValueType.TL_TYPE_UNSIGN or BacnetTrendLogValueType.TL_TYPE_SIGN:
                var n = Convert.ToDouble(r.Value, CultureInfo.InvariantCulture); // whole numbers: nothing to round
                return new(r.timestamp, TrendRecordKind.Value, n.ToString(CultureInfo.InvariantCulture), n, flags);
            case BacnetTrendLogValueType.TL_TYPE_STATUS:
                return new(r.timestamp, TrendRecordKind.Status, "log status changed", null, flags);
            case BacnetTrendLogValueType.TL_TYPE_ERROR:
                return new(r.timestamp, TrendRecordKind.Error, "the device could not read the point", null, flags);
            case BacnetTrendLogValueType.TL_TYPE_DELTA:
                return new(r.timestamp, TrendRecordKind.TimeChange, $"device clock changed by {Convert.ToString(r.Value, CultureInfo.InvariantCulture)} s", null, flags);
            case BacnetTrendLogValueType.TL_TYPE_NULL:
                return new(r.timestamp, TrendRecordKind.Other, "no value (the device logged a null)", null, flags);
            default:
                return new(r.timestamp, TrendRecordKind.Other, $"not shown: a {r.type} record (BACprobe cannot show this kind)", null, flags);
        }
    }

    public static string FlagsText(BacnetStatusFlags f)
    {
        var parts = new List<string>();
        if (f.HasFlag(BacnetStatusFlags.STATUS_FLAG_IN_ALARM)) parts.Add("in alarm");
        if (f.HasFlag(BacnetStatusFlags.STATUS_FLAG_FAULT)) parts.Add("fault");
        if (f.HasFlag(BacnetStatusFlags.STATUS_FLAG_OVERRIDDEN)) parts.Add("overridden");
        if (f.HasFlag(BacnetStatusFlags.STATUS_FLAG_OUT_OF_SERVICE)) parts.Add("out of service");
        return string.Join(", ", parts);
    }
}

/// <summary>A little arithmetic for the chart and the summary line.</summary>
public static class TrendStats
{
    public sealed record Summary(int Count, double Min, double Max, double Average, DateTime First, DateTime Last);

    /// <summary>Min, max and average of the numeric values; null if there are none. NaN and infinity (a device's "no reading")
    /// are left out: one of them would make every figure NaN.</summary>
    public static Summary? Summarize(IEnumerable<TrendRecord> records)
    {
        var vals = records.Where(r => r.IsValue && r.Number is { } n && double.IsFinite(n)).ToList();
        if (vals.Count == 0) return null;
        var nums = vals.Select(r => r.Number!.Value).ToList();
        return new Summary(vals.Count, nums.Min(), nums.Max(), nums.Average(), vals.Min(r => r.Time), vals.Max(r => r.Time));
    }

    /// <summary>
    /// Round-number gridline values between <paramref name="min"/> and <paramref name="max"/>
    /// (steps of 1, 2 or 5 times a power of ten), so axes read 70, 71, 72 rather than 70.36, 71.38.
    /// </summary>
    public static IReadOnlyList<double> NiceTicks(double min, double max, int target = 5)
    {
        if (!(max > min) || double.IsNaN(min) || double.IsNaN(max) || double.IsInfinity(min) || double.IsInfinity(max)) return [min];
        var rough = (max - min) / Math.Max(1, target - 1);
        var pow = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        var fraction = rough / pow;
        var step = (fraction < 1.5 ? 1 : fraction < 3 ? 2 : fraction < 7 ? 5 : 10) * pow; // the classic "nice number" thresholds

        var ticks = new List<double>();
        for (var t = Math.Ceiling(min / step) * step; t <= max + step * 1e-9 && ticks.Count < 50; t += step)
            ticks.Add(Math.Round(t, 10)); // no 70.00000000000001
        return ticks;
    }

    /// <summary>
    /// The stretches of a series a chart can draw: split at every value that is not a finite number. A REAL can be NaN or
    /// infinite (many controllers log NaN for a failed sensor); such a value is a gap in the line, never part of the scale.
    /// Runs keep their order; empty runs are dropped.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<(DateTime Time, double Value)>> Runs(IReadOnlyList<(DateTime Time, double Value)> points)
    {
        var runs = new List<IReadOnlyList<(DateTime, double)>>();
        var current = new List<(DateTime, double)>();
        foreach (var p in points)
        {
            if (double.IsFinite(p.Value))
            {
                current.Add(p);
                continue;
            }
            if (current.Count > 0) runs.Add(current);
            current = [];
        }
        if (current.Count > 0) runs.Add(current);
        return runs;
    }

    /// <summary>
    /// <see cref="Runs"/>, each reduced for drawing so that together they have about <paramref name="maxPoints"/> points
    /// (each run's share by its length, at least a few each, so a short stretch between two gaps still shows).
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<(DateTime Time, double Value)>> DrawableRuns(IReadOnlyList<(DateTime Time, double Value)> points, int maxPoints)
    {
        var runs = Runs(points);
        var total = runs.Sum(r => r.Count);
        return [.. runs.Select(r => Downsample(r, Math.Max(4, (int)((long)maxPoints * r.Count / Math.Max(1, total)))))];
    }

    /// <summary>
    /// Reduce to at most about <paramref name="maxPoints"/> points for drawing, keeping each bucket's lowest and highest
    /// value so a one-sample spike never disappears from the chart.
    /// </summary>
    public static IReadOnlyList<(DateTime Time, double Value)> Downsample(IReadOnlyList<(DateTime Time, double Value)> points, int maxPoints)
    {
        if (maxPoints < 4) maxPoints = 4;
        if (points.Count <= maxPoints) return points;

        var buckets = maxPoints / 2;
        var result = new List<(DateTime, double)>(maxPoints + 2) { points[0] };
        var size = (double)points.Count / buckets;
        for (var b = 0; b < buckets; b++)
        {
            var from = (int)(b * size);
            var to = Math.Min(points.Count, (int)((b + 1) * size));
            if (to <= from) continue;
            var lo = from;
            var hi = from;
            for (var i = from; i < to; i++)
            {
                if (points[i].Value < points[lo].Value) lo = i;
                if (points[i].Value > points[hi].Value) hi = i;
            }
            // keep time order inside the bucket
            foreach (var i in lo <= hi ? new[] { lo, hi } : new[] { hi, lo })
                if (result[^1].Item1 != points[i].Time || result[^1].Item2 != points[i].Value) result.Add(points[i]);
        }
        if (result[^1].Item1 != points[^1].Time) result.Add(points[^1]);
        return result;
    }
}
