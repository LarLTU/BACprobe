using BACprobe.Core.Accessibility;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using BACprobe.Core.Alarms;
using BACprobe.Core.Bbmd;
using BACprobe.Core.Browsing;
using BACprobe.Core.Discovery;
using BACprobe.Core.Display;
using BACprobe.Core.Export;
using BACprobe.Core.Jobs;
using BACprobe.Core.Learning;
using BACprobe.Core.Live;
using BACprobe.Core.Networking;
using BACprobe.Core.Writing;
using System.IO.BACnet;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BACprobe.App;

public sealed class AdapterChoice(AdapterInfo info)
{
    public AdapterInfo Info { get; } = info;
    public string Display => $"{Info.Address}  -  {Info.Name} ({Info.Cidr}){(Info.IsUp ? "" : " [down]")}{(Info.IsVirtual ? " [virtual]" : "")}";

    /// <summary>What screen readers and the adapter box's type-ahead see for this row.</summary>
    public override string ToString() => Display;
}

public sealed class PreflightRow(PreflightResult r)
{
    public string Icon { get; } = r.Severity switch { PreflightSeverity.Pass => "✔", PreflightSeverity.Warning => "⚠", _ => "✖" };
    public string Check { get; } = r.Check;
    public string Message { get; } = r.Message;
    public string? Help { get; } = r.LikelyCause is null ? null : $"Likely cause: {r.LikelyCause}\nNext step: {r.NextStep}";
    public bool HasHelp => Help is not null;
    public PreflightSeverity Severity { get; } = r.Severity;

    /// <summary>What screen readers say for the line: "Warning: Firewall. ..." (the list shows the result as an icon and a colour).</summary>
    public override string ToString() => AccessibleText.Preflight(r);
}

/// <summary>One line of the network check: what is wrong, why it is probably wrong, and what to do.</summary>
public sealed class FindingRow(NetworkFinding f)
{
    public string Icon { get; } = f.Severity switch { FindingSeverity.Problem => "✖", FindingSeverity.Warning => "⚠", _ => "ℹ" };
    public FindingSeverity Severity { get; } = f.Severity;
    public string Title { get; } = f.Title;
    public string Detail { get; } = f.Detail;
    public string Help { get; } = $"Likely cause: {f.LikelyCause}{Environment.NewLine}Next step: {f.NextStep}";
    private readonly Lesson? _lesson = Lessons.ForFinding(f);
    public string? LessonId => _lesson?.Id;
    public string LessonText => _lesson is null ? "" : $"Learn more: {_lesson.Title}";
    public Visibility LessonVisibility => _lesson is null ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>What screen readers say for the finding: "Warning: Duplicate device number 1001. (first sentence of the detail)".</summary>
    public override string ToString() => AccessibleText.Finding(f);
}

public sealed class DeviceRow(DiscoveredDevice d) : ObservableObject
{
    public DiscoveredDevice Device => d;
    public uint Instance => d.InstanceId;
    public string Address => d.AddressText;
    public string Vendor => d.VendorName ?? $"vendor {d.VendorId}";
    public string Model => d.ModelName ?? "-";
    public string Firmware => d.FirmwareRevision ?? "-";
    public string Name => d.ObjectName ?? "-";
    public string DisplayName => d.DisplayName;
    public string ExportName => d.ExportName;
    /// <summary>"1001 - AHU-1", for pickers.</summary>
    public string Label => $"{d.InstanceId} - {d.ObjectName ?? "unnamed"}";
    public string Response => d.ResponseTime is { } r ? $"{r.TotalMilliseconds:0} ms" : "-";
    public string Segmentation => d.Segmentation switch
    {
        BacnetSegmentations.SEGMENTATION_BOTH => "both",
        BacnetSegmentations.SEGMENTATION_TRANSMIT => "send only",
        BacnetSegmentations.SEGMENTATION_RECEIVE => "receive only",
        _ => "none",
    };
    public string MaxApdu => d.MaxApdu.ToString();
    public string Clock => d.ClockSkew is { } s ? (s.Duration() < DeviceHealth.ClockSkewLimit ? "ok" : DeviceHealth.ShortSkew(s)) : "-";

    /// <summary>The group the device list shows it under: this subnet first, then each routed network.</summary>
    public string NetworkLabel => d.Network == 0 ? "This network" : $"Network {d.Network}";
    public int NetworkSort => d.Network;

    /// <summary>Hover text in the device list, which only has room for the number and name.</summary>
    public string Tooltip => $"{Address}{Environment.NewLine}{Vendor}  {Model}  {Firmware}";

    /// <summary>What screen readers say for the row: "Device 1001, AHU-1, 192.168.1.20, Acme". <see cref="Refresh"/> raises its change too.</summary>
    public string AccessibleName => AccessibleText.Device(d);

    public override string ToString() => AccessibleName;

    /// <summary>The device's details were read: show them.</summary>
    public void Refresh() => OnPropertyChanged(string.Empty);
}

/// <summary>One entry in the state dropdown ("On (Active)", "Standby (3)"): what the tech sees, and the text the write parser understands.</summary>
public sealed record StateChoice(string Label, string Text)
{
    public override string ToString() => Label; // what screen readers say for the choice
}

/// <summary>An occupied priority slot this session did not write, offered under "Release another priority": "16 (Default (lowest)) = 72.0".</summary>
public sealed record PrioritySlotChoice(int Priority, string Label)
{
    public override string ToString() => Label; // what screen readers say for the choice
}

/// <summary>
/// One line of the priority panel, with which release it offers: "Release mine" for a slot this session wrote (also in read-only mode:
/// giving control back is cleanup), "Release..." for someone else's slot (only when writing is allowed). Both go through the same
/// confirmations as the override form.
/// </summary>
public sealed record PriorityLineRow(PriorityPanelLine Line, bool CanReleaseMine, bool CanReleaseOther)
{
    public int Priority => Line.First;
    public string NumberText => Line.NumberText;
    public string NameText => Line.NameText;
    public string ValueText => Line.ValueText;
    public bool IsEmptyRun => Line.IsEmptyRun;
    public bool InControl => Line.Slot?.InControl == true;
    public bool IsMine => Line.Slot?.IsMine == true;
    /// <summary>An occupied life-safety slot (1, 2, 5, 6): marked, since the write picker normally hides these.</summary>
    public bool IsLifeSafety => Line.Slot is { IsOccupied: true, IsLifeSafety: true };
    public string Description => Line.Description;

    /// <summary>What a screen reader says for the line (the items control reads its items' text).</summary>
    public override string ToString() => Description;
}

public sealed class ObjectRow(ObjectSummary s) : ObservableObject
{
    private ObjectSummary _s = s;
    // A snapshot, not read through _s: live updates change the summary in place, so this is how a refresh knows what changed.
    private PointFlags _flags = PointFlags.Of(s);
    public ObjectSummary Summary => _s;
    public string Id => $"{BacnetNames.ObjectTypeShort(_s.Id.type)} {_s.Id.instance}";
    public string Type => _s.TypeName;
    public string Name => _s.Name ?? "-";
    public string Value => _s.ValueText;
    public string Description => _s.Description ?? "";
    public bool IsOverridden => _flags.IsOverridden;
    public string Override => _s.OverrideText;
    public string OverrideTooltip => _s.OverrideTooltip;
    public bool HasProblem => _flags.HasProblem;
    /// <summary>"Fault: open loop", "In alarm", "Out of service"; empty for a healthy point.</summary>
    public string Status => _s.ProblemText;
    /// <summary>Each problem with its likely cause and next step.</summary>
    public string StatusTooltip => _s.ProblemTooltip;
    /// <summary>The colour of <see cref="Status"/>: the worst problem's (fault red, alarm amber, out of service magenta).</summary>
    public Meaning StatusMeaning => Meanings.ForProblem(_s.WorstProblem);

    /// <summary>
    /// What screen readers say for the row: "AV 3, Zone Setpoint, 72.5 °F, overridden at priority 8 (Manual Operator), in alarm".
    /// Built when asked, so it always has the live value; <see cref="Refresh"/> raises its change with every other property.
    /// </summary>
    public string AccessibleName => AccessibleText.Point(_s);

    public override string ToString() => AccessibleName;

    private bool _recentlyChanged;

    /// <summary>True for a moment after a live refresh changed this point, so the eye can find it.</summary>
    public bool RecentlyChanged
    {
        get => _recentlyChanged;
        private set => SetProperty(ref _recentlyChanged, value);
    }

    public void MarkChanged() => _ = FlashAsync();

    private async Task FlashAsync()
    {
        RecentlyChanged = true;
        await Task.Delay(1500);
        RecentlyChanged = false;
    }

    /// <summary>
    /// Swap in freshly read values (after a write, or a live update) without losing the grid selection. Returns true when the
    /// point's problem or override state changed: only then can the Show filter or the footer counts change.
    /// </summary>
    public bool Refresh(ObjectSummary fresh)
    {
        _s = fresh;
        var before = _flags;
        _flags = PointFlags.Of(fresh);
        OnPropertyChanged(string.Empty);
        if (before == _flags) return false;
        // Named too, for the object list's live filtering (see MainViewModel.OnSelectedPointFilterChanged).
        OnPropertyChanged(nameof(HasProblem));
        OnPropertyChanged(nameof(IsOverridden));
        return true;
    }
}

/// <summary>One choice in the object list's Show filter; a null test means every point.</summary>
public sealed record PointFilterChoice(string Label, Func<ObjectSummary, bool>? Test)
{
    public override string ToString() => Label; // what screen readers say for the choice
}

/// <summary>What the user chose when asked about overrides they are about to walk away from.</summary>
public enum OverrideChoice { Release, Leave, GoBack }

/// <summary>One recent job file, as the File menu, the Job drop-down and the start page show it.</summary>
public sealed class RecentJobRow(string path, int index)
{
    public string Path { get; } = path;
    public string Name { get; } = RecentJobs.DisplayName(path);

    /// <summary>The folder's end (the part that tells jobs apart), short enough for the drop-down and the start page.</summary>
    public string Folder { get; } = RecentJobs.ShortFolder(path, 26);

    /// <summary>The menu has more room on the right.</summary>
    public string MenuFolder { get; } = RecentJobs.ShortFolder(path, 44);

    /// <summary>The menu's header: a number to press (1-9, then 0), and underscores in the name doubled so they are not access keys.</summary>
    public string MenuHeader { get; } = (index < 9 ? $"_{index + 1}" : index == 9 ? "1_0" : $"{index + 1}") + "  " + RecentJobs.DisplayName(path).Replace("_", "__");

    public override string ToString() => Name;
}
