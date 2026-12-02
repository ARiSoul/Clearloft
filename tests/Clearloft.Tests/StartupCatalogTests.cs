using Clearloft.Memory.Startup;

namespace Clearloft.Tests;

public sealed class StartupCatalogTests
{
    private readonly FakeStartupSources _sources = new();
    private readonly FakeTimeProvider _time = new();

    private StartupCatalog Catalog() => new(_sources, _time);

    private static StartupLocation Loc(StartupScope scope, StartupSource source, string name) => new(scope, source, name);

    private void Populate()
    {
        _sources.Run[(StartupScope.User, StartupSource.Run)] = [("Discord", "\"C:\\d\\discord.exe\" --min")];
        _sources.Run[(StartupScope.Machine, StartupSource.Run)] = [("X", "C:\\x.exe")];
        _sources.Run[(StartupScope.Machine, StartupSource.Run32)] = [("Y", "C:\\y.exe")];
        _sources.Folder[StartupScope.User] = [("a.lnk", "C:\\a.exe")];
        _sources.Folder[StartupScope.Machine] = [("b.lnk", "C:\\b.exe")];
        _sources.Tasks = [("\\vendor\\updater", "updater", "C:\\u.exe", true)];
    }

    [Fact]
    public void Every_source_gives_its_entries_with_their_ids()
    {
        Populate();

        var entries = Catalog().Read();

        Assert.Equal(
            ["run:user:discord", "run:machine:x", "run32:machine:y", "folder:user:a.lnk", "folder:common:b.lnk", "task:\\vendor\\updater"],
            entries.Select(e => e.Id));
        Assert.Equal(["Discord", "X", "Y", "a", "b", "updater"], entries.Select(e => e.Name));
        Assert.Equal(StartupSource.ScheduledTask, entries[5].Source);
        Assert.Equal("C:\\d\\discord.exe", entries[0].ExecutablePath);
    }

    [Fact]
    public void The_Clearloft_value_is_not_listed()
    {
        Populate();
        _sources.Run[(StartupScope.User, StartupSource.Run)] = [("clearloft", "C:\\c.exe"), ("Discord", "C:\\d.exe")];

        var entries = Catalog().Read();

        Assert.DoesNotContain(entries, e => e.Name.Equals("Clearloft", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(entries, e => e.Id == "run:user:discord");
    }

    [Fact]
    public void A_disabled_value_reads_as_off()
    {
        Populate();
        _sources.Approved[Loc(StartupScope.User, StartupSource.Run, "Discord")] = StartupApproved.Disabled(_time.GetUtcNow().UtcDateTime);

        var entries = Catalog().Read();

        Assert.False(entries.Single(e => e.Id == "run:user:discord").Enabled);
        Assert.True(entries.Single(e => e.Id == "run:machine:x").Enabled);
    }

    [Fact]
    public void A_failing_source_does_not_hide_the_others()
    {
        Populate();
        _sources.ThrowOnFolderUser = true;

        var entries = Catalog().Read();

        Assert.DoesNotContain(entries, e => e.Id == "folder:user:a.lnk");
        Assert.Contains(entries, e => e.Id == "run:user:discord");
        Assert.Contains(entries, e => e.Id == "folder:common:b.lnk");
        Assert.Contains(entries, e => e.Id.StartsWith("task:", StringComparison.Ordinal));
    }

    [Fact]
    public void A_missing_shortcut_target_lists_the_file_without_a_path()
    {
        _sources.Folder[StartupScope.User] = [("a.lnk", null)];

        var entry = Assert.Single(Catalog().Read());

        Assert.Equal("folder:user:a.lnk", entry.Id);
        Assert.Null(entry.ExecutablePath);
    }

    [Fact]
    public void The_same_name_in_two_sources_gives_two_entries()
    {
        _sources.Run[(StartupScope.User, StartupSource.Run)] = [("Discord", "C:\\d.exe")];
        _sources.Folder[StartupScope.User] = [("Discord.lnk", "C:\\d.exe")];

        var catalog = Catalog();
        Assert.Equal(["run:user:discord", "folder:user:discord.lnk"], catalog.Read().Select(e => e.Id));

        Assert.True(catalog.TrySetEnabled("folder:user:discord.lnk", false, StartupChange.UserOnly));

        var write = Assert.Single(_sources.Writes);
        Assert.Equal(Loc(StartupScope.User, StartupSource.StartupFolder, "Discord.lnk"), write.Location);
    }

    [Fact]
    public void Turning_off_writes_only_that_value()
    {
        Populate();

        Assert.True(Catalog().TrySetEnabled("run:user:discord", false, StartupChange.UserOnly));

        var write = Assert.Single(_sources.Writes);
        Assert.Equal(Loc(StartupScope.User, StartupSource.Run, "Discord"), write.Location);
        Assert.Equal(StartupApproved.Disabled(_time.GetUtcNow().UtcDateTime), write.Value);
    }

    [Fact]
    public void Turning_on_writes_the_enabled_value()
    {
        Populate();

        Assert.True(Catalog().TrySetEnabled("run:user:discord", true, StartupChange.UserOnly));

        var write = Assert.Single(_sources.Writes);
        Assert.Equal(StartupApproved.Enabled(), write.Value);
    }

    [Fact]
    public void An_unknown_id_is_refused_and_writes_nothing()
    {
        Populate();

        Assert.False(Catalog().TrySetEnabled("run:user:nothing", false, StartupChange.MachineOnly));
        Assert.Empty(_sources.Writes);
    }

    [Fact]
    public void A_task_is_refused()
    {
        Populate();

        Assert.False(Catalog().TrySetEnabled("task:\\vendor\\updater", false, StartupChange.MachineOnly));
        Assert.Empty(_sources.Writes);
    }

    [Fact]
    public void A_machine_entry_needs_permission()
    {
        Populate();
        var catalog = Catalog();

        Assert.False(catalog.TrySetEnabled("run:machine:x", false, StartupChange.UserOnly));
        Assert.Empty(_sources.Writes);

        Assert.True(catalog.TrySetEnabled("run:machine:x", false, StartupChange.MachineOnly));
        Assert.Equal(Loc(StartupScope.Machine, StartupSource.Run, "X"), Assert.Single(_sources.Writes).Location);
    }

    [Theory]
    [InlineData("run:user:discord")]
    [InlineData("folder:user:a.lnk")]
    [InlineData("task:\\vendor\\updater")]
    public void The_machine_only_change_refuses_a_user_entry_and_a_task(string id)
    {
        Populate();

        // The elevated window: whatever scope the agent gave the id, only the catalog's own read counts.
        Assert.False(Catalog().TrySetEnabled(id, false, StartupChange.MachineOnly));
        Assert.Empty(_sources.Writes);
    }

    [Fact]
    public void The_machine_only_change_writes_a_common_startup_folder_entry()
    {
        Populate();

        Assert.True(Catalog().TrySetEnabled("folder:common:b.lnk", false, StartupChange.MachineOnly));
        Assert.Equal(Loc(StartupScope.Machine, StartupSource.StartupFolder, "b.lnk"), Assert.Single(_sources.Writes).Location);
    }

    [Fact]
    public void The_logon_tasks_are_read_at_most_every_5_minutes()
    {
        Populate();
        var catalog = Catalog();

        catalog.Read();
        _time.Advance(TimeSpan.FromMinutes(4));
        _sources.Tasks = [("\\vendor\\other", "other", "C:\\o.exe", true)];
        Assert.Contains(catalog.Read(), e => e.Id == "task:\\vendor\\updater");
        Assert.Equal(1, _sources.TaskReads);

        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Contains(catalog.Read(), e => e.Id == "task:\\vendor\\other");
        Assert.Equal(2, _sources.TaskReads);
        Assert.Equal(TimeSpan.FromMinutes(5), StartupCatalog.TaskRefreshInterval);
    }

    [Fact]
    public void Forgetting_the_tasks_reads_them_at_the_next_read()
    {
        Populate();
        var catalog = Catalog();

        catalog.Read();
        catalog.ForgetTasks();
        catalog.Read();

        Assert.Equal(2, _sources.TaskReads);
    }

    [Fact]
    public void The_run_values_are_read_at_every_read()
    {
        Populate();
        var catalog = Catalog();

        catalog.Read();
        _sources.Approved[Loc(StartupScope.User, StartupSource.Run, "Discord")] = StartupApproved.Disabled(_time.GetUtcNow().UtcDateTime);

        Assert.False(catalog.Read().Single(e => e.Id == "run:user:discord").Enabled);
        Assert.Equal(1, _sources.TaskReads);
    }

    [Fact]
    public void The_publisher_comes_from_the_executable()
    {
        _sources.Run[(StartupScope.User, StartupSource.Run)] = [("Discord", "\"C:\\d\\discord.exe\" --min")];
        _sources.Publishers["C:\\d\\discord.exe"] = "Discord Inc.";

        var entry = Assert.Single(Catalog().Read());

        Assert.Equal("Discord Inc.", entry.Publisher);
        Assert.Equal(["C:\\d\\discord.exe"], _sources.PublisherCalls);
    }

    private sealed class FakeStartupSources : IStartupSources
    {
        public Dictionary<(StartupScope, StartupSource), List<(string Name, string Command)>> Run { get; } = [];
        public Dictionary<StartupScope, List<(string FileName, string? TargetPath)>> Folder { get; } = [];
        public List<(string Path, string Name, string? ExecutablePath, bool Enabled)> Tasks { get; set; } = [];
        public Dictionary<StartupLocation, byte[]> Approved { get; } = [];
        public List<(StartupLocation Location, byte[] Value)> Writes { get; } = [];
        public Dictionary<string, string> Publishers { get; } = [];
        public List<string> PublisherCalls { get; } = [];
        public bool ThrowOnFolderUser { get; set; }

        public IReadOnlyList<(string Name, string Command)> RunValues(StartupScope scope, StartupSource source) =>
            Run.TryGetValue((scope, source), out var list) ? list : [];

        public IReadOnlyList<(string FileName, string? TargetPath)> StartupFolder(StartupScope scope)
        {
            if (ThrowOnFolderUser && scope == StartupScope.User)
            {
                throw new IOException("boom");
            }

            return Folder.TryGetValue(scope, out var list) ? list : [];
        }

        public int TaskReads { get; private set; }

        public IReadOnlyList<(string Path, string Name, string? ExecutablePath, bool Enabled)> LogonTasks()
        {
            TaskReads++;
            return Tasks;
        }

        public byte[]? ReadApproved(StartupLocation location) => Approved.GetValueOrDefault(location);

        public void WriteApproved(StartupLocation location, byte[] value) => Writes.Add((location, value));

        public string? Publisher(string executablePath)
        {
            PublisherCalls.Add(executablePath);
            return Publishers.GetValueOrDefault(executablePath);
        }
    }
}
