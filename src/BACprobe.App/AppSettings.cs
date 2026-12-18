using BACprobe.Core.Settings;

namespace BACprobe.App;

/// <summary>The app's remembered settings (read-only switch, theme), loaded once and saved on every change.</summary>
internal static class AppSettings
{
    public static UserSettings Current { get; private set; } = UserSettingsStore.Load(UserSettingsStore.DefaultFolder);

    /// <summary>
    /// Applies one change on top of what settings.json says now, so a second BACprobe window's recent jobs, theme or read-only choice
    /// is not overwritten with this window's older copy. If the file cannot be read this moment, the change goes on this window's copy.
    /// </summary>
    public static void Update(Func<UserSettings, UserSettings> change)
    {
        Current = change(UserSettingsStore.LoadExisting(UserSettingsStore.DefaultFolder) ?? Current);
        UserSettingsStore.Save(UserSettingsStore.DefaultFolder, Current); // if it cannot be saved, it resets to the safe default next run
    }
}
