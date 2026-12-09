using Clearloft.Core;
using Clearloft.Core.Lists;
using CommunityToolkit.Mvvm.Input;

namespace Clearloft.App.ViewModels;

/// <summary>The follow of one folder: each read changes the rows, the search results and the Map in place.</summary>
public sealed partial class MainViewModel
{
    private readonly FolderFollower _follower;

    /// <summary>True when a follow changed the tree and kept the order of the rows: they can need a new sort.</summary>
    private bool _isRowOrderKept;

    /// <summary>True when a follow changed the tree after the last search: new folders can be missing in the results.</summary>
    private bool _areFolderResultsOutdated;

    /// <summary>The bar above the tabs.</summary>
    public FollowViewModel Follow { get; }

    /// <summary>
    /// True when the menu of the Refresh button offers to follow the scanned folder. Not for a whole drive: it takes too
    /// long to read again and again.
    /// </summary>
    public bool CanFollowRoot => HasResult && _root is { } root && Path.GetDirectoryName(root.GetFullPath()) is not null;

    /// <summary>The window says if the Disk view is on screen. A follow reads only while it is.</summary>
    public void SetDiskVisible(bool visible) => _follower.SetPaused(FollowPause.Hidden, !visible);

    /// <summary>
    /// Call it when the window closes or the app exits. The follow ends without a change of the screen, and a query of
    /// the drives that still runs is not shown.
    /// </summary>
    public void Close()
    {
        _follower.Abandon();
        _drives.Discard();
    }

    [RelayCommand]
    private void FollowRoot()
    {
        if (CanFollowRoot && _root is { } root)
        {
            var item = new ItemReference(root.GetFullPath(), root.TotalAllocatedBytes);
            if (ItemActions.FollowFolderCommand.CanExecute(item))
            {
                ItemActions.FollowFolderCommand.Execute(item);
            }
        }
    }

    private async void OnFollowFolderRequested(string path) => await _follower.FollowAsync(path);

    /// <summary>
    /// Call it when a scan, a file operation or a "Refresh this folder" starts or ends. It looks at all of them, so the
    /// end of one cannot resume the follow while another one runs.
    /// </summary>
    private void UpdateFollowPause() =>
        _follower.SetPaused(FollowPause.Busy, IsScanning || Operation.IsRunning || _folderRefresh is not null);

    private async Task<FolderReadOutcome> ReadFollowedFolderAsync(string path, CancellationToken ct)
    {
        FolderReadOutcome outcome = await ReadFolderAsync(path, keepOrder: true, ct);

        // Not awaited: a drive that is away must not hold the next read.
        _ = _drives.RefreshAsync();
        return outcome;
    }

    /// <summary>
    /// Shows the tree after a read of the followed folder. Rows and results that stay are the same objects with new
    /// numbers, in the same order, so the list does not move under the user.
    /// </summary>
    private void UpdateChangedTree(TreeChange? change)
    {
        if (_root is not { } root)
        {
            return;
        }

        AreListsOutdated = true;
        if (change is null)
        {
            return; // The folder is the same as before.
        }

        _treeReaders.Clear(); // All have ended, and the result of a task can hold old folders.
        _expanded = FolderRowSync.Update(
            Rows,
            root,
            change,
            _expanded,
            FolderOrder.For(FolderSort),
            CreateRow,
            row =>
            {
                if (ReferenceEquals(SelectedFolderRow, row))
                {
                    SelectedFolderRow = null;
                }
            });
        _treeVersion++;
        _isRowOrderKept = true;

        UpdateFolderResults(change);
        Treemap.Update(change);
    }

    /// <summary>Updates the search results in place. Deleted folders leave. New ones come with the next search.</summary>
    private void UpdateFolderResults(TreeChange change)
    {
        if (!IsFolderSearchActive)
        {
            return;
        }

        var matches = new List<FolderMatch>(_folderMatches.Count);
        foreach (FolderMatch match in _folderMatches)
        {
            if (change.Locate(match.Node) is { } node)
            {
                matches.Add(match with { Node = node });
            }
        }

        _folderMatches = matches;
        _areFolderResultsOutdated = true;
        for (int i = FolderResults.Count - 1; i >= 0; i--)
        {
            FolderResultViewModel result = FolderResults[i];
            if (result.Node is { } old && change.Locate(old) is { } node)
            {
                result.Update(node);
            }
            else
            {
                FolderResults.RemoveAt(i);
                result.Release();
            }
        }

        ShowFolderSearchSummary();
    }

    /// <summary>
    /// Does what the reads of a follow left out, when it ends or the user refreshes a folder. It sorts the rows again,
    /// and keeps the scroll position and the selection. The search runs again: it sorts its results and finds the new
    /// folders. Each of the two only when it is needed: a header click sorts the rows, but does not search.
    /// </summary>
    private void CatchUpAfterFollow()
    {
        if (_root is not { } root)
        {
            return; // A new scan has started.
        }

        if (_isRowOrderKept)
        {
            TrackTreeReader(RebuildRowsAsync(keepPlace: true));
        }

        if (_areFolderResultsOutdated && IsFolderSearchActive)
        {
            TrackTreeReader(RunFolderSearchAsync(root, FolderQuery, keepUntilReady: true));
        }
    }
}
