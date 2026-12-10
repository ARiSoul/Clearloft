using Clearloft.Core;

namespace Clearloft.App.ViewModels;

/// <summary>
/// Reads one folder again and puts the result into the shown tree. It changes the tree only when nothing else uses it.
/// One read runs at a time: a new one cancels the old one. Use it on the UI thread only. This type has no UI
/// dependency: the tests compile it directly.
/// </summary>
/// <param name="read">Reads a folder off the UI thread: the path of the scanned root, the path of the folder, a token.</param>
/// <param name="shownRoot">The root of the shown tree, or null when there is none.</param>
/// <param name="isBusy">True while a scan or a file operation runs: both can use the tree off the UI thread.</param>
/// <param name="runningTreeReader">A task that reads the tree off the UI thread and has not ended, or null.</param>
public sealed class FolderUpdater(
    Func<string, string, CancellationToken, Task<FolderRead>> read,
    Func<DirectoryNode?> shownRoot,
    Func<bool> isBusy,
    Func<Task?> runningTreeReader)
{
    private CancellationTokenSource? _cts;

    /// <summary>Discards the read that runs, if any. Call it when a scan or a file operation starts.</summary>
    public void Cancel() => _cts?.Cancel();

    /// <param name="path">The full path of a folder of the tree, with the names as the tree has them.</param>
    /// <param name="changed">
    /// Runs in the same step as the change of the tree: it must show the new tree everywhere. The change is null when the
    /// folder was read and is the same as before: the tree then keeps all its folders.
    /// </param>
    /// <returns>
    /// What the read found. A folder that is not in the tree is <see cref="FolderReadOutcome.Removed"/>, also when it is
    /// on the disk: it is not part of this scan.
    /// </returns>
    /// <exception cref="OperationCanceledException">
    /// The read was discarded and changed nothing: it was cancelled, a newer read, a scan or a file operation started,
    /// or the tree was replaced. It is thrown at once: a read that hangs on a lost network share ends later, unused.
    /// </exception>
    public async Task<FolderReadOutcome> UpdateAsync(string path, Action<TreeChange?> changed, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (shownRoot() is not { } root || isBusy())
        {
            throw new OperationCanceledException();
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        CancellationTokenSource? previous = _cts;
        _cts = cts;
        try
        {
            // After the new source is in place: the caller of the old read can continue inside this call and start
            // another read, which then cancels this one.
            previous?.Cancel();
            cts.Token.ThrowIfCancellationRequested();
            if (TreePath.FindExact(root, path) is null)
            {
                return FolderReadOutcome.Removed;
            }

            Task<FolderRead> reading = read(root.GetFullPath(), path, cts.Token);
            ObserveError(reading);
            FolderRead result = await reading.WaitAsync(cts.Token);

            // A loop: another reader can start during each wait.
            while (runningTreeReader() is { } reader)
            {
                // WhenAny does not throw when the reader failed: that error is not one of this read.
                await Task.WhenAny(reader).WaitAsync(cts.Token);
            }

            // From here to the end there is no await: nothing can start to read the tree before the change is done.
            cts.Token.ThrowIfCancellationRequested();
            if (isBusy() || !ReferenceEquals(shownRoot(), root))
            {
                throw new OperationCanceledException();
            }

            // By path and only now: the tree can have changed during the read. By the exact names: the result of "Foo" must
            // not change "foo", which can be another folder.
            if (TreePath.FindExact(root, path) is not { } target)
            {
                return FolderReadOutcome.Removed;
            }

            if (result is { Outcome: FolderReadOutcome.Updated, Fresh: { } fresh } && TreeEditor.HasSameContent(target, fresh))
            {
                changed(null);
            }
            else if (TreeEditor.Apply(target, result))
            {
                changed(new TreeChange(target, isRemoved: result.Outcome == FolderReadOutcome.Removed));
            }

            return result.Outcome;
        }
        finally
        {
            if (_cts == cts)
            {
                _cts = null;
            }
        }
    }

    /// <summary>A cancelled read can fail after nobody waits for it any more. That error has no use.</summary>
    private static void ObserveError(Task reading) => _ = reading.ContinueWith(
        static t => _ = t.Exception,
        CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
        TaskScheduler.Default);
}
