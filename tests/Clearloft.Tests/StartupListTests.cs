using Clearloft.Agent.Contracts;
using Clearloft.Memory;
using Clearloft.Memory.Startup;

namespace Clearloft.Tests;

public sealed class StartupListTests
{
    private readonly FakeSources _sources = new();
    private readonly FakeTimeProvider _time = new();

    private StartupList List() => new(new StartupCatalog(_sources, _time), _time);

    private static AppGroup Group(string id, params long[] privateBytes) =>
        new(id, id, id, privateBytes.Select((bytes, i) =>
            new ProcessMemory(i + 1, 0, "a.exe", id, 1, bytes, bytes, TimeSpan.Zero, false)).ToList());

    [Fact]
    public void An_entry_gets_the_memory_of_its_running_app()
    {
        _sources.UserRun.Add(("A", @"C:\A\a.exe"));

        var views = List().Views([Group(@"c:\a\a.exe", 100, 50)]);

        var view = Assert.Single(views!);
        Assert.Equal("run:user:a", view.Id);
        Assert.Equal(150, view.PrivateBytes);
    }

    [Fact]
    public void An_entry_that_does_not_run_has_no_memory()
    {
        _sources.UserRun.Add(("A", @"C:\A\a.exe"));

        var views = List().Views([Group(@"c:\b\b.exe", 100)]);

        Assert.Null(Assert.Single(views!).PrivateBytes);
    }

    [Fact]
    public void The_catalog_is_not_read_until_views_is_called()
    {
        _sources.UserRun.Add(("A", @"C:\A\a.exe"));

        var list = List();
        list.Invalidate();

        Assert.Equal(0, list.ReadCount);
        Assert.Equal(0, _sources.RunReads);
    }

    [Fact]
    public void The_catalog_is_read_at_most_every_30_seconds()
    {
        _sources.UserRun.Add(("A", @"C:\A\a.exe"));
        var list = List();

        list.Views([]);
        _time.Advance(TimeSpan.FromSeconds(10));
        list.Views([]);
        Assert.Equal(1, list.ReadCount);

        _time.Advance(TimeSpan.FromSeconds(20));
        list.Views([]);
        Assert.Equal(2, list.ReadCount);
        Assert.Equal(TimeSpan.FromSeconds(30), StartupList.RefreshInterval);
    }

    [Fact]
    public void A_change_reads_the_catalog_again()
    {
        _sources.UserRun.Add(("A", @"C:\A\a.exe"));
        var list = List();
        Assert.True(list.Views([])![0].Enabled);

        Assert.True(list.TrySetEnabled("run:user:a", false));
        var views = list.Views([]);

        Assert.Equal(2, list.ReadCount);
        Assert.False(views![0].Enabled);
    }

    [Fact]
    public void A_write_error_escapes_and_reads_the_catalog_again()
    {
        _sources.UserRun.Add(("A", @"C:\A\a.exe"));
        _sources.ThrowOnWrite = true;
        var list = List();
        list.Views([]);

        Assert.Throws<UnauthorizedAccessException>(() => list.TrySetEnabled("run:user:a", false));
        var views = list.Views([]);

        Assert.Equal(2, list.ReadCount);
        Assert.True(views![0].Enabled);
    }

    [Fact]
    public void A_machine_entry_is_refused_in_the_agent()
    {
        _sources.MachineRun.Add(("X", @"C:\x.exe"));
        var list = List();
        Assert.Equal(StartupScope.Machine, list.Views([])![0].Scope);

        Assert.False(list.TrySetEnabled("run:machine:x", false));
        Assert.Empty(_sources.Approved);
    }

    [Fact]
    public void Running_apps_come_first_by_memory()
    {
        _sources.UserRun.Add(("Zed", @"C:\z.exe"));
        _sources.UserRun.Add(("Small", @"C:\s.exe"));
        _sources.UserRun.Add(("Big", @"C:\b.exe"));
        _sources.UserRun.Add(("alpha", @"C:\a.exe"));

        var views = List().Views([Group(@"c:\s.exe", 10), Group(@"c:\b.exe", 500)]);

        Assert.Equal(["Big", "Small", "alpha", "Zed"], views!.Select(v => v.Name));
    }

    [Fact]
    public void The_order_changes_only_when_the_catalog_is_read_again()
    {
        _sources.UserRun.Add(("A", @"C:\a.exe"));
        _sources.UserRun.Add(("B", @"C:\b.exe"));
        var list = List();
        Assert.Equal(["A", "B"], list.Views([Group(@"c:\a.exe", 200), Group(@"c:\b.exe", 100)])!.Select(v => v.Name));
        Assert.True(list.LastViewsRead);

        // The next samples: B now uses more, but the rows stay where they are; only the memory changes.
        _time.Advance(TimeSpan.FromSeconds(2));
        var views = list.Views([Group(@"c:\a.exe", 100), Group(@"c:\b.exe", 200)])!;
        Assert.Equal(["A", "B"], views.Select(v => v.Name));
        Assert.Equal([100L, 200L], views.Select(v => v.PrivateBytes!.Value));
        Assert.False(list.LastViewsRead);

        // The next catalog read sorts again.
        _time.Advance(StartupList.RefreshInterval);
        Assert.Equal(["B", "A"], list.Views([Group(@"c:\a.exe", 100), Group(@"c:\b.exe", 200)])!.Select(v => v.Name));
        Assert.True(list.LastViewsRead);
        Assert.Equal(2, list.ReadCount);
    }

    [Fact]
    public void A_refresh_reads_the_logon_tasks_again()
    {
        var list = List();
        list.Views([]);
        _time.Advance(StartupList.RefreshInterval);
        list.Views([]);
        Assert.Equal(1, _sources.TaskReads);

        list.Invalidate();
        list.Views([]);

        Assert.Equal(2, _sources.TaskReads);
    }

    [Fact]
    public void An_entry_that_vanished_before_the_click_is_refused_and_dropped()
    {
        _sources.UserRun.Add(("A", @"C:\A\a.exe"));
        _sources.UserRun.Add(("B", @"C:\B\b.exe"));
        var list = List();
        Assert.Equal(2, list.Views([])!.Count);

        _sources.UserRun.RemoveAll(item => item.Name == "A");

        Assert.False(list.TrySetEnabled("run:user:a", false));
        Assert.Empty(_sources.Approved);
        Assert.Equal(["run:user:b"], list.Views([])!.Select(v => v.Id));
    }

    [Fact]
    public void An_id_that_was_never_listed_is_refused()
    {
        _sources.UserRun.Add(("A", @"C:\A\a.exe"));
        var list = List();

        // No list yet (the view is closed): every id is refused, even one that Windows has.
        Assert.False(list.TrySetEnabled("run:user:a", false));
        Assert.Equal(0, list.ReadCount);

        list.Views([]);
        _sources.UserRun.Add(("New", @"C:\N\n.exe"));

        Assert.False(list.TrySetEnabled("run:user:new", false));
        Assert.Empty(_sources.Approved);
    }

    private sealed class FakeSources : IStartupSources
    {
        public List<(string Name, string Command)> UserRun { get; } = [];
        public List<(string Name, string Command)> MachineRun { get; } = [];
        public Dictionary<StartupLocation, byte[]> Approved { get; } = [];
        public bool ThrowOnWrite { get; set; }
        public int RunReads { get; private set; }

        public IReadOnlyList<(string Name, string Command)> RunValues(StartupScope scope, StartupSource source)
        {
            RunReads++;
            return source != StartupSource.Run ? [] : scope == StartupScope.User ? UserRun : MachineRun;
        }

        public IReadOnlyList<(string FileName, string? TargetPath)> StartupFolder(StartupScope scope) => [];

        public int TaskReads { get; private set; }

        public IReadOnlyList<(string Path, string Name, string? ExecutablePath, bool Enabled)> LogonTasks()
        {
            TaskReads++;
            return [];
        }

        public byte[]? ReadApproved(StartupLocation location) => Approved.GetValueOrDefault(location);

        public void WriteApproved(StartupLocation location, byte[] value)
        {
            if (ThrowOnWrite)
            {
                throw new UnauthorizedAccessException("denied");
            }

            Approved[location] = value;
        }

        public string? Publisher(string executablePath) => null;
    }
}
