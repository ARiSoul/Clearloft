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

    /// <summary>A history whose rings have wrapped: 1500 minutes of a ramp for "a", a flat "b" and a ramp for the pool.</summary>
    private static (MemoryHistory History, DateTime Now) WrappedHistory()
    {
        const long Gb = 1L << 30;
        var history = new MemoryHistory();
        var now = T0;
        for (var i = 0; i < 1500; i++)
        {
            now = T0.AddMinutes(i);
            history.Record(now, [App("a", Gb + Gb * i / 300), App("b", Gb)], Gb / 4 + Gb * i / 600, NoKeep);
        }

        return (history, now);
    }

    [Fact]
    public void Downsamples_in_place_like_the_copied_series()
    {
        var (history, now) = WrappedHistory();

        foreach (var id in new[] { "a", "b", "missing" })
        {
            foreach (var at in new[] { now, now.AddMinutes(-90), now.AddHours(30) })
                Assert.Equal(TrendSampler.Downsample(history.Series(id), at), history.Downsample(id, at));
        }

        Assert.Equal(TrendSampler.Downsample(history.Series("a"), now, 12), history.Downsample("a", now, 12));
    }

    [Fact]
    public void Analyzes_in_place_like_the_copied_series()
    {
        var (history, _) = WrappedHistory();

        var leak = history.Analyze("a", LeakThresholds.Apps);
        Assert.NotNull(leak);
        Assert.Equal(LeakDetector.Analyze(history.Series("a"), LeakThresholds.Apps), leak);
        Assert.Null(history.Analyze("b", LeakThresholds.Apps));
        Assert.Null(history.Analyze("missing", LeakThresholds.Apps));

        var pool = history.AnalyzeNonPagedPool(LeakThresholds.NonPagedPool);
        Assert.NotNull(pool);
        Assert.Equal(LeakDetector.Analyze(history.NonPagedPool, LeakThresholds.NonPagedPool), pool);
    }

    [Fact]
    public void Reuses_the_ring_of_an_app_that_left()
    {
        var history = new MemoryHistory();
        history.Record(T0, Apps(50), 0, NoKeep);
        Assert.Equal(50, history.RingsCreated);

        // app01 leaves the top 50 for "big", then comes back in place of app02.
        var next = Apps(50).Skip(1).ToList();
        next.Add(App("big", 1_000_000));
        history.Record(T0.AddMinutes(1), next, 0, NoKeep);
        Assert.Equal(50, history.RingsCreated);

        var back = Apps(50).Where(a => a.Id != "app02").ToList();
        back.Add(App("big", 1_000_000));
        history.Record(T0.AddMinutes(2), back, 0, NoKeep);

        Assert.Equal(50, history.RingsCreated);
        var series = history.Series("app01");
        Assert.Single(series);
        Assert.Equal(T0.AddMinutes(2), series[0].AtUtc);
    }
}

public class LeakDetectorTests
{
    private const long MB = 1024L * 1024;
    private const long GB = 1024L * MB;
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static List<MemorySample> Series(TimeSpan step, params long[] bytes)
    {
        var list = new List<MemorySample>(bytes.Length);
        for (var i = 0; i < bytes.Length; i++)
            list.Add(new MemorySample(Start + step * i, bytes[i]));
        return list;
    }

    private static long[] Ramp(long from, long to, int count) =>
        Enumerable.Range(0, count).Select(i => from + (long)((to - from) * (double)i / (count - 1))).ToArray();

    [Fact]
    public void Flags_steady_growth()
    {
        var series = Series(Minute, Ramp(GB, 2 * GB, 180));

        var trend = LeakDetector.Analyze(series, LeakThresholds.Apps);

        Assert.NotNull(trend);
        Assert.Equal(GB, trend.GrowthBytes, GB / 20.0);
        Assert.Equal(series[0].AtUtc, trend.SinceUtc);
        var activeHours = (series[^1].AtUtc - series[0].AtUtc).TotalHours;
        Assert.Equal(GB / activeHours, trend.BytesPerHour, GB / activeHours * 0.05);
    }

    [Fact]
    public void Flags_a_leak_that_starts_after_a_long_stable_period()
    {
        // 21 h flat (00:00-20:59), then a ramp over a full 3 h (21:00-24:00).
        var flat = Enumerable.Repeat(GB, 21 * 60).ToArray();
        var bytes = flat.Concat(Ramp(GB, 2 * GB, 3 * 60 + 1)).ToArray();
        var series = Series(Minute, bytes);
        var rampStart = series[flat.Length].AtUtc;

        var trend = LeakDetector.Analyze(series, LeakThresholds.Apps);

        Assert.NotNull(trend);
        Assert.InRange(trend.SinceUtc, rampStart.AddHours(-1), rampStart.AddHours(1));
    }

    [Fact]
    public void Ignores_a_stable_app()
    {
        var random = new Random(42);
        var bytes = Enumerable.Range(0, 360).Select(_ => GB + random.NextInt64(-20 * MB, 20 * MB + 1)).ToArray();

        Assert.Null(LeakDetector.Analyze(Series(Minute, bytes), LeakThresholds.Apps));
    }

    [Fact]
    public void Ignores_a_sawtooth()
    {
        var bytes = Enumerable.Range(0, 360).Select(i => GB + (long)(0.4 * GB * (i % 20) / 19.0)).ToArray();

        Assert.Null(LeakDetector.Analyze(Series(Minute, bytes), LeakThresholds.Apps));
    }

    [Fact]
    public void Ignores_a_short_window()
    {
        Assert.Null(LeakDetector.Analyze(Series(Minute, Ramp(GB, 2 * GB, 90)), LeakThresholds.Apps));
    }

    [Fact]
    public void Ignores_small_absolute_growth()
    {
        Assert.Null(LeakDetector.Analyze(Series(Minute, Ramp(200 * MB, 400 * MB, 180)), LeakThresholds.Apps));
    }

    [Fact]
    public void Ignores_small_relative_growth()
    {
        Assert.Null(LeakDetector.Analyze(Series(Minute, Ramp(4 * GB, 4 * GB + 600 * MB, 180)), LeakThresholds.Apps));
    }

    [Fact]
    public void Starts_again_after_a_restart()
    {
        var bytes = Ramp(GB, 3 * GB, 240).Concat(Ramp(GB / 2, GB / 2 + 200 * MB, 60)).ToArray();

        Assert.Null(LeakDetector.Analyze(Series(Minute, bytes), LeakThresholds.Apps));
    }

    [Fact]
    public void Flags_growth_after_a_restart()
    {
        var before = Ramp(GB, 3 * GB, 240);
        var bytes = before.Concat(Ramp(GB / 2, 16 * GB / 10, 180)).ToArray();
        var series = Series(Minute, bytes);

        var trend = LeakDetector.Analyze(series, LeakThresholds.Apps);

        Assert.NotNull(trend);
        Assert.Equal(series[before.Length].AtUtc, trend.SinceUtc);
    }

    [Fact]
    public void Survives_a_gap_after_sleep()
    {
        var first = Series(Minute, Ramp(GB, GB + GB / 2, 90));
        var offset = first[^1].AtUtc + TimeSpan.FromHours(8);
        var second = Ramp(GB + GB / 2, GB * 21 / 10, 90)
            .Select((b, i) => new MemorySample(offset + Minute * i, b));

        var trend = LeakDetector.Analyze([.. first, .. second], LeakThresholds.Apps);

        Assert.NotNull(trend);
        Assert.Equal(GB * 11 / 10.0, trend.GrowthBytes, GB * 11 / 10.0 * 0.05);
    }
}

public class MemoryWarningsTests
{
    private const long MB = 1024L * 1024;
    private const long GB = 1024L * MB;

    private static SystemMemory System(long commitCharge = 10 * GB, long nonPaged = 100 * MB) =>
        new(16 * GB, 8 * GB, commitCharge, 24 * GB, 200 * MB, nonPaged, null, null, null, null, null);

    [Fact]
    public void Warns_when_commit_is_near_the_limit()
    {
        var warnings = MemoryWarnings.Evaluate(System(commitCharge: 22 * GB), []);
        Assert.Contains(warnings, w => w.Kind == MemoryWarningKind.CommitNearLimit && w.Bytes == 22 * GB);

        Assert.DoesNotContain(MemoryWarnings.Evaluate(System(commitCharge: 20 * GB), []),
            w => w.Kind == MemoryWarningKind.CommitNearLimit);
    }

    [Fact]
    public void Does_not_warn_about_commit_when_the_limit_is_unknown()
    {
        var system = System() with { CommitChargeBytes = 0, CommitLimitBytes = 0 };

        Assert.DoesNotContain(MemoryWarnings.Evaluate(system, []), w => w.Kind == MemoryWarningKind.CommitNearLimit);
    }

    [Fact]
    public void Warns_when_the_non_paged_pool_is_large()
    {
        var bytes = 12 * GB / 10;
        var warnings = MemoryWarnings.Evaluate(System(nonPaged: bytes), []);

        Assert.Contains(warnings, w => w.Kind == MemoryWarningKind.DriverLeak && w.Bytes == bytes);
    }

    [Fact]
    public void Warns_when_the_non_paged_pool_keeps_growing()
    {
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var series = Enumerable.Range(0, 180)
            .Select(i => new MemorySample(start.AddMinutes(i), 300 * MB + 300 * MB * i / 179))
            .ToList();

        var warnings = MemoryWarnings.Evaluate(System(nonPaged: 600 * MB), series);

        Assert.Single(warnings, w => w.Kind == MemoryWarningKind.DriverLeak);
    }
}

public class MemoryMonitorTests
{
    private const long Gb = 1L << 30;
    private const string LeakerPath = @"C:\Apps\leaker.exe";
    private static readonly string LeakerId = LeakerPath.ToLowerInvariant();

    private static ProcessMemory Proc(int id, string path, long bytes) =>
        new(id, 0, Path.GetFileName(path), path, 1, bytes, bytes, TimeSpan.Zero, false);

    [Fact]
    public void Records_history_at_most_once_a_minute()
    {
        var clock = new FakeTimeProvider();
        var reader = new FakeMemoryReader { Processes = new([Proc(1, LeakerPath, Gb)], 0) };
        var monitor = new MemoryMonitor(reader, clock);

        for (var s = 0; s < 180; s += 2)
        {
            monitor.Sample();
            clock.Advance(TimeSpan.FromSeconds(2));
        }

        Assert.Equal(3, monitor.History.Series(LeakerId).Count);
    }

    [Fact]
    public void Records_history_when_the_timer_fires_a_little_early()
    {
        var clock = new FakeTimeProvider();
        var t0 = clock.UtcNow;
        var reader = new FakeMemoryReader { Processes = new([Proc(1, LeakerPath, Gb)], 0) };
        var monitor = new MemoryMonitor(reader, clock);

        foreach (var seconds in new[] { 0, 60.05, 119.98 })
        {
            clock.UtcNow = t0.AddSeconds(seconds);
            monitor.Sample();
        }

        Assert.Equal(3, monitor.History.Series(LeakerId).Count);
    }

    [Fact]
    public void Starts_a_new_history_when_the_clock_goes_back()
    {
        var clock = new FakeTimeProvider();
        var minute = 0;
        var reader = new FakeMemoryReader
        {
            ProcessesFactory = () => new([Proc(1, LeakerPath, Gb + Gb * minute / 180)], 0),
        };
        var monitor = new MemoryMonitor(reader, clock);

        MemorySnapshot? last = null;
        for (minute = 0; minute <= 180; minute++)
        {
            last = monitor.Sample();
            clock.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.NotEmpty(last!.Suspects);

        clock.Advance(TimeSpan.FromHours(-2));
        var afterJump = monitor.Sample();

        Assert.Single(monitor.History.Series(LeakerId));
        Assert.Empty(afterJump.Suspects);

        clock.Advance(TimeSpan.FromMinutes(1));
        monitor.Sample();
        clock.Advance(TimeSpan.FromMinutes(1));
        monitor.Sample();

        Assert.Equal(3, monitor.History.Series(LeakerId).Count);
    }

    [Fact]
    public void Keeps_the_history_when_a_read_returns_no_processes()
    {
        var clock = new FakeTimeProvider();
        var reader = new FakeMemoryReader { Processes = new([Proc(1, LeakerPath, Gb)], 0) };
        var monitor = new MemoryMonitor(reader, clock);

        monitor.Sample();
        clock.Advance(TimeSpan.FromMinutes(1));
        reader.Processes = new([], 0);
        monitor.Sample();
        clock.Advance(TimeSpan.FromMinutes(1));
        reader.Processes = new([Proc(1, LeakerPath, Gb)], 0);
        monitor.Sample();

        Assert.Equal(2, monitor.History.Series(LeakerId).Count);
    }

    [Fact]
    public void Reports_a_leaking_app_as_a_suspect()
    {
        var clock = new FakeTimeProvider();
        var minute = 0;
        var reader = new FakeMemoryReader
        {
            ProcessesFactory = () => new([Proc(1, LeakerPath, Gb + Gb * minute / 180)], 0),
        };
        var monitor = new MemoryMonitor(reader, clock);

        MemorySnapshot? last = null;
        for (minute = 0; minute <= 180; minute++)
        {
            last = monitor.Sample();
            clock.Advance(TimeSpan.FromMinutes(1));
        }

        LeakSuspect suspect = Assert.Single(last!.Suspects);
        Assert.Equal(LeakerId, suspect.AppId);
        Assert.Equal("leaker", suspect.DisplayName);
    }

    [Fact]
    public void Keeps_a_suspect_tracked_outside_the_top_50()
    {
        var clock = new FakeTimeProvider();
        var minute = 0;
        var reader = new FakeMemoryReader
        {
            ProcessesFactory = () =>
            {
                var list = new List<ProcessMemory> { Proc(1, LeakerPath, Gb + Gb * minute / 180) };
                if (minute >= 150)
                {
                    for (var i = 0; i < 60; i++)
                        list.Add(Proc(100 + i, $@"C:\Big\big{i}.exe", 4 * Gb));
                }

                return new(list, 0);
            },
        };
        var monitor = new MemoryMonitor(reader, clock);

        MemorySnapshot? last = null;
        for (minute = 0; minute < 180; minute++)
        {
            last = monitor.Sample();
            clock.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.Contains(last!.Suspects, s => s.AppId == LeakerId);
        Assert.Equal(180, monitor.History.Series(LeakerId).Count);
    }

    /// <summary>
    /// Minute by minute, the minute of the first sample that reports the leaker. Another app is there from minute 0, so
    /// the analyses run at minutes 0, 10, 20 and so on; the leaker appears at minute 5 and grows for two hours, so a
    /// per-minute analysis first reports it at minute 125.
    /// </summary>
    private static (int FirstReport, int HistoryCount) FirstLeakReport(TimeSpan? analysisInterval)
    {
        var clock = new FakeTimeProvider();
        var minute = 0;
        var reader = new FakeMemoryReader
        {
            ProcessesFactory = () =>
            {
                var list = new List<ProcessMemory> { Proc(1, @"C:\Apps\steady.exe", Gb) };
                if (minute >= 5)
                    list.Add(Proc(2, LeakerPath, Gb + Gb * (minute - 5) / 120));
                return new(list, 0);
            },
        };
        var monitor = new MemoryMonitor(reader, clock, analysisInterval);

        var first = -1;
        for (minute = 0; minute <= 140; minute++)
        {
            var snapshot = monitor.Sample();
            if (first < 0 && snapshot.Suspects.Any(s => s.AppId == LeakerId))
                first = minute;
            clock.Advance(TimeSpan.FromMinutes(1));
        }

        return (first, monitor.History.Series(LeakerId).Count);
    }

    [Fact]
    public void Recomputes_suspects_only_when_the_analysis_interval_has_passed()
    {
        var (first, history) = FirstLeakReport(TimeSpan.FromMinutes(10));

        Assert.Equal(130, first);
        Assert.Equal(136, history); // The history still records every minute (5 to 140).
    }

    [Fact]
    public void Analyses_every_minute_by_default()
    {
        var (first, history) = FirstLeakReport(analysisInterval: null);

        Assert.Equal(125, first);
        Assert.Equal(136, history);
    }

    [Fact]
    public void A_diagnostic_seed_fills_a_full_day_for_the_apps_of_the_first_sample()
    {
        var clock = new FakeTimeProvider();
        var reader = new FakeMemoryReader { Processes = new([Proc(1, LeakerPath, Gb), Proc(2, @"C:\Apps\other.exe", Gb / 2)], 0) };
        var monitor = new MemoryMonitor(reader, clock);

        var first = monitor.Sample();
        monitor.SeedForDiagnostics(first);

        var series = monitor.History.Series(LeakerId);
        Assert.Equal(MemoryHistory.Capacity, series.Count);
        Assert.Equal(first.AtUtc, series[^1].AtUtc);
        Assert.Equal(first.AtUtc.AddMinutes(-(MemoryHistory.Capacity - 1)), series[0].AtUtc);
        Assert.All(series, s => Assert.InRange(s.Bytes, Gb * 99 / 100, Gb * 101 / 100));
        Assert.Equal(MemoryHistory.Capacity, monitor.History.Series(@"c:\apps\other.exe").Count);
        Assert.Equal(MemoryHistory.Capacity, monitor.History.NonPagedPool.Count);

        // The next minute records as usual on top of the seed.
        clock.Advance(TimeSpan.FromMinutes(1));
        monitor.Sample();
        Assert.Equal(first.AtUtc.AddMinutes(1), monitor.History.Series(LeakerId)[^1].AtUtc);
    }

    [Fact]
    public void Passes_on_unreadable_processes_and_warnings()
    {
        var reader = new FakeMemoryReader { Processes = new([Proc(1, LeakerPath, Gb)], 7) };
        reader.System = reader.System with { CommitChargeBytes = 23 * Gb, CommitLimitBytes = 24 * Gb };
        var monitor = new MemoryMonitor(reader, new FakeTimeProvider());

        var snapshot = monitor.Sample();

        Assert.Equal(7, snapshot.UnreadableProcesses);
        Assert.Contains(snapshot.Warnings, w => w.Kind == MemoryWarningKind.CommitNearLimit);
    }
}
