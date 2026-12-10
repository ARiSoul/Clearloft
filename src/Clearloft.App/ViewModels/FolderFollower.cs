using Clearloft.Core;

namespace Clearloft.App.ViewModels;

/// <summary>
/// The one follow that can run at a time: it starts, replaces and ends it, and shows each read in the bar. Use it on
/// the UI thread only. This type has no UI dependency: the tests compile it directly.
/// </summary>
public sealed class FolderFollower
{
    private readonly FollowViewModel _bar;
    private readonly TimeProvider _time;
    private readonly Func<string, CancellationToken, Task<FolderReadOutcome>> _read;
    private readonly Func<string, long> _spaceOnDisk;

    /// <summary>The follow that runs and its token, or null.</summary>
    private FolderFollow? _follow;
    private CancellationTokenSource? _cts;

    /// <summary>The reasons to pause, also while there is no follow: the next one starts with them.</summary>
    private FollowPause _paused;

    /// <param name="read">
    /// Reads the folder with this path and shows the result before it returns. See <see cref="FolderFollow"/>.
    /// </param>
    /// <param name="spaceOnDisk">The space on disk of the folder with this path, in the tree after the read.</param>
    public FolderFollower(
        FollowViewModel bar,
        TimeProvider time,
        Func<string, CancellationToken, Task<FolderReadOutcome>> read,
        Func<string, long> spaceOnDisk)
    {
        _bar = bar;
        _time = time;
        _read = read;
        _spaceOnDisk = spaceOnDisk;
        _bar.Stopped += End;
    }

    /// <summary>
    /// Raised when a follow ended: the user stopped it, another one replaced it, its folder is gone, or an unexpected
    /// error ended it.
    /// </summary>
    public event Action? Ended;

    /// <summary>
    /// Follows the folder until something ends it. It replaces the follow that runs, with a new starting point. When
    /// that one already follows this folder, nothing changes.
    /// </summary>
    public async Task FollowAsync(string path)
    {
        if (_follow is not null && string.Equals(_bar.Path, path, StringComparison.Ordinal))
        {
            return;
        }

        End();
        using var cts = new CancellationTokenSource();
        var follow = new FolderFollow(_time, ct => ReadAsync(path, ct));
        follow.SetPaused(_paused, true);
        _cts = cts;
        _follow = follow;
        _bar.Start(path);
        try
        {
            await follow.RunAsync(cts.Token);

            // The folder is gone. The bar says so until the user closes it.
            if (_follow == follow)
            {
                _bar.ReportRemoved();
                End();
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // It was stopped or replaced.
        }
        finally
        {
            // Only after an unexpected error, which goes on to the caller: the bar must not say that it still follows.
            if (_follow == follow)
            {
                Stop();
            }
        }
    }

    public void SetPaused(FollowPause reason, bool paused)
    {
        _paused = paused ? _paused | reason : _paused & ~reason;
        _follow?.SetPaused(reason, paused);
    }

    /// <summary>Ends the follow and hides the bar, also a bar that says that its folder is gone.</summary>
    public void Stop()
    {
        if (_bar.IsVisible)
        {
            _bar.StopCommand.Execute(null); // Its event ends the follow.
        }
    }

    /// <summary>For a window that closes: ends the follow without a change of the bar and without an event.</summary>
    public void Abandon()
    {
        CancellationTokenSource? cts = _cts;
        _follow = null;
        _cts = null;
        cts?.Cancel();
    }

    private void End()
    {
        if (_follow is not null)
        {
            Abandon();
            Ended?.Invoke();
        }
    }

    private async Task<FolderReadOutcome> ReadAsync(string path, CancellationToken ct)
    {
        FolderReadOutcome outcome = await _read(path, ct);

        // A stop or a pause can come between the end of the read and this step.
        ct.ThrowIfCancellationRequested();
        switch (outcome)
        {
            case FolderReadOutcome.Updated:
                _bar.Report(_spaceOnDisk(path), _time.GetLocalNow());
                break;

            case FolderReadOutcome.Unreadable:
                _bar.ReportUnreadable(_time.GetLocalNow());
                break;
        }

        return outcome;
    }
}
