using Clearloft.Agent.Contracts;
using Clearloft.Memory;

namespace Clearloft.Tests;

public sealed class MemoryViewSourceTests
{
    private static ProcessMemory Process(int id, string name, long privateBytes) =>
        new(id, 0, name, @"C:\apps\" + name, 1, privateBytes, privateBytes, TimeSpan.Zero, false);

    private static FakeMemoryReader Reader() => new()
    {
        Processes = new ProcessReadResult([Process(1, "a.exe", 300), Process(2, "b.exe", 200)], 0),
    };

    private static MemoryView ViewAt(DateTime atUtc) => new(
        atUtc, Reader().System, [], 0, [], HasHistory: true);

    private static AgentResponse Ok(MemoryView? view) => new(true, 1, "9.9.9", Memory: view);

    private static MemoryViewSource Source(AgentResponse? reply, FakeTimeProvider time, Func<IMemoryReader>? reader = null) =>
        new(_ => Task.FromResult(reply), reader ?? (() => Reader()), time, (_, _) => Task.CompletedTask);

    /// <summary>A source whose agent gives <paramref name="replies"/> in turn (the last one again after the end).</summary>
    private static MemoryViewSource Source(AgentResponse?[] replies, FakeTimeProvider time, Func<IMemoryReader> reader, List<TimeSpan> delays)
    {
        var next = 0;
        return new(
            _ => Task.FromResult(replies[Math.Min(next++, replies.Length - 1)]),
            reader,
            time,
            (delay, _) => { delays.Add(delay); return Task.CompletedTask; });
    }

    private static Func<IMemoryReader> NoLocalReader() => () => throw new InvalidOperationException("The local reader must not be made.");

    [Fact]
    public async Task Uses_the_agents_view_when_it_answers()
    {
        var time = new FakeTimeProvider();
        var view = ViewAt(time.GetUtcNow().UtcDateTime);
        using var source = Source(Ok(view), time);

        var result = await source.GetAsync(CancellationToken.None);

        Assert.True(result.FromAgent);
        Assert.False(result.IsStale);
        Assert.Same(view, result.View);
    }

    [Fact]
    public async Task Marks_an_old_agent_view_as_stale()
    {
        var time = new FakeTimeProvider();
        var view = ViewAt(time.GetUtcNow().UtcDateTime - TimeSpan.FromSeconds(6));
        using var source = Source(Ok(view), time);

        var result = await source.GetAsync(CancellationToken.None);

        Assert.True(result.FromAgent);
        Assert.True(result.IsStale);
    }

    [Fact]
    public async Task Falls_back_to_live_numbers_without_an_agent()
    {
        using var source = Source(null, new FakeTimeProvider());

        var result = await source.GetAsync(CancellationToken.None);

        Assert.False(result.FromAgent);
        Assert.False(result.IsStale);
        Assert.NotNull(result.View);
        Assert.False(result.View.HasHistory);
        Assert.NotEmpty(result.View.Apps);
        Assert.All(result.View.Apps, a => Assert.All(a.Trend, v => Assert.Equal(-1, v)));
    }

    [Fact]
    public async Task Reports_loading_while_the_agent_has_no_view_yet()
    {
        var delays = new List<TimeSpan>();
        using var source = Source([Ok(null)], new FakeTimeProvider(), NoLocalReader(), delays);

        var result = await source.GetAsync(CancellationToken.None);

        Assert.True(result.FromAgent);
        Assert.False(result.IsStale);
        Assert.Null(result.View);
        Assert.Equal([MemoryViewSource.WarmUpRetryDelay], delays);
    }

    [Fact]
    public async Task Asks_again_when_the_agent_has_no_view_yet()
    {
        var time = new FakeTimeProvider();
        var view = ViewAt(time.GetUtcNow().UtcDateTime);
        var delays = new List<TimeSpan>();
        using var source = Source([Ok(null), Ok(view)], time, NoLocalReader(), delays);

        var result = await source.GetAsync(CancellationToken.None);

        Assert.True(result.FromAgent);
        Assert.False(result.IsStale);
        Assert.Same(view, result.View);
        Assert.Single(delays);
    }

    [Fact]
    public async Task Asks_again_when_the_agents_view_is_stale()
    {
        var time = new FakeTimeProvider();
        var old = ViewAt(time.GetUtcNow().UtcDateTime - TimeSpan.FromSeconds(6));
        var fresh = ViewAt(time.GetUtcNow().UtcDateTime);
        var delays = new List<TimeSpan>();
        using var source = Source([Ok(old), Ok(fresh)], time, NoLocalReader(), delays);

        var result = await source.GetAsync(CancellationToken.None);

        Assert.True(result.FromAgent);
        Assert.False(result.IsStale);
        Assert.Same(fresh, result.View);
    }

    [Fact]
    public async Task Keeps_the_stale_view_when_the_retry_has_none()
    {
        var time = new FakeTimeProvider();
        var old = ViewAt(time.GetUtcNow().UtcDateTime - TimeSpan.FromSeconds(6));
        var delays = new List<TimeSpan>();
        using var source = Source([Ok(old), Ok(null)], time, NoLocalReader(), delays);

        var result = await source.GetAsync(CancellationToken.None);

        Assert.True(result.FromAgent);
        Assert.True(result.IsStale);
        Assert.Same(old, result.View);
    }

    [Fact]
    public async Task Falls_back_when_the_agent_answers_not_ok()
    {
        var reply = new AgentResponse(false, 1, "9.9.9", Error: "no", Memory: ViewAt(DateTime.UtcNow));
        using var source = Source(reply, new FakeTimeProvider());

        var result = await source.GetAsync(CancellationToken.None);

        Assert.False(result.FromAgent);
    }

    [Fact]
    public async Task Reuses_one_local_monitor()
    {
        var created = 0;
        using var source = Source(null, new FakeTimeProvider(), () => { created++; return Reader(); });

        await source.GetAsync(CancellationToken.None);
        await source.GetAsync(CancellationToken.None);

        Assert.Equal(1, created);
    }
}
