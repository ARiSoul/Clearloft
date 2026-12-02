namespace Clearloft.Memory;

/// <summary>One complete reading of the machine's memory, with the diagnosis so far.</summary>
/// <param name="AtUtc">When the reading was taken.</param>
/// <param name="System">The system-wide memory counters.</param>
/// <param name="Apps">The applications, largest private bytes first.</param>
/// <param name="UnreadableProcesses">How many processes were seen but had no numbers (normally 0).</param>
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
/// <remarks>Not thread-safe: call it from one thread only.</remarks>
/// <param name="reader">Reads the memory.</param>
/// <param name="time">The clock.</param>
/// <param name="analysisInterval">
/// The least time between two leak analyses of the apps (default <see cref="HistoryInterval"/>). The history still
/// records every <see cref="HistoryInterval"/>; between analyses the last suspects are reported.
/// </param>
public sealed class MemoryMonitor(IMemoryReader reader, TimeProvider time, TimeSpan? analysisInterval = null)
{
    /// <summary>The least time between two history samples.</summary>
    public static readonly TimeSpan HistoryInterval = TimeSpan.FromMinutes(1);

    /// <summary>A timer that fires this much early still records, so jitter does not drop a minute.</summary>
    private static readonly TimeSpan IntervalSlack = TimeSpan.FromSeconds(1);

    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private readonly TimeSpan _analysisInterval = analysisInterval ?? HistoryInterval;
    private DateTime? _lastRecordedUtc;
    private DateTime? _lastAnalysisUtc;
    private IReadOnlyList<LeakSuspect> _suspects = [];
    private LeakTrend? _nonPagedTrend;

    /// <summary>
    /// The memory history that this monitor fills. When the clock goes back by more than
    /// <see cref="HistoryInterval"/>, the monitor starts a new history and this returns the new one.
    /// </summary>
    public MemoryHistory History { get; private set; } = new();

    /// <summary>
    /// Reads the memory now. Records history at most once per <see cref="HistoryInterval"/> and recomputes suspects
    /// at most once per analysis interval, never from a read that returned no processes.
    /// </summary>
    public MemorySnapshot Sample()
    {
        var now = time.GetUtcNow().UtcDateTime;
        var system = reader.ReadSystem();
        var read = reader.ReadProcesses();
        var apps = AppGrouper.Group(read.Processes);

        if (_lastRecordedUtc is not null && now < _lastRecordedUtc.Value - HistoryInterval)
        {
            // The clock went back: the old samples are in the future now, so start again.
            History = new MemoryHistory();
            _suspects = [];
            _nonPagedTrend = null;
            _names.Clear();
            _lastRecordedUtc = null;
            _lastAnalysisUtc = null;
        }

        var due = _lastRecordedUtc is null || now - _lastRecordedUtc.Value >= HistoryInterval - IntervalSlack;
        if (due && apps.Count > 0)
        {
            _lastRecordedUtc = now;
            var keep = new HashSet<string>(_suspects.Select(s => s.AppId), StringComparer.Ordinal);
            History.Record(now, apps, system.KernelNonPagedBytes, keep);
            if (_lastAnalysisUtc is null || now - _lastAnalysisUtc.Value >= _analysisInterval - IntervalSlack)
            {
                _lastAnalysisUtc = now;
                _suspects = FindSuspects(apps);
            }

            _nonPagedTrend = History.AnalyzeNonPagedPool(LeakThresholds.NonPagedPool);
        }

        var warnings = MemoryWarnings.Evaluate(system, _nonPagedTrend);
        return new MemorySnapshot(now, system, apps, read.UnreadableProcesses, _suspects, warnings);
    }

    /// <summary>
    /// For memory measurements only: replaces the history with a full day of synthetic one-per-minute samples for the
    /// apps of <paramref name="first"/> (their private bytes, varied by up to 1 % in a fixed pattern) and its non-paged
    /// pool, ending at its time. The agent calls it when <c>CLEARLOFT_AGENT_DIAG_SEED</c> is "1".
    /// </summary>
    internal void SeedForDiagnostics(MemorySnapshot first)
    {
        var history = new MemoryHistory();
        var keep = new HashSet<string>(StringComparer.Ordinal);
        for (var minute = MemoryHistory.Capacity - 1; minute >= 0; minute--)
        {
            var apps = new List<AppGroup>(first.Apps.Count);
            for (var j = 0; j < first.Apps.Count; j++)
            {
                var app = first.Apps[j];
                var bytes = app.PrivateBytes + app.PrivateBytes * ((minute * 31 + j * 17) % 21 - 10) / 1000;
                apps.Add(app with { Processes = [new ProcessMemory(0, 0, app.DisplayName, app.ExecutablePath, 0, bytes, bytes, TimeSpan.Zero, false)] });
            }

            history.Record(first.AtUtc - TimeSpan.FromMinutes(minute), apps, first.System.KernelNonPagedBytes, keep);
        }

        History = history;
        _lastRecordedUtc = first.AtUtc;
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
            var trend = History.Analyze(id, LeakThresholds.Apps);
            if (trend is not null)
                suspects.Add(new LeakSuspect(id, _names.GetValueOrDefault(id, id), trend));
        }

        return suspects.OrderByDescending(s => s.Trend.GrowthBytes).ToList();
    }
}
