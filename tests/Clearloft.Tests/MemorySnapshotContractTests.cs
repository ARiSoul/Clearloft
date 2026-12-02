using System.Text.Json;
using Clearloft.Agent.Contracts;
using Clearloft.Memory;

namespace Clearloft.Tests;

public sealed class MemorySnapshotContractTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Downsamples_a_full_day_into_48_buckets()
    {
        var series = new List<MemorySample>();
        for (var m = 0; m < 1440; m++)
            series.Add(new MemorySample(Now.AddHours(-24).AddMinutes(m), m));

        var result = TrendSampler.Downsample(series, Now);

        Assert.Equal(48, result.Length);
        for (var i = 0; i < 48; i++)
            Assert.Equal(30L * i + 29, result[i]);
    }

    [Fact]
    public void Marks_empty_buckets_with_minus_one()
    {
        var series = new List<MemorySample>();
        for (var m = 0; m < 120; m++)
            series.Add(new MemorySample(Now.AddHours(-2).AddMinutes(m), 1000 + m));

        var result = TrendSampler.Downsample(series, Now);

        Assert.All(result.Take(44), v => Assert.Equal(-1, v));
        Assert.All(result.Skip(44), v => Assert.NotEqual(-1, v));
    }

    [Fact]
    public void Ignores_samples_older_than_the_span()
    {
        var series = new[] { new MemorySample(Now.AddHours(-25), 5000) };

        var result = TrendSampler.Downsample(series, Now);

        Assert.Equal(48, result.Length);
        Assert.All(result, v => Assert.Equal(-1, v));
    }

    [Fact]
    public async Task A_full_snapshot_round_trips_and_stays_small()
    {
        var apps = new List<AppMemoryView>();
        for (var i = 0; i < 50; i++)
        {
            var trend = new long[TrendSampler.Points];
            for (var p = 0; p < trend.Length; p++)
                trend[p] = p % 5 == 0 ? -1 : 100_000_000L + i * 1_000_000L + p * 10_000L;
            apps.Add(new AppMemoryView(
                "app-" + i,
                "App \"" + i + "\" é 中",
                i % 2 == 0 ? @"C:\Program Files\App " + i + @"\app.exe" : null,
                i + 1,
                3_000_000_000L - i,
                2_000_000_000L - i,
                i % 3 == 0 ? new LeakTrend(Now.AddHours(-3), 500_000_000L, 1.5e8) : null,
                trend));
        }

        var system = new SystemMemory(
            16_000_000_000, 4_000_000_000, 12_000_000_000, 20_000_000_000,
            300_000_000, 200_000_000, 1_000_000_000, null, 500_000_000, 800_000_000, 1.5);
        var view = new MemoryView(
            Now, system, apps, 3,
            [new MemoryWarning(MemoryWarningKind.CommitNearLimit, 19_000_000_000)], true);
        var response = new AgentResponse(true, AgentProtocol.Version, "0.3.0", Memory: view);

        var stream = new MemoryStream();
        await AgentFraming.WriteAsync(stream, response, AgentProtocol.ResponseInfo, CancellationToken.None);
        Assert.True(stream.Length < 64 * 1024, "Frame size: " + stream.Length);
        stream.Position = 0;
        var read = await AgentFraming.ReadAsync(stream, AgentProtocol.ResponseInfo, CancellationToken.None);

        var actual = read!.Memory!;
        Assert.Equal(view.AtUtc, actual.AtUtc);
        Assert.Equal(view.System, actual.System);
        Assert.Equal(view.UnreadableProcesses, actual.UnreadableProcesses);
        Assert.Equal(view.HasHistory, actual.HasHistory);
        Assert.Equal(view.Warnings, actual.Warnings);
        Assert.Equal(apps.Count, actual.Apps.Count);
        for (var i = 0; i < apps.Count; i++)
        {
            var e = apps[i];
            var a = actual.Apps[i];
            Assert.Equal(e.Id, a.Id);
            Assert.Equal(e.Name, a.Name);
            Assert.Equal(e.Path, a.Path);
            Assert.Equal(e.ProcessCount, a.ProcessCount);
            Assert.Equal(e.PrivateBytes, a.PrivateBytes);
            Assert.Equal(e.WorkingSetBytes, a.WorkingSetBytes);
            Assert.Equal(e.Leak, a.Leak);
            Assert.Equal(e.Trend, a.Trend);
        }
    }

    [Fact]
    public void Warning_kinds_are_written_as_strings()
    {
        var system = new SystemMemory(1, 1, 1, 1, 1, 1, null, null, null, null, null);
        var view = new MemoryView(
            Now, system, [], 0,
            [new MemoryWarning(MemoryWarningKind.CommitNearLimit, 1)], false);

        var json = JsonSerializer.Serialize(view, AgentJsonContext.Default.MemoryView);

        Assert.Contains("\"commitNearLimit\"", json);
    }
}
