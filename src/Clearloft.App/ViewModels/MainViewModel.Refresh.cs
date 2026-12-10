using Clearloft.Core;
using Clearloft.Core.Lists;
using Clearloft.Localization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Clearloft.App.ViewModels;

/// <summary>The refresh of one folder: it changes a part of the shown tree in place.</summary>
public sealed partial class MainViewModel
{
    private readonly FolderUpdater _folderUpdater;

    /// <summary>The last request for "Refresh this folder" that has not ended, or null.</summary>
    private FolderRefresh? _folderRefresh;

    /// <summary>
    /// True when the refresh or the follow of a folder changed the tree after the last full result. Largest files and
    /// Cleanup still show that result.
    /// </summary>
    [ObservableProperty]
    public partial bool AreListsOutdated { get; private set; }

    /// <summary>
    /// Reads one folder again, changes its part of the tree, and updates the rows, the search results and the Map. A
    /// new call cancels the one that runs.
    /// </summary>
    /// <param name="keepOrder">
    /// True for a follow: the rows keep their order and are updated in place. False sorts them again.
    /// </param>
    /// <returns>
    /// What the read found. A missing folder leaves the tree, but the scanned root stays. After an unreadable folder
    /// the tree is the same as before. A folder that is not in the tree is also
    /// <see cref="FolderReadOutcome.Removed"/>.
    /// </returns>
    /// <exception cref="OperationCanceledException">The read was discarded and changed nothing.</exception>
    public Task<FolderReadOutcome> ReadFolderAsync(string path, bool keepOrder, CancellationToken ct) =>
        _folderUpdater.UpdateAsync(path, keepOrder ? UpdateChangedTree : ShowChangedTree, ct);

    /// <summary>
    /// Shows the tree after a part of it changed. The folders below the changed one are new objects, so everything
    /// that points into the tree is found again by path, and nothing keeps the old folders in memory.
    /// </summary>
    private void ShowChangedTree(TreeChange? change)
    {
        if (_root is not { } root)
        {
            return;
        }

        if (change is null)
        {
            // The folder is the same as before, but a follow can have left the rows unsorted.
            CatchUpAfterFollow();
            return;
        }

        AreListsOutdated = true;
        _treeReaders.Clear(); // All have ended, and the result of a task can hold old folders.
        FolderRowsReplacing?.Invoke();
        _expanded = TreePath.LocateAll(root, _expanded);
        SwapRows(BuildRows(root, FolderOrder.For(FolderSort), _expanded, CancellationToken.None), afterSort: false);
        FolderRowsReplaced?.Invoke();

        Treemap.Update(change);
        if (IsFolderSearchActive)
        {
            TrackTreeReader(RunFolderSearchAsync(root, FolderQuery, keepUntilReady: true));
        }
    }

    private async void OnRefreshFolderRequested(string path) => await RefreshFolderAsync(path);

    /// <summary>Refreshes the folder that the user chose, and says in the status line what happened.</summary>
    private async Task RefreshFolderAsync(string path)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        if (name.Length == 0)
        {
            name = path; // A drive root.
        }

        // This request can replace one that still shows its own "Reading" text: that text is not one to go back to.
        string before = _folderRefresh is { } last && Status == last.ReadingText ? last.StatusBefore : Status;
        var refresh = new FolderRefresh(Loc.Format("Refresh_FolderReading", name), before);
        _folderRefresh = refresh;
        Status = refresh.ReadingText;
        UpdateFollowPause(); // Before the read starts: a read of the follow would cancel it.

        string status = before;
        try
        {
            status = await ReadFolderAsync(path, keepOrder: false, CancellationToken.None) switch
            {
                FolderReadOutcome.Updated => Loc.Format("Refresh_FolderDone", name, ByteSize.Format(SpaceOnDisk(path))),
                FolderReadOutcome.Removed => Loc.Format("Refresh_FolderRemoved", name),
                _ => Loc.Format("Refresh_FolderUnreadable", name),
            };
        }
        catch (OperationCanceledException)
        {
            // A newer request, a scan or a file operation took over.
        }
        finally
        {
            if (ReferenceEquals(_folderRefresh, refresh))
            {
                _folderRefresh = null;

                // A scan that started meanwhile has its own text in the status line.
                if (Status == refresh.ReadingText)
                {
                    Status = status;
                }

                UpdateFollowPause();
            }
        }
    }

    private long SpaceOnDisk(string path) =>
        _root is { } root && TreePath.Find(root, path) is { } folder ? folder.TotalAllocatedBytes : 0;

    /// <summary>One request for "Refresh this folder". A class: two requests for the same folder are not equal.</summary>
    private sealed class FolderRefresh(string readingText, string statusBefore)
    {
        public string ReadingText { get; } = readingText;

        /// <summary>The status line to go back to when the read is discarded.</summary>
        public string StatusBefore { get; } = statusBefore;
    }
}
