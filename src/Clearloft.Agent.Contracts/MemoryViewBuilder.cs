using Clearloft.Memory;

namespace Clearloft.Agent.Contracts;

/// <summary>Builds the <see cref="MemoryView"/> that the agent sends, from a snapshot and the history.</summary>
public static class MemoryViewBuilder
{
    /// <summary>The most apps in one view, not counting the leak suspects outside them.</summary>
    public const int MaxApps = 50;

    /// <summary>
    /// Keeps the <see cref="MaxApps"/> largest apps in the snapshot's order, then the leak suspects outside them (largest
    /// growth first), each with its leak and its 48-point trend.
    /// </summary>
    /// <param name="snapshot">The reading; its apps are already largest first.</param>
    /// <param name="history">The history that the trends come from; empty gives 48 values of -1.</param>
    /// <param name="hasHistory">True when the history has samples to base the trends on.</param>
    public static MemoryView Build(MemorySnapshot snapshot, MemoryHistory history, bool hasHistory) =>
        Build(snapshot, history, hasHistory, cache: null);

    /// <summary>
    /// Like <see cref="Build(MemorySnapshot, MemoryHistory, bool)"/>, but reuses the trends in <paramref name="cache"/>
    /// while the history has not recorded since they were made; only apps new to the cache are downsampled.
    /// </summary>
    /// <param name="cache">The trends of earlier builds, or null to downsample every app.</param>
    /// <param name="focus">The focus mode status that the view carries, or null.</param>
    /// <param name="action">The status of the last app restart that the view carries, or null.</param>
    /// <param name="canRestart">Tells whether the agent restarts an app; null means every app.</param>
    public static MemoryView Build(
        MemorySnapshot snapshot,
        MemoryHistory history,
        bool hasHistory,
        TrendCache? cache,
        FocusStatus? focus = null,
        AppActionStatus? action = null,
        Func<AppGroup, bool>? canRestart = null)
    {
        cache?.Prepare(history);
        Dictionary<string, LeakTrend>? leaks = null;
        foreach (var suspect in snapshot.Suspects)
        {
            leaks ??= new Dictionary<string, LeakTrend>(StringComparer.Ordinal);
            leaks[suspect.AppId] = suspect.Trend;
        }

        // The largest apps, then the suspects that are not among them (largest growth first), so a leak notice
        // can always select its app.
        var count = Math.Min(snapshot.Apps.Count, MaxApps);
        List<AppGroup>? outside = null;
        if (snapshot.Apps.Count > MaxApps)
        {
            foreach (var suspect in snapshot.Suspects.OrderByDescending(s => s.Trend.GrowthBytes))
            {
                for (var i = MaxApps; i < snapshot.Apps.Count; i++)
                {
                    if (string.Equals(snapshot.Apps[i].Id, suspect.AppId, StringComparison.Ordinal))
                    {
                        (outside ??= []).Add(snapshot.Apps[i]);
                        break;
                    }
                }
            }
        }

        var apps = new AppMemoryView[count + (outside?.Count ?? 0)];
        for (var i = 0; i < apps.Length; i++)
        {
            var app = i < count ? snapshot.Apps[i] : outside![i - count];
            LeakTrend? leak = null;
            leaks?.TryGetValue(app.Id, out leak);
            apps[i] = new AppMemoryView(
                app.Id,
                app.DisplayName,
                app.ExecutablePath,
                app.Processes.Count,
                app.PrivateBytes,
                app.WorkingSetBytes,
                leak,
                cache?.Get(app.Id, history, snapshot.AtUtc) ?? history.Downsample(app.Id, snapshot.AtUtc),
                canRestart?.Invoke(app) ?? true);
        }

        return new MemoryView(snapshot.AtUtc, snapshot.System, apps, snapshot.UnreadableProcesses, snapshot.Warnings, hasHistory, focus, action);
    }
}

/// <summary>
/// The trends of the last views, kept until the history records again (once a minute), so a view every few seconds
/// does not copy and downsample every series. Not thread-safe: use it from the thread that builds the views.
/// </summary>
/// <remarks>A cached trend was made at an earlier moment of the same minute; its buckets differ by less than a minute.</remarks>
public sealed class TrendCache
{
    private readonly Dictionary<string, long[]> _trends = new(StringComparer.Ordinal);
    private MemoryHistory? _history;
    private long _version;

    /// <summary>Drops the cached trends when <paramref name="history"/> is another one or has recorded since.</summary>
    internal void Prepare(MemoryHistory history)
    {
        if (!ReferenceEquals(history, _history) || history.Version != _version)
        {
            _trends.Clear();
            _history = history;
            _version = history.Version;
        }
    }

    /// <summary>The trend of one app: the cached one, or a new one that is cached.</summary>
    internal long[] Get(string appId, MemoryHistory history, DateTime nowUtc)
    {
        if (!_trends.TryGetValue(appId, out var trend))
        {
            trend = history.Downsample(appId, nowUtc);
            _trends[appId] = trend;
        }

        return trend;
    }
}
