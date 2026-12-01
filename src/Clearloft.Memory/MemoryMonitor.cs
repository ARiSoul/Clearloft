namespace Clearloft.Memory;

/// <summary>One complete reading of the machine's memory, with the diagnosis so far.</summary>
/// <param name="AtUtc">When the reading was taken.</param>
/// <param name="System">The system-wide memory counters.</param>
/// <param name="Apps">The applications, largest private bytes first.</param>
/// <param name="UnreadableProcesses">How many processes could not be read.</param>
/// <param name="Suspects">The apps whose memory grows like a leak.</param>
/// <param name="Warnings">The system-wide memory warnings.</param>
public sealed record MemorySnapshot(
    DateTime AtUtc,
    SystemMemory System,
    IReadOnlyList<AppGroup> Apps,
    int UnreadableProcesses,
    IReadOnlyList<LeakSuspect> Suspects,
    IReadOnlyList<MemoryWarning> Warnings);

/// <summary>Samples the memory, keeps the history (one sample a minute) and reports leak suspects and warnings.</summary>
public sealed class MemoryMonitor(IMemoryReader reader, TimeProvider time)
{
    /// <summary>The least time between two history samples.</summary>
    public static readonly TimeSpan HistoryInterval = TimeSpan.FromMinutes(1);

    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private DateTime? _lastRecordedUtc;
    private IReadOnlyList<LeakSuspect> _suspects = [];

    /// <summary>The memory history that this monitor fills.</summary>
    public MemoryHistory History { get; } = new();

    /// <summary>Reads the memory now. Records history and recomputes suspects at most once per <see cref="HistoryInterval"/>.</summary>
    public MemorySnapshot Sample()
    {
        var now = time.GetUtcNow().UtcDateTime;
        var system = reader.ReadSystem();
        var read = reader.ReadProcesses();
        var apps = AppGrouper.Group(read.Processes);

        if (_lastRecordedUtc is null || now - _lastRecordedUtc.Value >= HistoryInterval)
        {
            _lastRecordedUtc = now;
            var keep = new HashSet<string>(_suspects.Select(s => s.AppId), StringComparer.Ordinal);
            History.Record(now, apps, system.KernelNonPagedBytes, keep);
            _suspects = FindSuspects(apps);
        }

        var warnings = MemoryWarnings.Evaluate(system, History.NonPagedPool);
        return new MemorySnapshot(now, system, apps, read.UnreadableProcesses, _suspects, warnings);
    }

    private List<LeakSuspect> FindSuspects(IReadOnlyList<AppGroup> apps)
    {
        foreach (var app in apps)
            _names[app.Id] = app.DisplayName;

        // Copy the ids: the name map is pruned while the history is read.
        var tracked = History.TrackedIds.ToList();
        var trackedSet = new HashSet<string>(tracked, StringComparer.Ordinal);
        foreach (var id in _names.Keys.Where(id => !trackedSet.Contains(id)).ToList())
            _names.Remove(id);

        var suspects = new List<LeakSuspect>();
        foreach (var id in tracked)
        {
            var trend = LeakDetector.Analyze(History.Series(id), LeakThresholds.Apps);
            if (trend is not null)
                suspects.Add(new LeakSuspect(id, _names.GetValueOrDefault(id, id), trend));
        }

        return suspects.OrderByDescending(s => s.Trend.GrowthBytes).ToList();
    }
}
