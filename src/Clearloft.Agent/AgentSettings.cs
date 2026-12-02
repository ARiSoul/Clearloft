using System.Text.Json;
using System.Text.Json.Serialization;

namespace Clearloft.Agent;

/// <summary>The agent's own settings, kept in agent.json.</summary>
internal sealed record AgentSettings
{
    public bool StartWithWindows { get; init; }

    public bool CheckForUpdates { get; init; } = true;

    /// <summary>False stops update and leak notices. An old agent.json without the field means true.</summary>
    public bool Notifications { get; init; } = true;

    public string? LastNotifiedVersion { get; init; }

    public DateTime? LastUpdateCheckUtc { get; init; }

    /// <summary>More image names that focus mode never changes (for example "game.exe"). Missing means none.</summary>
    public string[]? FocusExclusions { get; init; }
}

/// <summary>Keeps the agent settings in agent.json and reads the app's UI language from settings.json, in one folder.</summary>
internal sealed class AgentSettingsStore(string folder)
{
    public const string FileName = "agent.json";

    /// <summary>The folder of agent.json, which also holds focus.json.</summary>
    public string Folder => folder;

    private const string AppSettingsFileName = "settings.json";

    /// <summary>The store for %LOCALAPPDATA%\Clearloft.</summary>
    public static AgentSettingsStore Default => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Clearloft"));

    public AgentSettings Load()
    {
        try
        {
            string path = Path.Combine(folder, FileName);
            if (File.Exists(path))
            {
                using FileStream stream = File.OpenRead(path);
                return JsonSerializer.Deserialize(stream, AgentSettingsJsonContext.Default.AgentSettings) ?? new AgentSettings();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // A broken or locked settings file must never stop the agent: use the defaults.
        }

        return new AgentSettings();
    }

    public void Save(AgentSettings settings)
    {
        try
        {
            Directory.CreateDirectory(folder);
            using FileStream stream = File.Create(Path.Combine(folder, FileName));
            JsonSerializer.Serialize(stream, settings, AgentSettingsJsonContext.Default.AgentSettings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not saved: the choice still applies until the agent exits.
        }
    }

    /// <summary>The "language" value of the app's settings.json, or null when absent or unreadable.</summary>
    public string? ReadUiLanguage()
    {
        try
        {
            string path = Path.Combine(folder, AppSettingsFileName);
            if (File.Exists(path))
            {
                using FileStream stream = File.OpenRead(path);
                return JsonSerializer.Deserialize(stream, AgentSettingsJsonContext.Default.AppLanguageSetting)?.Language;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Unreadable: the caller falls back to the Windows display language.
        }

        return null;
    }
}

/// <summary>The only part of the app's settings.json that the agent reads.</summary>
internal sealed record AppLanguageSetting(string? Language);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AgentSettings))]
[JsonSerializable(typeof(AppLanguageSetting))]
internal sealed partial class AgentSettingsJsonContext : JsonSerializerContext;
