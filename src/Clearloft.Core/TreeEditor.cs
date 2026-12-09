namespace Clearloft.Core;

/// <summary>
/// Changes a scanned tree in place, for example after one folder is read again, and keeps the
/// totals and the child order of every ancestor correct. Iterative, so very deep trees do not
/// overflow the stack.
/// </summary>
public static class TreeEditor
{
    /// <summary>
    /// Puts the result of a read into <paramref name="target"/>, a folder of the tree. A missing folder leaves the
    /// tree, but the root always stays. Returns true when the tree changed.
    /// </summary>
    public static bool Apply(DirectoryNode target, FolderRead read)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(read);
        switch (read)
        {
            case { Outcome: FolderReadOutcome.Updated, Fresh: { } fresh }:
                Replace(target, fresh);
                return true;

            case { Outcome: FolderReadOutcome.Removed } when target.Parent is not null:
                Remove(target);
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// True when <paramref name="fresh"/>, the root of an aggregated scan, has the same folders and numbers as
    /// <paramref name="target"/>. The names of the two folders themselves do not count. It stops at the first difference.
    /// </summary>
    public static bool HasSameContent(DirectoryNode target, DirectoryNode fresh)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(fresh);

        // Both sides sort their children in the same way, so the same content has the same order.
        var pending = new Stack<(DirectoryNode Old, DirectoryNode New)>();
        pending.Push((target, fresh));
        while (pending.TryPop(out (DirectoryNode Old, DirectoryNode New) pair))
        {
            (DirectoryNode a, DirectoryNode b) = pair;
            IReadOnlyList<DirectoryNode> before = a.Children;
            IReadOnlyList<DirectoryNode> after = b.Children;
            if (a.TotalAllocatedBytes != b.TotalAllocatedBytes
                || a.TotalBytes != b.TotalBytes
                || a.TotalFileCount != b.TotalFileCount
                || a.OwnAllocatedBytes != b.OwnAllocatedBytes
                || a.OwnFileBytes != b.OwnFileBytes
                || a.OwnFileCount != b.OwnFileCount
                || a.ReadError != b.ReadError
                || before.Count != after.Count)
            {
                return false;
            }

            for (int i = 0; i < before.Count; i++)
            {
                if (!string.Equals(before[i].Name, after[i].Name, StringComparison.Ordinal))
                {
                    return false;
                }

                pending.Push((before[i], after[i]));
            }
        }

        return true;
    }

    /// <summary>
    /// Puts the content of <paramref name="fresh"/>, the root of an aggregated scan, into
    /// <paramref name="target"/>. The target keeps its identity, name and parent. It takes the own
    /// files, the read error, the children and the totals of the fresh root. The old folders below
    /// the target leave the tree: see <see cref="Detach"/>.
    /// </summary>
    public static void Replace(DirectoryNode target, DirectoryNode fresh)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(fresh);

        long bytes = fresh.TotalBytes - target.TotalBytes;
        long allocated = fresh.TotalAllocatedBytes - target.TotalAllocatedBytes;
        long files = fresh.TotalFileCount - target.TotalFileCount;
        long directories = fresh.TotalDirectoryCount - target.TotalDirectoryCount;

        IReadOnlyList<DirectoryNode> old = target.Children;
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
        Detach(old);
    }

    /// <summary>Takes <paramref name="node"/> and its branch out of the tree and corrects the ancestors.</summary>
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
        Detach([node]);
    }

    /// <summary>
    /// Clears the children of folders that left the tree, and of every folder below them. They keep their name, parent
    /// and totals, so code that still holds one gets its path and its old size. Without the children, one held folder
    /// keeps only its parents in memory, and not the whole old branch.
    /// </summary>
    private static void Detach(IReadOnlyList<DirectoryNode> nodes)
    {
        var pending = new Stack<DirectoryNode>(nodes);
        while (pending.TryPop(out DirectoryNode? node))
        {
            foreach (DirectoryNode child in node.Children)
            {
                pending.Push(child);
            }

            node.ClearChildren();
        }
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
