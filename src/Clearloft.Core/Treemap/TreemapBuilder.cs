namespace Clearloft.Core.Treemap;

/// <summary>One rectangle of the treemap.</summary>
/// <param name="Node">The folder. For a files block, the folder that holds those files.</param>
/// <param name="IsFiles">True for the block that stands for the files directly in <paramref name="Node"/>.</param>
/// <param name="Depth">0 for the children of the shown folder.</param>
/// <param name="Branch">Index of the top-level child this item belongs to; it picks the colour.</param>
/// <param name="Label">Where a name fits: the header band of a folder, or the whole files block. Empty when none fits.</param>
public sealed record TreemapItem(
    DirectoryNode Node,
    bool IsFiles,
    int Depth,
    int Branch,
    LayoutRect Bounds,
    LayoutRect Label)
{
    public long AllocatedBytes => IsFiles ? Node.OwnAllocatedBytes : Node.TotalAllocatedBytes;
}

public sealed record TreemapOptions
{
    public static TreemapOptions Default { get; } = new();

    /// <summary>Space between a folder's edge and its children.</summary>
    public double Padding { get; init; } = 2;

    /// <summary>Height of the band at the top of a folder, where its name goes.</summary>
    public double HeaderHeight { get; init; } = 16;

    /// <summary>Rectangles smaller than this on either side are not drawn.</summary>
    public double MinSide { get; init; } = 3;

    /// <summary>Stops adding rectangles beyond this count, to keep drawing fast.</summary>
    public int MaxItems { get; init; } = 20_000;

    /// <summary>How many levels below the shown folder to draw.</summary>
    public int MaxDepth { get; init; } = 12;
}

/// <summary>
/// Lays out a folder and its subfolders as nested rectangles, sized by space on disk. Breadth
/// first, so when <see cref="TreemapOptions.MaxItems"/> is reached the shallow levels are complete.
/// </summary>
public static class TreemapBuilder
{
    public static IReadOnlyList<TreemapItem> Build(DirectoryNode root, LayoutRect bounds, TreemapOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        options ??= TreemapOptions.Default;
        var items = new List<TreemapItem>();
        var queue = new Queue<(DirectoryNode Node, LayoutRect Area, int Depth, int Branch)>();
        queue.Enqueue((root, bounds, 0, -1));

        while (queue.TryDequeue(out var current) && items.Count < options.MaxItems)
        {
            List<(DirectoryNode Node, bool IsFiles)> parts = Parts(current.Node);
            if (parts.Count == 0)
            {
                continue;
            }

            double[] weights = parts.Select(p => (double)(p.IsFiles ? p.Node.OwnAllocatedBytes : p.Node.TotalAllocatedBytes)).ToArray();
            LayoutRect[] rects = Squarify.Layout(weights, current.Area);

            for (int i = 0; i < parts.Count && items.Count < options.MaxItems; i++)
            {
                LayoutRect rect = rects[i];
                if (rect.Width < options.MinSide || rect.Height < options.MinSide)
                {
                    continue;
                }

                (DirectoryNode node, bool isFiles) = parts[i];
                int branch = current.Depth == 0 ? i : current.Branch;
                bool hasHeader = !isFiles && rect.Height >= options.HeaderHeight * 2.5 && rect.Width >= options.HeaderHeight * 2;
                LayoutRect label = isFiles
                    ? rect.Deflate(options.Padding, options.Padding, options.Padding, options.Padding)
                    : hasHeader ? new LayoutRect(rect.X, rect.Y, rect.Width, options.HeaderHeight) : default;

                items.Add(new TreemapItem(node, isFiles, current.Depth, branch, rect, label));

                if (!isFiles && current.Depth + 1 < options.MaxDepth)
                {
                    LayoutRect inner = rect.Deflate(
                        options.Padding,
                        hasHeader ? options.HeaderHeight : options.Padding,
                        options.Padding,
                        options.Padding);
                    if (inner.Width >= options.MinSide && inner.Height >= options.MinSide)
                    {
                        queue.Enqueue((node, inner, current.Depth + 1, branch));
                    }
                }
            }
        }

        return items;
    }

    /// <summary>The deepest item under a point. Children come after their parents, so search from the end.</summary>
    public static TreemapItem? HitTest(IReadOnlyList<TreemapItem> items, double x, double y)
    {
        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (items[i].Bounds.Contains(x, y))
            {
                return items[i];
            }
        }

        return null;
    }

    /// <summary>The subfolders with space on disk, plus one block for the folder's own files, largest first.</summary>
    private static List<(DirectoryNode Node, bool IsFiles)> Parts(DirectoryNode node)
    {
        var parts = new List<(DirectoryNode Node, bool IsFiles)>(node.Children.Count + 1);
        foreach (DirectoryNode child in node.Children)
        {
            if (child.TotalAllocatedBytes > 0)
            {
                parts.Add((child, false));
            }
        }

        if (node.OwnAllocatedBytes > 0)
        {
            parts.Add((node, true));
        }

        parts.Sort(static (a, b) =>
            (b.IsFiles ? b.Node.OwnAllocatedBytes : b.Node.TotalAllocatedBytes)
            .CompareTo(a.IsFiles ? a.Node.OwnAllocatedBytes : a.Node.TotalAllocatedBytes));
        return parts;
    }
}
