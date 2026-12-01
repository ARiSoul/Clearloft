using Clearloft.Agent;

namespace Clearloft.Tests;

public sealed class AgentSettingsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "clearloft-agent-settings-" + Guid.NewGuid().ToString("N"));

    public AgentSettingsTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Missing_file_gives_the_defaults()
    {
        AgentSettings settings = new AgentSettingsStore(_folder).Load();

        Assert.False(settings.StartWithWindows);
        Assert.True(settings.CheckForUpdates);
        Assert.Null(settings.LastNotifiedVersion);
        Assert.Null(settings.LastUpdateCheckUtc);
    }

    [Fact]
    public void Settings_round_trip()
    {
        var store = new AgentSettingsStore(_folder);
        var saved = new AgentSettings
        {
            StartWithWindows = true,
            CheckForUpdates = false,
            LastNotifiedVersion = "1.2.3",
            LastUpdateCheckUtc = new DateTime(2026, 12, 1, 8, 30, 0, DateTimeKind.Utc),
        };

        store.Save(saved);

        Assert.Equal(saved, store.Load());
    }

    [Fact]
    public void A_broken_file_gives_the_defaults()
    {
        File.WriteAllText(Path.Combine(_folder, AgentSettingsStore.FileName), "{not json");

        Assert.Equal(new AgentSettings(), new AgentSettingsStore(_folder).Load());
    }

    [Fact]
    public void Reads_the_ui_language_from_the_app_settings()
    {
        var store = new AgentSettingsStore(_folder);
        Assert.Null(store.ReadUiLanguage());

        File.WriteAllText(Path.Combine(_folder, "settings.json"), "{}");
        Assert.Null(store.ReadUiLanguage());

        File.WriteAllText(Path.Combine(_folder, "settings.json"), "{\"language\":\"pt\"}");
        Assert.Equal("pt", store.ReadUiLanguage());

        File.WriteAllText(Path.Combine(_folder, "settings.json"), "{broken");
        Assert.Null(store.ReadUiLanguage());
    }
}
