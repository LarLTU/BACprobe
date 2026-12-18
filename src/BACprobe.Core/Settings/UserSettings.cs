using System.Text.Json;
using System.Text.Json.Serialization;

namespace BACprobe.Core.Settings;

/// <summary>Light or dark, or whatever Windows is set to.</summary>
public enum ThemeChoice { System, Light, Dark }

/// <summary>What the app remembers between runs. Read-only is the default: BACprobe starts safe.</summary>
public sealed record UserSettings
{
    public bool ReadOnly { get; init; } = true;
    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>
    /// Job files opened or saved lately, most recent first (see <see cref="Jobs.RecentJobs"/>). Older files have none (empty); a null or
    /// messy list from the file is cleaned on the way in. Existence is never checked here: a drive can be offline today.
    /// </summary>
    [JsonConverter(typeof(LenientStringList))]
    public IReadOnlyList<string> RecentJobs
    {
        get => _recentJobs;
        init => _recentJobs = Jobs.RecentJobs.Clean(value);
    }

    private readonly IReadOnlyList<string> _recentJobs = [];
}

/// <summary>
/// Reads a list of strings, skipping anything that is not one; something that is not a list at all reads as empty. A damaged recent
/// list then costs only the list, never the rest of settings.json (whose damage still means the defaults, read-only included).
/// </summary>
internal sealed class LenientStringList : JsonConverter<IReadOnlyList<string>>
{
    public override IReadOnlyList<string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var list = new List<string>();
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            reader.Skip();
            return list;
        }
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType == JsonTokenType.String) list.Add(reader.GetString()!);
            else reader.Skip();
        }
        return list;
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<string> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var s in value) writer.WriteStringValue(s);
        writer.WriteEndArray();
    }
}

/// <summary>
/// Keeps <see cref="UserSettings"/> in settings.json next to the write log. A file that is missing, unreadable or damaged gives
/// the defaults (read-only), never a half-read setting. The old read-write.flag (present = writes allowed) is taken over once.
/// </summary>
public static class UserSettingsStore
{
    public const string FileName = "settings.json";
    public const string LegacyFlagName = "read-write.flag";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BACprobe");

    public static UserSettings Load(string folder)
    {
        try
        {
            var path = Path.Combine(folder, FileName);
            if (File.Exists(path)) return JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(path), Json) ?? new UserSettings();
            // Before settings.json, the only setting was "writes allowed", kept as the presence of a flag file.
            return new UserSettings { ReadOnly = !File.Exists(Path.Combine(folder, LegacyFlagName)) };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return new UserSettings();
        }
    }

    /// <summary>
    /// What settings.json says now, or null when there is none or it cannot be read at this moment. For changing one setting on top of
    /// what another BACprobe window may have saved since this one started; null means "use what you have", never "use the defaults".
    /// </summary>
    public static UserSettings? LoadExisting(string folder)
    {
        try
        {
            var path = Path.Combine(folder, FileName);
            return File.Exists(path) ? JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Returns false if it could not be saved; the app carries on, and the setting resets to the default next run.</summary>
    public static bool Save(string folder, UserSettings settings)
    {
        try
        {
            Directory.CreateDirectory(folder);
            // Written beside it, then swapped in: a crash or full disk mid-write never leaves half a file, and another BACprobe window
            // reading it (AppSettings.Update) sees the old file or the new one. A name of its own, so two windows never share a temp file.
            var temp = Path.Combine(folder, $"{FileName}.{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(settings, Json));
                File.Move(temp, Path.Combine(folder, FileName), overwrite: true);
            }
            finally
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort */ }
            }
            var legacy = Path.Combine(folder, LegacyFlagName);
            if (File.Exists(legacy)) File.Delete(legacy); // settings.json is the one place now
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
