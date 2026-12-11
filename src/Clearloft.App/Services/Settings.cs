using System.Text.Json;
using System.Text.Json.Serialization;

namespace Clearloft.App.Services;

public sealed record AppSettings
{
    /// <summary>"en", "es", "pt", or null to follow the Windows display language.</summary>
    public string? Language { get; init; }

    /// <summary>"light", "dark", or null to follow the Windows setting.</summary>
    public string? Theme { get; init; }

    /// <summary>The height of the Memory view's top pane set with its divider, or null for its natural height.</summary>
    public double? MemoryTopPaneHeight { get; init; }

    /// <summary>True when the Memory view shows only the main numbers (the bar, its legend and the details hidden).</summary>
    public bool MemoryDetailsCollapsed { get; init; }
}

public interface ISettingsStore
{
    AppSettings Load();

    void Save(AppSettings settings);
}

/// <summary>Keeps the settings in %LOCALAPPDATA%\Clearloft\settings.json.</summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private readonly string _path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Clearloft",
        "settings.json");

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                using FileStream stream = File.OpenRead(_path);
                return JsonSerializer.Deserialize(stream, SettingsJsonContext.Default.AppSettings) ?? new AppSettings();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // A broken or locked settings file must never stop the app: use the defaults.
        }

        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using FileStream stream = File.Create(_path);
            JsonSerializer.Serialize(stream, settings, SettingsJsonContext.Default.AppSettings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not saved: the choice still applies until the app closes.
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;
