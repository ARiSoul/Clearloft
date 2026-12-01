namespace Clearloft.Core;

public static class TreeAggregator
{
    /// <summary>
    /// Computes the totals of every node from its own files and its children, and sorts the
    /// children by space on disk. Iterative, so very deep trees do not overflow the stack.
    /// </summary>
    public static void ComputeTotals(DirectoryNode root)
    {
        ArgumentNullException.ThrowIfNull(root);

        // Pre-order list: every parent comes before its children.
        var order = new List<DirectoryNode>();
        var stack = new Stack<DirectoryNode>();
        stack.Push(root);
        while (stack.TryPop(out DirectoryNode? node))
        {
            order.Add(node);
            foreach (DirectoryNode child in node.Children)
            {
                stack.Push(child);
            }
        }

        // Reverse order: every child is done before its parent.
        for (int i = order.Count - 1; i >= 0; i--)
        {
            DirectoryNode node = order[i];
            long bytes = node.OwnFileBytes;
            long allocated = node.OwnAllocatedBytes;
            long files = node.OwnFileCount;
            long directories = 0;

            foreach (DirectoryNode child in node.Children)
            {
                bytes += child.TotalBytes;
                allocated += child.TotalAllocatedBytes;
                files += child.TotalFileCount;
                directories += child.TotalDirectoryCount + 1;
            }

            node.SetTotals(bytes, allocated, files, directories);
            node.FreezeChildrenBySpaceOnDisk();
        }
    }
}
