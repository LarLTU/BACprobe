using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using BACprobe.Core.Alarms;
using BACprobe.Core.Bbmd;
using BACprobe.Core.Browsing;
using BACprobe.Core.Discovery;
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

// Everything that changes a device: overrides, Out of service, settings, device actions, and what is left in place when leaving.
public sealed partial class MainViewModel
{
    [ObservableProperty] private StateChoice? _selectedStateChoice;

    partial void OnSelectedStateChoiceChanged(StateChoice? value)
    {
        if (value is not null) WriteValueText = value.Text;
    }
    [ObservableProperty] private string _overrideSummary = "No overrides or problems.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(WriteSelectedCommand), nameof(ReleaseSelectedCommand), nameof(ReleaseOtherCommand))]
    [NotifyPropertyChangedFor(nameof(ShowOverridePanel), nameof(ShowReadOnlyHint), nameof(ShowReadOnlyRelease), nameof(ReadOnlyReleaseText),
        nameof(ShowReleaseOther))]
    private bool _canWriteSelected;

    /// <summary>
    /// Read-only mode: browsing and reading only. The override panel is hidden and new writes are refused, but giving control
    /// back still works (as in <see cref="DeviceWriter.ReadOnly"/>): releasing this session's override and putting a point back in service.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOverridePanel), nameof(ShowReadOnlyHint), nameof(ShowReadOnlyRelease), nameof(WindowTitle),
        nameof(ShowPropertyEditor), nameof(ShowDeviceActions), nameof(ShowReleaseOther))]
    [NotifyCanExecuteChangedFor(nameof(WriteSelectedCommand), nameof(ReleaseSelectedCommand), nameof(ReleaseOtherCommand))]
    private bool _readOnlyMode = AppSettings.Current.ReadOnly;

    public bool ShowOverridePanel => CanWriteSelected && !ReadOnlyMode;

    /// <summary>A writable point while read-only is on: say why the override controls are not there.</summary>
    public bool ShowReadOnlyHint => CanWriteSelected && ReadOnlyMode;

    /// <summary>
    /// This session's overrides on the selected point (Present_Value priorities only, not Out_Of_Service or mutes). Matched on the
    /// device's address as well as its number: when two devices answer with one number, a rescan may list the other one, and
    /// "Release my override" must not write to a controller this session never overrode.
    /// </summary>
    private IReadOnlyList<TrackedOverride> MyOverridesOnSelected =>
        SelectedDevice is { } d && SelectedObject is { } o
            ? _overrides.Active.Where(t => t.Priority is >= 1 and <= 16 && DeviceKey.Of(t.Device) == DeviceKey.Of(d.Device) && t.Point.Equals(o.Summary.Id)).ToList()
            : [];

    /// <summary>Read-only is on, but this session left an override on the selected point: still offer to release it.</summary>
    public bool ShowReadOnlyRelease => CanWriteSelected && ReadOnlyMode && MyOverridesOnSelected.Count > 0;

    public string ReadOnlyReleaseText => MyOverridesOnSelected is [var first, ..]
        ? $"You overrode this point at priority {first.Priority} earlier in this session. Read-only is on, but you can still give control back."
        : "";

    /// <summary>Release my override: only for a point this session overrode, and always at the priority it wrote, never the picker's.</summary>
    private bool CanRelease => CanWriteSelected && MyOverridesOnSelected.Count > 0;

    public string ReleaseMineText => MyOverridesOnSelected is [var mine, ..] ? $"Release my override (P{mine.Priority})" : "Release my override";

    // Release another priority: the occupied slots of the selected point that this session did not write (someone else's commands).
    public ObservableCollection<PrioritySlotChoice> OtherSlots { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReleaseOtherCommand))]
    private PrioritySlotChoice? _selectedOtherSlot;

    public bool ShowReleaseOther => ShowOverridePanel && OtherSlots.Count > 0;

    private bool CanReleaseOther => ShowOverridePanel && SelectedOtherSlot is not null;

    // The priority panel: all 16 slots of the selected point at a glance, each with the release it allows (same paths as the form).
    public ObservableCollection<PriorityLineRow> PriorityLines { get; } = [];
    [ObservableProperty] private bool _showPriorityPanel;
    [ObservableProperty] private string _prioritySummary = "";
    [ObservableProperty] private string _priorityReleasedText = "";

    /// <summary>List every slot instead of folding empty runs ("9-15 empty") into one line.</summary>
    [ObservableProperty] private bool _showAllPrioritySlots;

    partial void OnShowAllPrioritySlotsChanged(bool value) => RebuildPriorityPanel();
    partial void OnCanWriteSelectedChanged(bool value) => RebuildPriorityPanel();

    /// <summary>
    /// Rebuild the panel from the selected point's summary (kept current by live values), this session's tracked overrides and the
    /// Relinquish Default from the properties panel. Hidden for points that cannot have a priority array, and for ones whose properties
    /// came back without one (not commandable).
    /// </summary>
    private void RebuildPriorityPanel()
    {
        var o = SelectedObject?.Summary;
        var noArray = Properties.Count > 0 && !CanWriteSelected;
        ShowPriorityPanel = o is not null && PriorityArrayInfo.MayHavePriorityArray(o.Id.type) && !noArray;
        if (!ShowPriorityPanel || o is null)
        {
            PriorityLines.Clear();
            return;
        }

        var mine = MyOverridesOnSelected.Select(t => t.Priority).ToList();
        var known = o.PriorityArrayRead || o.PrioritySlots.Count > 0; // a saved job keeps "read" too (empty list vs not read)
        var panel = PriorityPanel.Build(o, mine, known, RelinquishDefaultText);
        var rows = panel.Lines(ShowAllPrioritySlots).Select(line => new PriorityLineRow(line,
            CanReleaseMine: line.Slot?.IsMine == true && CanWriteSelected,
            CanReleaseOther: line.Slot is { IsOccupied: true, IsMine: false } && ShowOverridePanel)).ToList();
        // Live values call this on every update of the selected point: only replace the rows when they changed, so a button
        // the tech is pressing or tabbing to is not swapped out under them (the rows are records, compared by value).
        if (!rows.SequenceEqual(PriorityLines))
        {
            PriorityLines.Clear();
            foreach (var row in rows) PriorityLines.Add(row);
        }
        PrioritySummary = panel.Summary;
        PriorityReleasedText = panel.ReleasedText;
    }

    /// <summary>
    /// Release one slot from the priority panel: this session's own slot goes the "Release my override" way, any other the
    /// "Release another priority" way (its own warning, refused in read-only mode). No new write path: both are <see cref="DoWriteAsync"/>.
    /// </summary>
    [RelayCommand]
    private Task ReleaseSlotAsync(int priority) => DoWriteAsync(release: true, slot: priority);

    /// <summary>Rebuild the release choices for the selected point: after selecting it, after a write, and when its priority array changes.</summary>
    private void RefreshReleaseChoices()
    {
        RebuildPriorityPanel();
        var mine = MyOverridesOnSelected.Select(o => o.Priority).ToHashSet();
        var keep = SelectedOtherSlot?.Priority;
        OtherSlots.Clear();
        if (SelectedObject?.Summary is { } s)
            foreach (var slot in s.PrioritySlots.Where(p => !mine.Contains(p.Priority)))
                OtherSlots.Add(new PrioritySlotChoice(slot.Priority, s.SlotText(slot)));
        SelectedOtherSlot = OtherSlots.FirstOrDefault(c => c.Priority == keep) ?? OtherSlots.FirstOrDefault();
        OnPropertyChanged(nameof(ShowReleaseOther));
        OnPropertyChanged(nameof(ReleaseMineText));
        ReleaseSelectedCommand.NotifyCanExecuteChanged();
        ReleaseOtherCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The selected point's Relinquish Default as shown in the properties panel, for "what it goes back to".</summary>
    private string? RelinquishDefaultText =>
        Properties.FirstOrDefault(p => p.PropertyId == (uint)BacnetPropertyIds.PROP_RELINQUISH_DEFAULT && !p.IsError)?.Display;

    public string WindowTitle => ReadOnlyMode ? "BACprobe - READ-ONLY" : "BACprobe";

    // Out_Of_Service: offered for any point that has the property (inputs too). In read-only mode only "Put back in service" is offered.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOutOfServicePanel))]
    private bool _canSetOutOfService;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OutOfServiceButtonText), nameof(ShowOutOfServicePanel))]
    private bool _isPointOutOfService;

    /// <summary>Read-only: "Put back in service" only for a point this session took out (someone else may have done it on purpose).</summary>
    public bool ShowOutOfServicePanel => CanSetOutOfService && (!ReadOnlyMode || (IsPointOutOfService && MyOutOfServiceOnSelected));

    private bool MyOutOfServiceOnSelected =>
        SelectedDevice is { } d && SelectedObject is { } o &&
        _overrides.Active.Any(t => t.IsOutOfService && DeviceKey.Of(t.Device) == DeviceKey.Of(d.Device) && t.Point.Equals(o.Summary.Id));
    public string OutOfServiceButtonText => IsPointOutOfService ? "Put back in service..." : "Take out of service...";

    /// <summary>The Read-only switch was flipped: tool windows that offer writes (Alarms' Acknowledge) update with it.</summary>
    public event Action? ReadOnlyModeChanged;

    partial void OnReadOnlyModeChanged(bool value)
    {
        AppSettings.Update(s => s with { ReadOnly = value });
        if (_writer is not null) _writer.ReadOnly = value;
        OnPropertyChanged(nameof(ShowOutOfServicePanel));
        RebuildPriorityPanel(); // which releases the panel offers follows the switch
        ReadOnlyModeChanged?.Invoke();
    }

    /// <summary>Set by the window: confirm taking a point out of, or putting it back in, service.</summary>
    public Func<OutOfServiceRequest, bool> ConfirmOutOfService { get; set; } = _ => false;

    [RelayCommand]
    private async Task ToggleOutOfServiceAsync()
    {
        var row = SelectedObject;
        var deviceRow = SelectedDevice;
        if (_writer is null || _svc is null || row is null || deviceRow is null) return;
        // Putting a point back in service is cleanup, allowed in read-only mode, but only for a point this session took out.
        if (ReadOnlyMode && (!IsPointOutOfService || !MyOutOfServiceOnSelected))
        {
            Status = "Read-only mode is on, so nothing was changed. Switch Read-only off in the toolbar to make changes.";
            return;
        }

        var obj = row.Summary;
        var deviceName = deviceRow.DisplayName;
        var request = new OutOfServiceRequest(deviceRow.Device, deviceName, obj.Id, obj.Name ?? obj.Label,
            TurnOn: !IsPointOutOfService, obj.ValueText);
        if (!ConfirmOutOfService(request))
        {
            Status = "Cancelled. Nothing was changed.";
            return;
        }

        var outcome = await _writer.SetOutOfServiceAsync(request);
        Status = outcome.Success
            ? request.TurnOn ? "Out of service. Put it back in service before you leave." : "Back in service."
            : outcome.Message.Replace("\n", " ");
        UpdateOverrideSummary();

        try
        {
            var fresh = (await _svc.OpenDevice(deviceRow.Device).ReadSummariesAsync([obj.Id]))[0];
            obj.UpdateFrom(fresh);
            row.Refresh(obj);
            UpdateOverrideSummary();
            await LoadPropertiesAsync(row);
        }
        catch (Exception) { Status += " (Could not read the point back; check it before you leave.)"; }
    }


    [RelayCommand(CanExecute = nameof(ShowOverridePanel))]
    private Task WriteSelectedAsync() => DoWriteAsync(release: false);

    [RelayCommand(CanExecute = nameof(CanRelease))]
    private Task ReleaseSelectedAsync() => DoWriteAsync(release: true);

    [RelayCommand(CanExecute = nameof(CanReleaseOther))]
    private Task ReleaseOtherAsync() => SelectedOtherSlot is { } slot ? DoWriteAsync(release: true, slot: slot.Priority) : Task.CompletedTask;

    /// <param name="slot">
    /// For a release: exactly this priority (Release another priority, or a line of the priority panel). Whether it is this session's
    /// own override is decided from the tracker, never from where the click came from.
    /// </param>
    private async Task DoWriteAsync(bool release, int? slot = null)
    {
        var row = SelectedObject;
        var deviceRow = SelectedDevice;
        if (_writer is null || _svc is null || row is null || deviceRow is null) return;
        // A write uses the picker. Release my override uses the priority this session wrote, never the picker's: the picker may have
        // been moved since, and releasing the wrong slot clears someone else's command and leaves ours in place.
        int priority;
        if (!release) priority = SelectedPriority.Number;
        else if (slot is { } chosen) priority = chosen;
        else if (MyOverridesOnSelected is [var mine, ..]) priority = mine.Priority;
        else
        {
            Status = "This session has no override on this point to release. To clear someone else's command, use Release another priority.";
            return;
        }
        var notMine = release && !MyOverridesOnSelected.Any(o => o.Priority == priority);
        // Read-only: only giving back this session's own override is allowed (DeviceWriter.ReadOnly enforces the same where the write happens).
        if (ReadOnlyMode && (!release || notMine))
        {
            Status = "Read-only mode is on, so nothing was written. Switch Read-only off in the toolbar to make changes.";
            return;
        }

        var obj = row.Summary;
        BacnetValue? value = null;
        if (!release)
        {
            if (IsStateSelected && SelectedStateChoice is null)
            {
                Status = "Pick the state to write from the Value list.";
                return;
            }
            if (!WriteValueParser.TryParse(obj.Id.type, WriteValueText, obj.StateNames, out var parsed, out var error))
            {
                Status = error;
                return;
            }
            value = parsed;
        }

        var deviceName = deviceRow.DisplayName;
        var request = new WriteRequest(deviceRow.Device, deviceName, obj.Id, obj.Name ?? obj.Label, value,
            value is { } v ? StateText.Describe(obj.Id.type, v, obj.StateNames) : "release", // "Standby (3)", "On (Active)"
            priority, obj.ValueText,
            AfterReleaseText: release ? obj.ReleaseOutcome(priority, RelinquishDefaultText) : null,
            NotMine: notMine);

        if (!ConfirmWrite(request))
        {
            Status = "Cancelled. Nothing was written.";
            return;
        }

        var outcome = await _writer.ExecuteAsync(request);
        Status = !outcome.Success ? outcome.Message.Replace("\n", " ")
            : outcome.Explanation is not null ? "The device accepted the write, but the point did not change."
            : release ? "Released." : "Written. The override stays in place until you release it.";
        if (outcome.Explanation is { } explanation) ShowExplanation(explanation);
        UpdateOverrideSummary();

        try
        {
            var fresh = (await _svc.OpenDevice(deviceRow.Device).ReadSummariesAsync([obj.Id]))[0];
            obj.UpdateFrom(fresh); // in place: Find and Live hold this same object
            row.Refresh(obj);
            UpdateOverrideSummary();
            await LoadPropertiesAsync(row);
        }
        catch (Exception) { Status += " (Could not read the point back; check it before you leave.)"; }
    }

    // Changing a setting (a limit, the description, the COV increment...) of the selected point, from the properties list.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPropertyEditor), nameof(PropertyEditTitle))]
    [NotifyCanExecuteChangedFor(nameof(EditPropertyCommand))]
    private PropertyRow? _selectedProperty;

    [ObservableProperty] private string _propertyEditText = "";
    [ObservableProperty] private string _propertyEditHint = "";

    /// <summary>Set by the window: confirm changing a setting.</summary>
    public Func<PropertyWriteRequest, bool> ConfirmPropertyWrite { get; set; } = _ => false;

    /// <summary>The edit box under the properties: for a selected property, when connected and not read-only.</summary>
    public bool ShowPropertyEditor => SelectedProperty is not null && _svc is not null && !ReadOnlyMode;
    public string PropertyEditTitle => SelectedProperty is { } p ? $"Change {p.Name}" : "";

    partial void OnSelectedPropertyChanged(PropertyRow? value)
    {
        if (value is null) return;
        var editable = PropertyEdit.CanEdit(value, out var reason);
        // Start from the current value; for a choice ("Degrees Fahrenheit (64)") the number is what the device needs.
        PropertyEditText = editable ? value.Display : "";
        PropertyEditHint = editable ? $"Type {PropertyEdit.KindHint(value.ValueTag!.Value)}." : reason;
    }

    private bool CanEditProperty() => SelectedProperty is { } p && PropertyEdit.CanEdit(p, out _);

    [RelayCommand(CanExecute = nameof(CanEditProperty))]
    private async Task EditPropertyAsync()
    {
        var row = SelectedObject;
        var deviceRow = SelectedDevice;
        var prop = SelectedProperty;
        if (_writer is null || _svc is null || row is null || deviceRow is null || prop?.ValueTag is not { } tag) return;
        if (ReadOnlyMode)
        {
            Status = "Read-only mode is on, so nothing was written. Switch Read-only off in the toolbar to change settings.";
            return;
        }
        if (!PropertyEdit.TryParse(tag, PropertyEditText, out var value, out var error))
        {
            Status = $"{error} Nothing was written.";
            return;
        }

        var obj = row.Summary;
        var deviceName = deviceRow.DisplayName;
        var id = (BacnetPropertyIds)prop.PropertyId;
        var request = new PropertyWriteRequest(deviceRow.Device, deviceName, obj.Id, obj.Name ?? obj.Label, id, value,
            BacnetNames.FormatValues(obj.Id.type, id, [value]), prop.Display);
        if (!ConfirmPropertyWrite(request))
        {
            Status = "Cancelled. Nothing was written.";
            return;
        }

        var outcome = await _writer.WritePropertyAsync(request);
        Status = outcome.Success ? $"{prop.Name} changed: the {outcome.Message}." : outcome.Message.Replace("\n", " ");
        await LoadPropertiesAsync(row);
    }

    // Device actions on the selected device: set its clock, restart it, mute or un-mute it.
    /// <summary>Set by the window: confirm a device action; returns whether to go ahead, and the password typed (if any).</summary>
    public Func<DeviceActionRequest, (bool Go, string? Password)> ConfirmDeviceAction { get; set; } = _ => (false, null);

    public IReadOnlyList<int> MuteMinuteChoices { get; } = [5, 10, 15, 30, 60];
    [ObservableProperty] private int _muteMinutes = (int)DeviceActionRequest.DefaultMuteMinutes;

    /// <summary>The device card's actions: shown when connected and not read-only.</summary>
    public bool ShowDeviceActions => _svc is not null && !ReadOnlyMode;

    [RelayCommand] private Task SyncClockAsync() => DeviceActionAsync(DeviceActionKind.SyncTime);
    [RelayCommand] private Task WarmStartAsync() => DeviceActionAsync(DeviceActionKind.WarmStart);
    [RelayCommand] private Task ColdStartAsync() => DeviceActionAsync(DeviceActionKind.ColdStart);
    [RelayCommand] private Task MuteDeviceAsync() => DeviceActionAsync(DeviceActionKind.Mute);
    [RelayCommand] private Task UnmuteDeviceAsync() => DeviceActionAsync(DeviceActionKind.Unmute);

    private async Task DeviceActionAsync(DeviceActionKind kind)
    {
        var deviceRow = SelectedDevice;
        if (_writer is null || _svc is null || deviceRow is null) return;
        if (ReadOnlyMode && kind != DeviceActionKind.Unmute)
        {
            Status = "Read-only mode is on, so nothing was sent. Switch Read-only off in the toolbar first.";
            return;
        }
        var name = deviceRow.DisplayName;
        var request = new DeviceActionRequest(deviceRow.Device, name, kind, (uint)MuteMinutes);
        var (go, password) = ConfirmDeviceAction(request);
        if (!go)
        {
            Status = "Cancelled. Nothing was sent.";
            return;
        }
        var outcome = await _writer.RunDeviceActionAsync(request with { Password = password });
        Status = outcome.Success ? $"{name}: {outcome.Message.TrimEnd('.')}." : outcome.Message.Replace("\n", " ");
        deviceRow.Refresh(); // the clock column, after a time sync
        UpdateOverrideSummary(); // a mute counts as something left in place
    }

    /// <summary>
    /// The footer: overrides this session made (the ones BACprobe will offer to release) plus any point on the
    /// device being viewed that is overridden by anyone, so the footer never disagrees with the orange rows.
    /// </summary>
    private void UpdateOverrideSummary()
    {
        var mine = _overrides.Active.Count;
        var onDevice = Objects.Count(o => o.IsOverridden);
        var problems = Objects.Count(o => o.HasProblem);
        var parts = new List<string>();
        if (mine > 0) parts.Add($"{mine} override(s) from this session");
        if (onDevice > 0) parts.Add($"{onDevice} point(s) overridden on this device");
        if (problems > 0) parts.Add($"{problems} point(s) with a problem");
        OverrideSummary = parts.Count == 0 ? "No overrides or problems." : string.Join("  |  ", parts);
        OnPropertyChanged(nameof(ShowReadOnlyRelease));
        OnPropertyChanged(nameof(ReadOnlyReleaseText));
        OnPropertyChanged(nameof(ShowOutOfServicePanel));
        RefreshReleaseChoices();

        // Which rows the filtered list shows is kept up to date by live filtering (OnSelectedPointFilterChanged); only the count here.
        if (SelectedPointFilter?.Test is { } test)
        {
            var shown = Objects.Count(o => test(o.Summary));
            PointFilterStatus = shown == 0 && Objects.Count > 0 ? $"None of the {Objects.Count} points" : $"{shown} of {Objects.Count}";
        }
        else PointFilterStatus = "";
    }

    /// <summary>
    /// Before disconnecting: list overrides this session left and offer to release them.
    /// Returns false if the user wants to go back.
    /// </summary>
    public async Task<bool> ResolveOverridesAsync()
    {
        // A write still waiting for its device is not on the list yet: let it finish, so it is asked about too.
        if (_writer is { IsBusy: true } busy)
        {
            Status = "Waiting for the write in progress to finish...";
            await busy.WhenIdleAsync();
        }
        // BACprobe's own alarm-recipient entries are useless once it stops listening: always take them off, without asking.
        if (_writer is not null && _overrides.Active.Where(o => o.IsAlarmRecipient).ToList() is { Count: > 0 } recipients)
        {
            Status = "Taking BACprobe off the alarm recipient lists...";
            await _writer.ReleaseAsync(recipients);
            UpdateOverrideSummary();
        }
        var active = _overrides.Active;
        if (active.Count == 0 || _writer is null) return true;

        switch (AskOverrides(active))
        {
            case OverrideChoice.GoBack:
                return false;
            case OverrideChoice.Release:
                var (_, failed) = await _writer.ReleaseAllAsync();
                UpdateOverrideSummary();
                return failed == 0 || ConfirmContinueAfterFailedRelease(failed);
            default:
                _overrides.Clear(); // left in place on purpose: do not ask about them again
                UpdateOverrideSummary();
                return true;
        }
    }
}
