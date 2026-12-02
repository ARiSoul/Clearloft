using System.Globalization;

namespace Clearloft.Core.Lists;

/// <summary>A folder found by <see cref="FolderSearch"/>, with the path of its parent and where the query matched its name.</summary>
public sealed record FolderMatch(DirectoryNode Node, string ParentPath, MatchRange Range);

/// <summary>Searches the folder names of a whole scan tree.</summary>
public static class FolderSearch
{
    public const int MinQueryLength = 3;

    public const int MaxResults = 500;

    /// <summary>The walk checks for cancellation at least once in this many nodes.</summary>
    private const int CancellationCheckInterval = 4096;

    /// <summary>
    /// Finds the folders below <paramref name="root"/> whose own name contains the query. The root is
    /// not searched. Returns at most <see cref="MaxResults"/> folders, the largest on disk first.
    /// A query shorter than <see cref="MinQueryLength"/> finds nothing.
    /// </summary>
    public static IReadOnlyList<FolderMatch> Run(DirectoryNode root, string query, CancellationToken ct, CultureInfo? culture = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        string text = query?.Trim() ?? string.Empty;
        if (text.Length < MinQueryLength)
        {
            return [];
        }

        // A min-heap on size: the smallest kept match is at the top, ready to be replaced.
        var heap = new PriorityQueue<(DirectoryNode Node, MatchRange Range), long>();

        // Depth-first with an explicit stack: scan trees can be too deep for recursion.
        var pending = new Stack<DirectoryNode>();
        pending.Push(root);
        int visited = 0;
        while (pending.Count > 0)
        {
            if (visited++ % CancellationCheckInterval == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            DirectoryNode node = pending.Pop();
            foreach (DirectoryNode child in node.Children)
            {
                pending.Push(child);
            }

            if (node.Parent is null || (heap.Count >= MaxResults && node.TotalAllocatedBytes <= SmallestKept(heap)))
            {
                continue;
            }

            if (TextMatch.Find(node.Name, text, culture) is not { } range)
            {
                continue;
            }

            if (heap.Count >= MaxResults)
            {
                heap.Dequeue();
            }

            heap.Enqueue((node, range), node.TotalAllocatedBytes);
        }

        var found = new FolderMatch[heap.Count];
        for (int i = found.Length - 1; i >= 0; i--)
        {
            (DirectoryNode node, MatchRange range) = heap.Dequeue();
            found[i] = new FolderMatch(node, node.Parent!.GetFullPath(), range);
        }

        return found;
    }

    private static long SmallestKept(PriorityQueue<(DirectoryNode Node, MatchRange Range), long> heap) =>
        heap.TryPeek(out _, out long priority) ? priority : long.MinValue;
}
