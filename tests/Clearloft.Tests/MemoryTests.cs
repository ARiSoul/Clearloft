using Clearloft.Memory;

namespace Clearloft.Tests;

public class AppGrouperTests
{
    private static ProcessMemory P(int id, string name, string? path, long privateBytes) =>
        new(id, 0, name, path, 1, privateBytes, privateBytes, TimeSpan.Zero, false);

    [Fact]
    public void Groups_processes_by_executable_path_ignoring_case()
    {
        var groups = AppGrouper.Group(
        [
            P(1, "chrome.exe", @"C:\Apps\Chrome\chrome.exe", privateBytes: 300),
            P(2, "chrome.exe", @"c:\apps\chrome\CHROME.EXE", privateBytes: 200),
            P(3, "Teams.exe", @"C:\Apps\Teams\Teams.exe", privateBytes: 400),
        ]);

        Assert.Equal(2, groups.Count);
        Assert.Equal("chrome", groups[0].DisplayName);       // largest first: 500 > 400
        Assert.Equal(500, groups[0].PrivateBytes);
        Assert.Equal(2, groups[0].Processes.Count);
        Assert.Equal(@"c:\apps\chrome\chrome.exe", groups[0].Id);
    }

    [Fact]
    public void Processes_without_a_path_are_grouped_by_name()
    {
        var groups = AppGrouper.Group([P(1, "svchost.exe", null, 10), P(2, "svchost.exe", null, 20)]);

        AppGroup group = Assert.Single(groups);
        Assert.Equal("name:svchost.exe", group.Id);
        Assert.Equal("svchost", group.DisplayName);
    }
}

public class MemoryHistoryTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static AppGroup App(string id, long privateBytes) =>
        new(id, id, null, [new ProcessMemory(1, 0, id, null, 1, privateBytes, privateBytes, TimeSpan.Zero, false)]);

    private static List<AppGroup> Apps(int count) =>
        Enumerable.Range(1, count).Select(i => App($"app{i:00}", i * 100)).ToList();

    private static readonly IReadOnlySet<string> NoKeep = new HashSet<string>();

    [Fact]
    public void Keeps_at_most_1440_samples_per_app()
    {
        var history = new MemoryHistory();
        for (var i = 0; i < 1500; i++)
            history.Record(T0.AddMinutes(i), [App("a", 1000 + i)], 0, NoKeep);

        var series = history.Series("a");
        Assert.Equal(1440, series.Count);
        Assert.Equal(T0.AddMinutes(60), series[0].AtUtc);
        Assert.Equal(1060, series[0].Bytes);
        Assert.Equal(T0.AddMinutes(1499), series[^1].AtUtc);
    }

    [Fact]
    public void Tracks_only_the_top_50_apps()
    {
        var history = new MemoryHistory();
        history.Record(T0, Apps(60), 0, NoKeep);

        Assert.Equal(50, history.TrackedIds.Count);
        for (var i = 1; i <= 10; i++)
            Assert.DoesNotContain($"app{i:00}", history.TrackedIds);
        Assert.Contains("app11", history.TrackedIds);
    }

    [Fact]
    public void Keeps_an_app_outside_the_top_50_when_asked()
    {
        var history = new MemoryHistory();
        history.Record(T0, Apps(60), 0, new HashSet<string> { "app01" });

        Assert.Equal(51, history.TrackedIds.Count);
        Assert.Contains("app01", history.TrackedIds);
        Assert.Single(history.Series("app01"));
    }

    [Fact]
    public void Forgets_an_app_that_leaves_the_top_50()
    {
        var history = new MemoryHistory();
        history.Record(T0, Apps(50), 0, NoKeep);
        Assert.Single(history.Series("app01"));

        var next = Apps(50).Skip(1).ToList();
        next.Add(App("big", 1_000_000));
        history.Record(T0.AddMinutes(1), next, 0, NoKeep);

        Assert.Empty(history.Series("app01"));
        Assert.DoesNotContain("app01", history.TrackedIds);
    }

    [Fact]
    public void Ignores_a_sample_older_than_the_last_one()
    {
        var history = new MemoryHistory();
        history.Record(T0.AddMinutes(2), [App("a", 10)], 5, NoKeep);
        history.Record(T0.AddMinutes(1), [App("a", 20)], 6, NoKeep);

        var series = history.Series("a");
        Assert.Single(series);
        Assert.Equal(T0.AddMinutes(2), series[0].AtUtc);
        Assert.Single(history.NonPagedPool);
    }

    [Fact]
    public void Records_the_non_paged_pool()
    {
        var history = new MemoryHistory();
        history.Record(T0, [App("a", 10)], 111, NoKeep);
        history.Record(T0.AddMinutes(1), [App("a", 10)], 222, NoKeep);

        Assert.Equal(2, history.NonPagedPool.Count);
        Assert.Equal(111, history.NonPagedPool[0].Bytes);
        Assert.Equal(222, history.NonPagedPool[1].Bytes);
    }
}
