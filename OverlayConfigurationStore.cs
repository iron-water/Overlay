using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopOverlay.Native;

internal static class OverlayConfigurationStore
{
    public static readonly string ConfigFilePath = Path.Combine(
        AppContext.BaseDirectory,
        "overlay-config.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static OverlayConfiguration Load()
    {
        if (!File.Exists(ConfigFilePath))
        {
            return new OverlayConfiguration();
        }

        try
        {
            var json = File.ReadAllText(ConfigFilePath);
            return JsonSerializer.Deserialize<OverlayConfiguration>(json, JsonOptions) ?? new OverlayConfiguration();
        }
        catch
        {
            return new OverlayConfiguration();
        }
    }

    public static void Save(OverlayConfiguration configuration)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigFilePath)!);
        var json = JsonSerializer.Serialize(configuration, JsonOptions);
        File.WriteAllText(ConfigFilePath, json);
    }
}

public sealed class OverlayConfiguration
{
    [JsonPropertyName("sections")]
    public Dictionary<string, OverlaySectionConfiguration> Sections { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class OverlaySectionConfiguration
{
    [JsonPropertyName("icon_path")]
    public string? IconPath { get; set; }

    [JsonPropertyName("shortcuts")]
    public Dictionary<string, OverlayShortcutConfiguration> Shortcuts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class OverlayShortcutConfiguration
{
    [JsonPropertyName("icon_path")]
    public string? IconPath { get; set; }

    [JsonPropertyName("subtitle")]
    public string? Subtitle { get; set; }
}
