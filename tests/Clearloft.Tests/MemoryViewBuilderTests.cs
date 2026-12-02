using Clearloft.Agent.Contracts;
using Clearloft.Memory;

namespace Clearloft.Tests;

public sealed class MemoryViewBuilderTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly SystemMemory System = new(1, 1, 1, 1, 1, 1, null, null, null, null, null);

    private static AppGroup App(string id, long bytes) =>
        new(id, id.ToUpperInvariant(), @"C:\" + id + ".exe",
            [new ProcessMemory(1, 0, id, @"C:\" + id + ".exe", 1, bytes, bytes / 2, TimeSpan.Zero, true)]);

    private static MemorySnapshot Snapshot(IReadOnlyList<AppGroup> apps, IReadOnlyList<LeakSuspect>? suspects = null) =>
        new(Now, System, apps, 0, suspects ?? [], []);

    [Fact]
    public void Keeps_the_50_largest_apps_in_order()
    {
        var apps = Enumerable.Range(0, 60).Select(i => App("app" + i, 1000 - i)).ToList();

        var view = MemoryViewBuilder.Build(Snapshot(apps), new MemoryHistory(), hasHistory: false);

        Assert.Equal(50, view.Apps.Count);
        Assert.Equal("app0", view.Apps[0].Id);
        Assert.Equal("APP0", view.Apps[0].Name);
        Assert.Equal(@"C:\app0.exe", view.Apps[0].Path);
        Assert.Equal(1000, view.Apps[0].PrivateBytes);
        Assert.All(view.Apps, a => Assert.Equal(Enumerable.Repeat(-1L, 48), a.Trend));
        Assert.False(view.HasHistory);
    }

    [Fact]
    public void The_view_carries_the_focus_and_action_status()
    {
        var focus = new FocusStatus(FocusPhase.On, 3, 1, ["X"], null);
        var action = new AppActionStatus("app0", "APP0", AppActionPhase.Closing, null);

        var view = MemoryViewBuilder.Build(Snapshot([App("app0", 10)]), new MemoryHistory(), false, null, focus, action);

        Assert.Same(focus, view.Focus);
        Assert.Same(action, view.Action);
        Assert.Null(MemoryViewBuilder.Build(Snapshot([]), new MemoryHistory(), hasHistory: false).Focus);
    }

    [Fact]
    public void Each_app_carries_what_the_restart_predicate_says()
    {
        var apps = new[] { App("app0", 20), App("app1", 10) };

        var view = MemoryViewBuilder.Build(
            Snapshot(apps), new MemoryHistory(), false, null, canRestart: app => app.Id == "app1");

        Assert.False(view.Apps[0].CanRestart);
        Assert.True(view.Apps[1].CanRestart);
        Assert.All(
            MemoryViewBuilder.Build(Snapshot(apps), new MemoryHistory(), hasHistory: false).Apps,
            a => Assert.True(a.CanRestart));
    }

    [Fact]
    public void Appends_suspects_outside_the_50_largest_apps_largest_growth_first()
    {
        var apps = Enumerable.Range(0, 60).Select(i => App("app" + i, 1000 - i)).ToList();
        var small = new LeakTrend(Now.AddHours(-2), 100, 50);
        var large = new LeakTrend(Now.AddHours(-2), 900, 450);
        var inside = new LeakTrend(Now.AddHours(-2), 2000, 1000);
        var suspects = new List<LeakSuspect>
        {
            new("app3", "APP3", inside),
            new("app58", "APP58", large),
            new("gone", "GONE", large),
            new("app52", "APP52", small),
        };

        var view = MemoryViewBuilder.Build(Snapshot(apps, suspects), new MemoryHistory(), hasHistory: true);

        Assert.Equal(52, view.Apps.Count);
        Assert.Equal("app49", view.Apps[49].Id);
        Assert.Equal("app58", view.Apps[50].Id);
        Assert.Same(large, view.Apps[50].Leak);
        Assert.Equal("app52", view.Apps[51].Id);
        Assert.Same(small, view.Apps[51].Leak);
        Assert.Same(inside, view.Apps[3].Leak);
    }

    [Fact]
    public void Attaches_the_leak_trend_of_a_suspect()
    {
        var trend = new LeakTrend(Now.AddHours(-2), 500, 250);
        var snapshot = Snapshot([App("a", 20), App("b", 10)], [new LeakSuspect("a", "A", trend)]);

        var view = MemoryViewBuilder.Build(snapshot, new MemoryHistory(), hasHistory: true);

        Assert.Same(trend, view.Apps[0].Leak);
        Assert.Null(view.Apps[1].Leak);
        Assert.True(view.HasHistory);
    }

    [Fact]
    public void Trend_comes_from_the_history()
    {
        var history = new MemoryHistory();
        var apps = new List<AppGroup> { App("a", 100) };
        for (var m = 180; m >= 0; m--)
            history.Record(Now.AddMinutes(-m), apps, 0, new HashSet<string>());

        var view = MemoryViewBuilder.Build(Snapshot(apps), history, hasHistory: true);

        var trend = view.Apps[0].Trend;
        Assert.Equal(48, trend.Length);
        Assert.All(trend.TakeLast(6), v => Assert.NotEqual(-1, v));
        Assert.Equal(-1, trend[0]);
    }
    [Fact]
    public void Reuses_trends_until_the_history_records()
    {
        var history = new MemoryHistory();
        var apps = new List<AppGroup> { App("a", 100) };
        history.Record(Now.AddMinutes(-1), apps, 0, new HashSet<string>());
        var cache = new TrendCache();

        var first = MemoryViewBuilder.Build(Snapshot(apps), history, hasHistory: true, cache);
        var second = MemoryViewBuilder.Build(Snapshot(apps), history, hasHistory: true, cache);
        Assert.Same(first.Apps[0].Trend, second.Apps[0].Trend);

        long version = history.Version;
        history.Record(Now, apps, 0, new HashSet<string>());
        Assert.Equal(version + 1, history.Version);
        var third = MemoryViewBuilder.Build(Snapshot(apps), history, hasHistory: true, cache);
        Assert.NotSame(first.Apps[0].Trend, third.Apps[0].Trend);
        Assert.Equal(100, third.Apps[0].Trend[^1]);
    }

    [Fact]
    public void An_app_that_appears_between_records_gets_a_trend()
    {
        var history = new MemoryHistory();
        var apps = new List<AppGroup> { App("a", 100) };
        history.Record(Now, apps, 0, new HashSet<string>());
        var cache = new TrendCache();
        _ = MemoryViewBuilder.Build(Snapshot(apps), history, hasHistory: true, cache);

        var view = MemoryViewBuilder.Build(Snapshot([App("a", 100), App("b", 50)]), history, hasHistory: true, cache);

        Assert.Equal(100, view.Apps[0].Trend[^1]);
        Assert.Equal(Enumerable.Repeat(-1L, 48), view.Apps[1].Trend);
    }

    [Fact]
    public void A_new_history_rebuilds_the_trends()
    {
        var apps = new List<AppGroup> { App("a", 100) };
        var cache = new TrendCache();
        var old = new MemoryHistory();
        old.Record(Now, apps, 0, new HashSet<string>());
        _ = MemoryViewBuilder.Build(Snapshot(apps), old, hasHistory: true, cache);

        var view = MemoryViewBuilder.Build(Snapshot(apps), new MemoryHistory(), hasHistory: true, cache);

        Assert.Equal(Enumerable.Repeat(-1L, 48), view.Apps[0].Trend);
    }
}
