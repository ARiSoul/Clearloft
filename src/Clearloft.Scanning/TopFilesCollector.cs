using Clearloft.Core;

namespace Clearloft.Scanning;

/// <summary>Keeps the N largest files by space on disk. One instance per worker: not thread-safe.</summary>
internal sealed class TopFilesCollector(int capacity)
{
    private readonly PriorityQueue<LargestFile, long> _heap = new(capacity + 1);

    /// <summary>A file must be larger than this to enter the list. Check it before you allocate a name.</summary>
    public long Threshold
    {
        get
        {
            if (capacity <= 0)
            {
                return long.MaxValue;
            }

            if (_heap.Count < capacity)
            {
                return long.MinValue;
            }

            _heap.TryPeek(out _, out long smallest);
            return smallest;
        }
    }

    public void Offer(LargestFile file)
    {
        if (capacity <= 0)
        {
            return;
        }

        if (_heap.Count < capacity)
        {
            _heap.Enqueue(file, file.AllocatedBytes);
        }
        else
        {
            _heap.EnqueueDequeue(file, file.AllocatedBytes);
        }
    }

    public static IReadOnlyList<LargestFile> Merge(IEnumerable<TopFilesCollector> collectors, int capacity) =>
        collectors
            .SelectMany(static c => c._heap.UnorderedItems.Select(static item => item.Element))
            .OrderByDescending(static f => f.AllocatedBytes)
            .ThenBy(static f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Take(capacity)
            .ToList();
}
