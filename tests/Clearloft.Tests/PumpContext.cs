namespace Clearloft.Tests;

/// <summary>
/// A synchronization context for one thread, with a queue that the test runs by hand. It installs itself on the
/// current thread. Everything that the code under test posts waits in the queue until <see cref="Settle"/>, so a test
/// has the one-thread order of a UI thread and no timing.
/// </summary>
internal sealed class PumpContext : SynchronizationContext, IDisposable
{
    private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly SynchronizationContext? _previous = Current;
    private readonly int _threadId = Environment.CurrentManagedThreadId;

    public PumpContext() => SetSynchronizationContext(this);

    public override void Post(SendOrPostCallback d, object? state)
    {
        lock (_queue)
        {
            _queue.Enqueue((d, state));
        }
    }

    public override void Send(SendOrPostCallback d, object? state) => d(state);

    /// <summary>Runs the queued work, and the work that it queues, until the queue is empty.</summary>
    public void Settle()
    {
        Assert.Equal(_threadId, Environment.CurrentManagedThreadId);
        while (true)
        {
            (SendOrPostCallback Callback, object? State) item;
            lock (_queue)
            {
                if (!_queue.TryDequeue(out item))
                {
                    return;
                }
            }

            item.Callback(item.State);
        }
    }

    public void Dispose() => SetSynchronizationContext(_previous);
}
