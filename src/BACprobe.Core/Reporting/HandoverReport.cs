using System.IO.BACnet;
using BACprobe.Core.Alarms;
using BACprobe.Core.Browsing;
using BACprobe.Core.Discovery;
using BACprobe.Core.Jobs;
using BACprobe.Core.Writing;

namespace BACprobe.Core.Reporting;

/// <summary>A device for the report: what it is, and its points if they were read (null with the reason if not).</summary>
public sealed record ReportDevice(DiscoveredDevice Device, string Name, IReadOnlyList<ObjectSummary>? Points, string? NotReadReason = null)
{
    public DeviceKey Key => DeviceKey.Of(Device);
}

/// <summary>Alarms as read at one moment (the Alarms window's last refresh).</summary>
public sealed record AlarmSnapshot(DateTimeOffset ReadAt, IReadOnlyList<DeviceAlarms> Devices);

/// <summary>
/// Everything a handover report is made from. A null list means "not known" (not read, or not kept in a job file), which the report
/// says in its "Not included" section; an empty list means "known, and there was nothing".
/// </summary>
public sealed record HandoverInput
{
    public required string JobName { get; init; }
    public string JobNotes { get; init; } = "";
    public required DateTimeOffset MadeAt { get; init; }
    public string AppVersion { get; init; } = "";

    /// <summary>Set when the report is made from a saved job (no connection): when it was saved.</summary>
    public DateTimeOffset? SavedJobAt { get; init; }

    /// <summary>How BACprobe was connected: the adapter, or the MS/TP port; null if not known.</summary>
    public string? Connection { get; init; }
    public string? Bbmd { get; init; }

    public required IReadOnlyList<ReportDevice> Devices { get; init; }

    /// <summary>The network check and device health findings; null if no check ran (or from a job, which does not keep them).</summary>
    public IReadOnlyList<NetworkFinding>? Findings { get; init; }

    public AlarmSnapshot? Alarms { get; init; }

    /// <summary>Writes made since BACprobe started (including blocked and refused ones).</summary>
    public IReadOnlyList<WriteLogEntry> SessionWrites { get; init; } = [];

    /// <summary>Writes already in the job file from earlier visits (not this session's).</summary>
    public IReadOnlyList<WriteLogEntry> EarlierWrites { get; init; } = [];

    /// <summary>What this session left in place (overrides, out of service, mutes, recipient entries); null when not known (a saved job).</summary>
    public IReadOnlyList<TrackedOverride>? LeftInPlace { get; init; }

    public IReadOnlyList<NoteEntry> Notes { get; init; } = [];

    public bool IsFromSavedJob => SavedJobAt is not null;

    /// <summary>The input for a report made from a saved job alone: no connection, so no network check, alarms or tracker.</summary>
    public static HandoverInput FromJob(JobSnapshot job, DateTimeOffset madeAt, string appVersion) => new()
    {
        JobName = job.Info.Name,
        JobNotes = job.Info.Notes,
        MadeAt = madeAt,
        AppVersion = appVersion,
        SavedJobAt = job.Info.SavedAt,
        Connection = job.Info.AdapterCidr is { Length: > 0 } cidr ? $"BACnet/IP on {cidr} (as saved in the job)" : null,
        Bbmd = job.Info.BbmdText,
        Devices = [.. job.Devices.Select(d => new ReportDevice(d.ToDiscovered(), d.Name,
            d.PointsRead ? [.. d.Objects.Select(o => o.ToSummary())] : null,
            d.PointsRead ? null : "points were not read when the job was saved"))],
        EarlierWrites = job.WriteLog,
        Notes = job.AllNotes,
    };
}

/// <summary>One override (or out of service, mute, recipient entry) this session left on a device.</summary>
public sealed record LeftRow(TrackedOverride Override, string? CurrentValue);

/// <summary>A point found overridden (priority 8 or higher) at a priority this session did not write.</summary>
public sealed record OthersOverrideRow(ReportDevice Device, ObjectSummary Point, IReadOnlyList<PrioritySlot> Slots);

/// <summary>A point with something to look at: fault, alarm, out of service, or overridden.</summary>
public sealed record ProblemRow(ReportDevice Device, ObjectSummary Point, string Problems, string Explanation);

/// <summary>A note with what it is about, in words.</summary>
public sealed record NoteRow(string About, string Text);

/// <summary>
/// A handover report: what was found, and what was changed, for the next tech or the customer. Built here (pure) from
/// <see cref="HandoverInput"/>, written out by <see cref="HandoverHtml"/>.
/// </summary>
public sealed class HandoverReport
{
    public required HandoverInput Input { get; init; }
    public required IReadOnlyList<LeftRow> LeftByThisSession { get; init; }
    public required IReadOnlyList<OthersOverrideRow> OverriddenByOthers { get; init; }
    public required IReadOnlyList<ProblemRow> Problems { get; init; }
    public required IReadOnlyList<ActiveEvent> ActiveAlarms { get; init; }
    public required IReadOnlyList<NoteRow> Notes { get; init; }

    /// <summary>What the report could not include, each with why and, where it helps, the next step.</summary>
    public required IReadOnlyList<string> NotIncluded { get; init; }

    public int DeviceCount => Input.Devices.Count;
    public int WriteCount => Input.SessionWrites.Count + Input.EarlierWrites.Count;

    public static HandoverReport Build(HandoverInput input)
    {
        var devices = input.Devices;
        var left = input.LeftInPlace ?? [];

        // This session's overrides, each with the point's value as just read (when its device is in the report).
        var leftRows = left.Select(o => new LeftRow(o, FindPoint(devices, DeviceKey.Of(o.Device), o.Point)?.FullValueText)).ToList();

        // Overridden at a priority this session did not write: someone else's command, or one from before this visit.
        var others = new List<OthersOverrideRow>();
        var problems = new List<ProblemRow>();
        foreach (var d in devices)
        {
            foreach (var p in d.Points ?? [])
            {
                if (p.Id.type == BacnetObjectTypes.OBJECT_DEVICE) continue;
                var notMine = p.PrioritySlots
                    .Where(s => s.Priority <= PriorityArrayInfo.OverrideCeiling && !left.Any(o => IsSame(o, d.Key, p.Id, s.Priority)))
                    .ToList();
                if (notMine.Count > 0) others.Add(new OthersOverrideRow(d, p, notMine));

                if (!p.HasProblem && !p.IsOverridden) continue;
                var what = new List<string>();
                if (p.HasProblem) what.Add(p.ProblemText);
                if (p.IsOverridden) what.Add($"Overridden: {p.OverrideText}");
                var why = new List<string>();
                if (p.HasProblem) why.Add(p.ProblemTooltip);
                if (p.IsOverridden) why.Add(p.OverrideTooltip);
                problems.Add(new ProblemRow(d, p, string.Join("; ", what), string.Join(Environment.NewLine, why)));
            }
        }

        var alarms = input.Alarms?.Devices.SelectMany(a => a.Events).ToList() ?? [];

        var notes = new List<NoteRow>();
        if (input.JobNotes.Trim().Length > 0) notes.Add(new NoteRow("The job", input.JobNotes.Trim()));
        foreach (var n in input.Notes.OrderBy(n => n.Device).ThenBy(n => n.Point is null ? -1 : (int)n.Point.Value.type).ThenBy(n => n.Point?.instance))
            notes.Add(new NoteRow(About(devices, n), n.Text));

        return new HandoverReport
        {
            Input = input,
            LeftByThisSession = leftRows,
            OverriddenByOthers = others,
            Problems = problems,
            ActiveAlarms = alarms,
            Notes = notes,
            NotIncluded = Gaps(input),
        };
    }

    private static bool IsSame(TrackedOverride o, DeviceKey device, BacnetObjectId point, int priority) =>
        o.Priority == priority && o.Point.Equals(point) && DeviceKey.Of(o.Device) == device;

    private static ObjectSummary? FindPoint(IReadOnlyList<ReportDevice> devices, DeviceKey key, BacnetObjectId id) =>
        devices.FirstOrDefault(d => d.Key == key)?.Points?.FirstOrDefault(p => p.Id.Equals(id));

    private static string About(IReadOnlyList<ReportDevice> devices, NoteEntry n)
    {
        var device = devices.FirstOrDefault(d => d.Device.InstanceId == n.Device);
        var deviceText = device is null ? $"device {n.Device}" : $"device {n.Device} \"{device.Name}\"";
        if (n.Point is not { } id) return "D" + deviceText[1..];
        var name = device?.Points?.FirstOrDefault(p => p.Id.Equals(id))?.Name;
        return $"{BacnetNames.ObjectLabel(id)}{(name is null ? "" : $" \"{name}\"")} on {deviceText}";
    }

    private static List<string> Gaps(HandoverInput input)
    {
        var gaps = new List<string>();
        if (input.IsFromSavedJob)
        {
            gaps.Add($"This report was made from a saved job, not a live connection: every value is as it was when the job was saved " +
                     $"({input.SavedJobAt!.Value.LocalDateTime:yyyy-MM-dd HH:mm}). Next step: connect, Scan, and make the report again for current values.");
            gaps.Add("Which overrides BACprobe itself left in place: a job file does not record it. Overridden points are listed as saved; " +
                     "the write log shows what was written.");
            gaps.Add("The network check and device health: job files do not keep them. Next step: connect and Scan, then make the report again.");
            gaps.Add("Alarms: job files do not keep them. Next step: connect, open Alarms..., then make the report again.");
        }
        else
        {
            if (input.Findings is null)
                gaps.Add("The network check and device health: no scan has run on this connection. Next step: Scan, then make the report again.");
            if (input.Alarms is null)
                gaps.Add("Alarms: they were not read on this connection. Next step: open Alarms... (it reads every device), then make the report again.");
        }
        if (input.Alarms is { } a)
            foreach (var d in a.Devices.Where(d => d.Error is not null))
                gaps.Add($"Alarms of device {d.Device.InstanceId} \"{d.Device.DisplayName}\": {d.Error}");
        foreach (var d in input.Devices.Where(d => d.Points is null))
            gaps.Add($"Points of device {d.Device.InstanceId} \"{d.Name}\": {d.NotReadReason ?? "not read"}. Its problem points and overrides are not in this report.");
        return gaps;
    }
}
