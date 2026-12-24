using System.Text.Json;
using System.Text.Json.Serialization;

namespace NoviumLauncher.Core;

public sealed class Settings
{
    [JsonPropertyName("preferredVersion")] public string PreferredVersion { get; set; } = "2015";
    [JsonPropertyName("closeOnPlay")] public bool CloseOnPlay { get; set; }
    [JsonPropertyName("rememberMe")] public bool RememberMe { get; set; } = true;

    /// <summary>
    /// Folder holding RFD.exe, when the usual places are not where it lives.
    /// Empty means "look in the usual places".
    /// </summary>
    [JsonPropertyName("rfdRoot")] public string? RfdRoot { get; set; }

    private static Settings? current;

    /// <summary>The settings this run is using, read once and kept.</summary>
    public static Settings Current => current ??= Load();

    private static readonly JsonSerializerOptions options = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            if (!File.Exists(NoviumPaths.SettingsFile)) return new Settings();
            var text = File.ReadAllText(NoviumPaths.SettingsFile);
            return JsonSerializer.Deserialize<Settings>(text) ?? new Settings();
        }
        catch (Exception e)
        {
            Log.Warn("settings could not be read, using defaults: " + e.Message);
            return new Settings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(NoviumPaths.DataRoot);
            File.WriteAllText(NoviumPaths.SettingsFile, JsonSerializer.Serialize(this, options));
        }
        catch (Exception e)
        {
            Log.Error("settings could not be saved", e);
        }
    }
}
