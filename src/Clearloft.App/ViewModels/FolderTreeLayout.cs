using Clearloft.Core;

namespace Clearloft.App.ViewModels;

/// <summary>One row of the folder tree, before it becomes a view model: a folder, or the files of a folder.</summary>
public readonly record struct FolderRowSpec(DirectoryNode Node, bool IsFilesRow, int Depth);

/// <summary>
/// The order of the rows of the flattened folder tree. Free of UI types, so the tests compile it directly.
/// </summary>
public static class FolderTreeLayout
{
    /// <summary>The rows under <paramref name="node"/>: its subfolders in <paramref name="order"/>, then the row of its own files.</summary>
    public static List<FolderRowSpec> Children(DirectoryNode node, int depth, IComparer<DirectoryNode> order)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(order);

        DirectoryNode[] folders;
        if (order is KeptOrder kept)
        {
            folders = kept.Sort(node.Children);
        }
        else
        {
            folders = [.. node.Children];
            Array.Sort(folders, order);
        }

        var rows = new List<FolderRowSpec>(folders.Length + 1);
        foreach (DirectoryNode child in folders)
        {
            rows.Add(new FolderRowSpec(child, IsFilesRow: false, depth));
        }

        if (node.OwnFileCount > 0)
        {
            rows.Add(new FolderRowSpec(node, IsFilesRow: true, depth));
        }

        return rows;
    }

    /// <summary>
    /// Every visible row of the tree under <paramref name="root"/>, sorted inside each parent. A folder in
    /// <paramref name="expanded"/> shows its rows when its parent shows; the files row of a folder is its last row.
    /// </summary>
    public static List<FolderRowSpec> Build(
        DirectoryNode root,
        IComparer<DirectoryNode> order,
        IReadOnlySet<DirectoryNode> expanded,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(expanded);

        var rows = new List<FolderRowSpec>();

        // Depth-first with an explicit stack: an open path can be deeper than recursion allows.
        var pending = new Stack<(List<FolderRowSpec> Rows, int Next)>();
        pending.Push((Children(root, depth: 0, order), 0));
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            (List<FolderRowSpec> level, int next) = pending.Pop();
            if (next >= level.Count)
            {
                continue;
            }

            FolderRowSpec row = level[next];
            rows.Add(row);
            pending.Push((level, next + 1));

            if (!row.IsFilesRow && row.Node.Children.Count > 0 && expanded.Contains(row.Node))
            {
                pending.Push((Children(row.Node, row.Depth + 1, order), 0));
            }
        }

        return rows;
    }
}
