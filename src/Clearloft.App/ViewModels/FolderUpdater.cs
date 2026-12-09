using Clearloft.Core;

namespace Clearloft.App.ViewModels;

/// <summary>
/// Reads one folder again and puts the result into the shown tree. It changes the tree only when nothing else uses it.
/// One read runs at a time: a new one cancels the old one. Use it on the UI thread only. This type has no UI
/// dependency: the tests compile it directly.
/// </summary>
/// <param name="read">Reads the folder with this path off the UI thread.</param>
/// <param name="shownRoot">The root of the shown tree, or null when there is none.</param>
/// <param name="isBusy">True while a scan or a file operation runs: both can use the tree off the UI thread.</param>
/// <param name="runningTreeReader">A task that reads the tree off the UI thread and has not ended, or null.</param>
public sealed class FolderUpdater(
    Func<string, CancellationToken, Task<FolderRead>> read,
    Func<DirectoryNode?> shownRoot,
    Func<bool> isBusy,
    Func<Task?> runningTreeReader)
{
    private CancellationTokenSource? _cts;

    /// <summary>Discards the read that runs, if any. Call it when a scan or a file operation starts.</summary>
    public void Cancel() => _cts?.Cancel();

    /// <param name="changed">Runs in the same step as the change of the tree: it must show the new tree everywhere.</param>
    /// <exception cref="OperationCanceledException">
    /// The read was discarded and changed nothing: it was cancelled, a newer read, a scan or a file operation started,
    /// the tree was replaced, or the folder exists but is not in the tree.
    /// </exception>
    public async Task<FolderReadOutcome> UpdateAsync(string path, Action changed, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (shownRoot() is not { } root || isBusy())
        {
            throw new OperationCanceledException();
        }

        _cts?.Cancel();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _cts = cts;
        try
        {
            FolderRead result = await read(path, cts.Token);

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

            switch (TreeEditor.Apply(root, path, result))
            {
                case FolderChange.Changed:
                    changed();
                    break;
                case FolderChange.NotInTree:
                    throw new OperationCanceledException();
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
}
