namespace Clearloft.Core;

/// <summary>The reasons to stop reading a followed folder for a while. The follow reads again when none is left.</summary>
[Flags]
public enum FollowPause
{
    None = 0,

    /// <summary>The window is hidden or minimized.</summary>
    Hidden = 1,

    /// <summary>A scan, a refresh or a delete is running.</summary>
    Busy = 2,
}

/// <summary>
/// Reads one folder again and again, so the user can watch its space on disk change. It reads at once, then waits and
/// reads again. A pause stops the read that runs and holds the next one. Only one read runs at a time.
/// </summary>
/// <remarks>
/// Use it from one thread, normally the UI thread: it keeps the caller's context, so <paramref name="read"/> and
/// <see cref="SetPaused"/> run on that thread. <paramref name="read"/> applies its result before it returns. It
/// throws <see cref="OperationCanceledException"/> when its token is cancelled, or when it discards its own result
/// (for example, a full refresh replaced the tree). The follow then tries again after the normal wait.
/// </remarks>
public sealed class FolderFollow(TimeProvider time, Func<CancellationToken, Task<FolderReadOutcome>> read)
{
    private static readonly TimeSpan MinimumWait = TimeSpan.FromSeconds(2);

    private FollowPause _reasons;

    /// <summary>The token of the read that runs, or null.</summary>
    private CancellationTokenSource? _readCts;

    /// <summary>The token of the wait that runs, or null. A pause or a resume ends the wait.</summary>
    private CancellationTokenSource? _waitCts;

    /// <summary>True from a resume until the next read starts: the next read must not wait.</summary>
    private bool _readAtOnce;

    private TimeSpan _lastRead;

    /// <summary>How long to wait after a read that took <paramref name="lastRead"/>: at least 2 s, else 5 times as long.</summary>
    public static TimeSpan NextDelay(TimeSpan lastRead) => lastRead * 5 > MinimumWait ? lastRead * 5 : MinimumWait;

    /// <summary>
    /// Follows the folder until it is removed (the task then ends normally) or <paramref name="ct"/> is cancelled
    /// (the task then ends with <see cref="OperationCanceledException"/>).
    /// </summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (_reasons != FollowPause.None)
            {
                await WaitAsync(Timeout.InfiniteTimeSpan, ct);
                continue;
            }

            _readAtOnce = false;
            FolderReadOutcome? outcome = await ReadOnceAsync(ct);
            if (outcome == FolderReadOutcome.Removed)
            {
                return;
            }

            // A cancelled read ends here. A pause holds the loop at the top. A resume, meanwhile, reads at once.
            if (_reasons == FollowPause.None && !_readAtOnce)
            {
                await WaitAsync(NextDelay(_lastRead), ct);
            }
        }
    }

    /// <summary>
    /// Sets or clears one reason to pause. A pause stops the read that runs and the wait. When the last reason ends,
    /// the follow reads at once, after the stopped read has ended.
    /// </summary>
    public void SetPaused(FollowPause reason, bool paused)
    {
        FollowPause before = _reasons;
        _reasons = paused ? _reasons | reason : _reasons & ~reason;
        if (_reasons == before)
        {
            return;
        }

        // The wait ends first: a cancel can run the loop at once, and the loop must not find a read that is closing.
        if (_reasons == FollowPause.None)
        {
            _readAtOnce = true;
        }

        _waitCts?.Cancel();
        if (_reasons != FollowPause.None)
        {
            _readCts?.Cancel();
        }
    }

    /// <summary>Runs one read. The result is null when the read was cancelled and the outer token is still alive.</summary>
    private async Task<FolderReadOutcome?> ReadOnceAsync(CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _readCts = cts;
        long start = time.GetTimestamp();
        try
        {
            return await read(cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            // A read that was cancelled or discarded took time too: the next wait counts it.
            _lastRead = time.GetElapsedTime(start);
            _readCts = null;
        }
    }

    /// <summary>Waits for the time, a pause or a resume. Only the outer token makes it throw.</summary>
    private async Task WaitAsync(TimeSpan delay, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _waitCts = cts;
        try
        {
            await Task.Delay(delay, time, cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // A pause or a resume ended the wait: the loop decides what comes next.
        }
        finally
        {
            _waitCts = null;
        }
    }
}
