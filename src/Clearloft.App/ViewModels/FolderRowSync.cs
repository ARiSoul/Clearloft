using System.Collections.ObjectModel;
using Clearloft.Core;

namespace Clearloft.App.ViewModels;

/// <summary>
/// Updates the rows of the folder tree in place, so the list keeps its scroll position, selection and focus. Free of
/// UI types, so the tests compile it directly.
/// </summary>
public static class FolderRowSync
{
    /// <summary>
    /// An order for <see cref="FolderTreeLayout"/>: the folders in <paramref name="shown"/> keep their relative order,
    /// and new ones come after them, in <paramref name="order"/>.
    /// </summary>
    /// <param name="shown">Folders of the current tree, in the order of their rows.</param>
    public static IComparer<DirectoryNode> KeepOrder(IReadOnlyList<DirectoryNode> shown, IComparer<DirectoryNode> order)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(order);

        return new KeptOrder(shown, order);
    }

    /// <summary>
    /// Makes the rows match <paramref name="target"/> with Insert and RemoveAt only. A row that stays is updated, not
    /// replaced. The time grows with the number of rows, not with rows times changes: each row is looked up once. The
    /// rows that stay must have the same relative order in the target; one that has not is replaced.
    /// </summary>
    /// <param name="shown">What a row stands for in the current tree, or null when its folder is gone.</param>
    /// <param name="removed">Gets each row that left the list.</param>
    public static void Apply<T>(
        ObservableCollection<T> rows,
        IReadOnlyList<FolderRowSpec> target,
        Func<T, FolderRowSpec?> shown,
        Action<T, FolderRowSpec> update,
        Func<FolderRowSpec, T> create,
        Action<T> removed)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(target);

        // Most reads change numbers only: then this loop does everything.
        int start = 0;
        while (start < rows.Count && start < target.Count && shown(rows[start]) == target[start])
        {
            update(rows[start], target[start]);
            start++;
        }

        if (start == rows.Count && start == target.Count)
        {
            return;
        }

        var wanted = new HashSet<FolderRowSpec>(target.Count - start);
        for (int i = start; i < target.Count; i++)
        {
            wanted.Add(target[i]);
        }

        // From the end, so fewer rows move.
        for (int i = rows.Count - 1; i >= start; i--)
        {
            if (shown(rows[i]) is not { } spec || !wanted.Contains(spec))
            {
                RemoveAt(i);
            }
        }

        for (int i = start; i < target.Count; i++)
        {
            if (i < rows.Count && shown(rows[i]) == target[i])
            {
                update(rows[i], target[i]);
            }
            else
            {
                rows.Insert(i, create(target[i]));
            }
        }

        while (rows.Count > target.Count)
        {
            RemoveAt(rows.Count - 1);
        }

        void RemoveAt(int index)
        {
            T row = rows[index];
            rows.RemoveAt(index);
            removed(row);
        }
    }

    /// <summary>
    /// Shows a change of the tree in its rows. The rows keep their order, and after this call no row holds a folder
    /// that left the tree.
    /// </summary>
    /// <param name="expanded">The open folders from before the change.</param>
    /// <param name="order">The order of new folders.</param>
    /// <returns>The open folders in the current tree.</returns>
    public static HashSet<DirectoryNode> Update(
        ObservableCollection<TreeRowViewModel> rows,
        DirectoryNode root,
        TreeChange change,
        IReadOnlySet<DirectoryNode> expanded,
        IComparer<DirectoryNode> order,
        Func<FolderRowSpec, TreeRowViewModel> create,
        Action<TreeRowViewModel> removed)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(expanded);

        var open = new HashSet<DirectoryNode>(expanded.Count);
        foreach (DirectoryNode node in expanded)
        {
            if (change.Locate(node) is { } current)
            {
                open.Add(current);
            }
        }

        // First every row points at the current tree: from here on, folders are compared as objects.
        var folders = new List<DirectoryNode>(rows.Count);
        foreach (TreeRowViewModel row in rows)
        {
            DirectoryNode? current = row.Node is { } node ? change.Locate(node) : null;
            row.MoveTo(current);
            if (current is not null && !row.IsFilesRow)
            {
                folders.Add(current);
            }
        }

        Apply(
            rows,
            FolderTreeLayout.Build(root, KeepOrder(folders, order), open, CancellationToken.None),
            static row => row.Spec,
            (row, spec) =>
            {
                row.Update(spec.Node);
                row.IsExpanded = row.CanExpand && open.Contains(spec.Node);
            },
            spec =>
            {
                TreeRowViewModel row = create(spec);
                row.IsExpanded = row.CanExpand && open.Contains(spec.Node);
                return row;
            },
            row =>
            {
                row.Release();
                removed(row);
            });
        return open;
    }
}

/// <summary>The order of <see cref="FolderRowSync.KeepOrder"/>.</summary>
internal sealed class KeptOrder : IComparer<DirectoryNode>
{
    private readonly Dictionary<DirectoryNode, int> _places;
    private readonly IComparer<DirectoryNode> _newFolders;

    public KeptOrder(IReadOnlyList<DirectoryNode> shown, IComparer<DirectoryNode> newFolders)
    {
        _newFolders = newFolders;
        _places = new Dictionary<DirectoryNode, int>(shown.Count, ReferenceEqualityComparer.Instance);
        for (int i = 0; i < shown.Count; i++)
        {
            _places.TryAdd(shown[i], i);
        }
    }

    public int Compare(DirectoryNode? x, DirectoryNode? y)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);
        int placeX = Place(x);
        int placeY = Place(y);
        return placeX == int.MaxValue && placeY == int.MaxValue ? _newFolders.Compare(x, y) : placeX.CompareTo(placeY);
    }

    /// <summary>Sorts as a sort with <see cref="Compare"/>, but looks up each folder once and not in every comparison.</summary>
    public DirectoryNode[] Sort(IReadOnlyList<DirectoryNode> folders)
    {
        DirectoryNode[] sorted = [.. folders];
        int[] places = Array.ConvertAll(sorted, Place);
        Array.Sort(places, sorted);

        // The new folders are together at the end.
        int firstNew = Array.IndexOf(places, int.MaxValue);
        if (firstNew >= 0)
        {
            Array.Sort(sorted, firstNew, sorted.Length - firstNew, _newFolders);
        }

        return sorted;
    }

    private int Place(DirectoryNode folder) => _places.GetValueOrDefault(folder, int.MaxValue);
}
