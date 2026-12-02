using Clearloft.Memory;

namespace Clearloft.Agent.Contracts;

/// <summary>Gets the memory view for the Memory view of the window.</summary>
public interface IMemoryViewSource
{
    /// <summary>Gets the view from the agent, or live numbers from this process when no agent answers.</summary>
    Task<MemoryViewResult> GetAsync(CancellationToken ct);
}

/// <summary>A memory view and where it came from.</summary>
/// <param name="FromAgent">True when the tray agent made the view; false when the window sampled it (no history).</param>
/// <param name="IsStale">True when the agent's view is more than <see cref="MemoryViewSource.StaleAfter"/> old.</param>
public sealed record MemoryViewResult(MemoryView View, bool FromAgent, bool IsStale);

/// <summary>
/// Asks the agent for the memory view. Without an answer, it samples a local <see cref="MemoryMonitor"/>
/// and returns a view without history. Call it from one caller at a time.
/// </summary>
public sealed class MemoryViewSource : IMemoryViewSource, IDisposable
{
    /// <summary>A view of the agent older than this counts as stale.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(5);

    private readonly Func<CancellationToken, Task<AgentResponse?>> _ask;
    private readonly Func<IMemoryReader> _localReader;
    private readonly TimeProvider _time;
    private IMemoryReader? _reader;
    private MemoryMonitor? _monitor;

    /// <param name="client">The pipe client of the agent.</param>
    /// <param name="localReader">Makes the reader for the fallback; called once, on the first fallback.</param>
    /// <param name="time">The clock.</param>
    public MemoryViewSource(AgentClient client, Func<IMemoryReader> localReader, TimeProvider time)
        : this(ct => client.SendAsync(AgentCommands.MemorySnapshot, ct), localReader, time)
    {
    }

    internal MemoryViewSource(Func<CancellationToken, Task<AgentResponse?>> ask, Func<IMemoryReader> localReader, TimeProvider time)
    {
        _ask = ask;
        _localReader = localReader;
        _time = time;
    }

    /// <inheritdoc />
    public async Task<MemoryViewResult> GetAsync(CancellationToken ct)
    {
        var reply = await _ask(ct).ConfigureAwait(false);
        if (reply is { Ok: true, Memory: { } view })
        {
            var stale = _time.GetUtcNow().UtcDateTime - view.AtUtc > StaleAfter;
            return new MemoryViewResult(view, FromAgent: true, stale);
        }

        // The monitor is not thread-safe and the read can take a while: sample off the caller's thread.
        var local = await Task.Run(SampleLocal, ct).ConfigureAwait(false);
        return new MemoryViewResult(local, FromAgent: false, IsStale: false);
    }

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
