namespace Clearloft.Core;

/// <summary>What <see cref="TreeEditor.Apply"/> did to the tree.</summary>
public enum FolderChange
{
    /// <summary>The tree is the same as before, and that is right for this read.</summary>
    None,

    /// <summary>The folder has its new content, or it left the tree.</summary>
    Changed,

    /// <summary>The folder was read, but the tree has no folder with its path. The tree is the same as before.</summary>
    NotInTree,
}

/// <summary>
/// Changes a scanned tree in place, for example after one folder is read again, and keeps the
/// totals and the child order of every ancestor correct. Iterative, so very deep trees do not
/// overflow the stack.
/// </summary>
public static class TreeEditor
{
    /// <summary>
    /// Puts the result of <see cref="FolderReader.ReadAsync"/> into the tree. It finds the folder by its path, because
    /// the tree can have changed during the read. A missing folder leaves the tree, but the root always stays.
    /// </summary>
    public static FolderChange Apply(DirectoryNode root, string path, FolderRead read)
    {
        ArgumentNullException.ThrowIfNull(read);
        DirectoryNode? target = TreePath.Find(root, path);
        switch (read)
        {
            case { Outcome: FolderReadOutcome.Updated, Fresh: { } fresh }:
                if (target is null)
                {
                    return FolderChange.NotInTree;
                }

                Replace(target, fresh);
                return FolderChange.Changed;

            case { Outcome: FolderReadOutcome.Removed } when target is { Parent: not null }:
                Remove(target);
                return FolderChange.Changed;

            default:
                return FolderChange.None;
        }
    }

    /// <summary>
    /// Puts the content of <paramref name="fresh"/>, the root of an aggregated scan, into
    /// <paramref name="target"/>. The target keeps its identity, name and parent. It takes the own
    /// files, the read error, the children and the totals of the fresh root.
    /// </summary>
    public static void Replace(DirectoryNode target, DirectoryNode fresh)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(fresh);

        long bytes = fresh.TotalBytes - target.TotalBytes;
        long allocated = fresh.TotalAllocatedBytes - target.TotalAllocatedBytes;
        long files = fresh.TotalFileCount - target.TotalFileCount;
        long directories = fresh.TotalDirectoryCount - target.TotalDirectoryCount;

        // The old children keep their old parent, so a folder that was open still gives its path.
        DirectoryNode[] children = SortedCopy(fresh.Children);
        foreach (DirectoryNode child in children)
        {
            child.Parent = target;
        }

        target.ReplaceChildren(children);
        target.SetOwnFiles(fresh.OwnFileBytes, fresh.OwnAllocatedBytes, fresh.OwnFileCount);
        target.MarkReadError(fresh.ReadError);
        target.SetTotals(fresh.TotalBytes, fresh.TotalAllocatedBytes, fresh.TotalFileCount, fresh.TotalDirectoryCount);

        CorrectAncestors(target.Parent, bytes, allocated, files, directories);
    }

    /// <summary>Takes <paramref name="node"/> out of its parent and corrects the ancestors.</summary>
    public static void Remove(DirectoryNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        DirectoryNode parent = node.Parent ?? throw new InvalidOperationException("The root of a scan cannot be removed.");

        // Same order as before, in a new array: code that holds the old list keeps a stable view.
        DirectoryNode[] kept = parent.Children.Where(child => !ReferenceEquals(child, node)).ToArray();
        if (kept.Length == parent.Children.Count)
        {
            return;
        }

        parent.ReplaceChildren(kept);
        CorrectAncestors(parent, -node.TotalBytes, -node.TotalAllocatedBytes, -node.TotalFileCount, -(node.TotalDirectoryCount + 1));
    }

    /// <summary>Adds the change to every node from <paramref name="start"/> up to the root and sorts its children again.</summary>
    private static void CorrectAncestors(DirectoryNode? start, long bytes, long allocated, long files, long directories)
    {
        for (DirectoryNode? node = start; node is not null; node = node.Parent)
        {
            node.SetTotals(
                node.TotalBytes + bytes,
                node.TotalAllocatedBytes + allocated,
                node.TotalFileCount + files,
                node.TotalDirectoryCount + directories);
            node.ReplaceChildren(SortedCopy(node.Children));
        }
    }

    private static DirectoryNode[] SortedCopy(IReadOnlyList<DirectoryNode> children)
    {
        DirectoryNode[] array = [.. children];
        Array.Sort(array, DirectoryNode.CompareBySpaceOnDisk);
        return array;
    }
}
