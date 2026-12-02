using System.Diagnostics.CodeAnalysis;
using Clearloft.Memory;

namespace Clearloft.Agent.Contracts;

/// <summary>Gets the memory view for the Memory view of the window.</summary>
public interface IMemoryViewSource
{
    /// <summary>
    /// Gets the view from the agent, or live numbers from this process when no agent answers. While the agent warms up
    /// (it answers without a fresh view), the result has the agent's stale view, or no view at all.
    /// </summary>
    Task<MemoryViewResult> GetAsync(CancellationToken ct);
}

/// <summary>A memory view and where it came from.</summary>
/// <param name="View">The view, or null while the agent warms up and has no view yet (show "loading").</param>
/// <param name="FromAgent">True when the tray agent answered; false when the window sampled the view (no history).</param>
/// <param name="IsStale">True when the agent's view is more than <see cref="MemoryViewSource.StaleAfter"/> old.</param>
public sealed record MemoryViewResult(MemoryView? View, bool FromAgent, bool IsStale);

/// <summary>
/// Asks the agent for the memory view. Without an answer, it samples a local <see cref="MemoryMonitor"/>
/// and returns a view without history. An agent that answers without a fresh view is warming up (it has just entered
/// the 2-second mode): the source asks once more after <see cref="WarmUpRetryDelay"/> and never falls back for it.
/// Call it from one caller at a time.
/// </summary>
public sealed class MemoryViewSource : IMemoryViewSource, IDisposable
{
    /// <summary>A view of the agent older than this counts as stale.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(5);

    /// <summary>How long the source waits before it asks a warming-up agent once more.</summary>
    public static readonly TimeSpan WarmUpRetryDelay = TimeSpan.FromMilliseconds(400);

    private readonly Func<CancellationToken, Task<AgentResponse?>> _ask;
    private readonly Func<IMemoryReader> _localReader;
    private readonly TimeProvider _time;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private IMemoryReader? _reader;
    private MemoryMonitor? _monitor;

    /// <param name="client">The pipe client of the agent.</param>
    /// <param name="localReader">Makes the reader for the fallback; called once, on the first fallback.</param>
    /// <param name="time">The clock.</param>
    public MemoryViewSource(AgentClient client, Func<IMemoryReader> localReader, TimeProvider time)
        : this(ct => client.SendAsync(AgentCommands.MemorySnapshot, ct), localReader, time)
    {
    }

    /// <param name="delay">Waits before the retry; null waits for real.</param>
    internal MemoryViewSource(
        Func<CancellationToken, Task<AgentResponse?>> ask,
        Func<IMemoryReader> localReader,
        TimeProvider time,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _ask = ask;
        _localReader = localReader;
        _time = time;
        _delay = delay ?? Task.Delay;
    }

    /// <inheritdoc />
    public async Task<MemoryViewResult> GetAsync(CancellationToken ct)
    {
        var reply = await _ask(ct).ConfigureAwait(false);
        if (reply is { Ok: true })
        {
            if (IsFresh(reply.Memory))
            {
                return new MemoryViewResult(reply.Memory, FromAgent: true, IsStale: false);
            }

            // Warming up: the agent has no view yet, or an old one from before it entered the 2-second mode.
            await _delay(WarmUpRetryDelay, ct).ConfigureAwait(false);
            var retry = await _ask(ct).ConfigureAwait(false);
            if (retry is { Ok: true } && IsFresh(retry.Memory))
            {
                return new MemoryViewResult(retry.Memory, FromAgent: true, IsStale: false);
            }

            var last = (retry is { Ok: true } ? retry.Memory : null) ?? reply.Memory;
            return new MemoryViewResult(last, FromAgent: true, IsStale: last is not null);
        }

        // The monitor is not thread-safe and the read can take a while: sample off the caller's thread.
        var local = await Task.Run(SampleLocal, ct).ConfigureAwait(false);
        return new MemoryViewResult(local, FromAgent: false, IsStale: false);
    }

    private bool IsFresh([NotNullWhen(true)] MemoryView? view) =>
        view is not null && _time.GetUtcNow().UtcDateTime - view.AtUtc <= StaleAfter;

    private MemoryView SampleLocal()
    {
        if (_monitor is null)
        {
            _reader = _localReader();
            _monitor = new MemoryMonitor(_reader, _time);
        }

        // An empty history gives trends of -1: the local monitor has only a few minutes of samples.
        return MemoryViewBuilder.Build(_monitor.Sample(), new MemoryHistory(), hasHistory: false);
    }

    /// <summary>Disposes the local reader, when one was made.</summary>
    public void Dispose() => (_reader as IDisposable)?.Dispose();
}
