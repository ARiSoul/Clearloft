namespace Clearloft.Memory;

/// <summary>One memory reading at one moment.</summary>
public readonly record struct MemorySample(DateTime AtUtc, long Bytes);

/// <summary>
/// Keeps up to 24 hours of one-minute samples for the largest apps and for the kernel non-paged pool.
/// Each series is a fixed-size ring buffer, so memory use stays bounded.
/// </summary>
/// <remarks>Not thread-safe: call it from one thread only.</remarks>
public sealed class MemoryHistory
{
    /// <summary>The most samples kept per series (24 hours at one sample per minute).</summary>
    public const int Capacity = 1440;

    /// <summary>The number of largest apps (by private bytes) that have a history.</summary>
    public const int TrackedApps = 50;

    private readonly Dictionary<string, Ring> _rings = new(StringComparer.Ordinal);
    private readonly Ring _nonPaged = new();
    private DateTime _lastUtc = DateTime.MinValue;

    /// <summary>Grows by one with each accepted <see cref="Record"/>, so a caller can tell that the series changed.</summary>
    public long Version { get; private set; }

    /// <summary>The ids of the apps that have a history, as computed by the last <see cref="Record"/>.</summary>
    /// <remarks>A live view: the next <see cref="Record"/> changes it. Copy it to keep it.</remarks>
    public IReadOnlyCollection<string> TrackedIds => _rings.Keys;

    /// <summary>The kernel non-paged pool samples, oldest first.</summary>
    public IReadOnlyList<MemorySample> NonPagedPool => _nonPaged.ToList();

    /// <summary>
    /// Adds one sample for each tracked app and for the non-paged pool.
    /// The tracked apps are the largest <see cref="TrackedApps"/> plus the apps in <paramref name="keep"/> that are present.
    /// A sample older than the last one is ignored.
    /// </summary>
    public void Record(DateTime atUtc, IReadOnlyList<AppGroup> apps, long kernelNonPagedBytes, IReadOnlySet<string> keep)
    {
        if (atUtc < _lastUtc)
            return;
        _lastUtc = atUtc;
        Version++;

        var bytesById = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var app in apps)
            bytesById[app.Id] = app.PrivateBytes;

        var tracked = new HashSet<string>(StringComparer.Ordinal);
        foreach (var app in apps.OrderByDescending(a => a.PrivateBytes).Take(TrackedApps))
            tracked.Add(app.Id);
        foreach (var id in keep)
        {
            if (bytesById.ContainsKey(id))
                tracked.Add(id);
        }

        foreach (var id in _rings.Keys.Where(id => !tracked.Contains(id)).ToList())
            _rings.Remove(id);

        foreach (var id in tracked)
        {
            if (!_rings.TryGetValue(id, out var ring))
                _rings[id] = ring = new Ring();
            ring.Add(new MemorySample(atUtc, bytesById[id]));
        }

        _nonPaged.Add(new MemorySample(atUtc, kernelNonPagedBytes));
    }

    /// <summary>The samples of one app, oldest first. Empty when the app is not tracked.</summary>
    public IReadOnlyList<MemorySample> Series(string appId) =>
        _rings.TryGetValue(appId, out var ring) ? ring.ToList() : [];

    private sealed class Ring
    {
        private readonly MemorySample[] _items = new MemorySample[Capacity];
        private int _start;
        private int _count;

        public void Add(MemorySample sample)
        {
            if (_count < Capacity)
            {
                _items[(_start + _count) % Capacity] = sample;
                _count++;
            }
            else
            {
                _items[_start] = sample;
                _start = (_start + 1) % Capacity;
            }
        }

        public List<MemorySample> ToList()
        {
            var list = new List<MemorySample>(_count);
            for (var i = 0; i < _count; i++)
                list.Add(_items[(_start + i) % Capacity]);
            return list;
        }
    }
}
