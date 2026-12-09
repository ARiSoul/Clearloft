namespace Clearloft.Core;

/// <summary>
/// Changes a scanned tree in place, for example after one folder is read again, and keeps the
/// totals and the child order of every ancestor correct. Iterative, so very deep trees do not
/// overflow the stack.
/// </summary>
public static class TreeEditor
{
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
