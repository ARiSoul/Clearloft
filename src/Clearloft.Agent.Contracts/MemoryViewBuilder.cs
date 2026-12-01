using Clearloft.Memory;

namespace Clearloft.Agent.Contracts;

/// <summary>Builds the <see cref="MemoryView"/> that the agent sends, from a snapshot and the history.</summary>
public static class MemoryViewBuilder
{
    /// <summary>The most apps in one view.</summary>
    public const int MaxApps = 50;

    /// <summary>Keeps the <see cref="MaxApps"/> largest apps in the snapshot's order, each with its leak and its 48-point trend.</summary>
    /// <param name="snapshot">The reading; its apps are already largest first.</param>
    /// <param name="history">The history that the trends come from; empty gives 48 values of -1.</param>
    /// <param name="hasHistory">True when the history has samples to base the trends on.</param>
    public static MemoryView Build(MemorySnapshot snapshot, MemoryHistory history, bool hasHistory)
    {
        Dictionary<string, LeakTrend>? leaks = null;
        foreach (var suspect in snapshot.Suspects)
        {
            leaks ??= new Dictionary<string, LeakTrend>(StringComparer.Ordinal);
            leaks[suspect.AppId] = suspect.Trend;
        }

        var count = Math.Min(snapshot.Apps.Count, MaxApps);
        var apps = new AppMemoryView[count];
        for (var i = 0; i < count; i++)
        {
            var app = snapshot.Apps[i];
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
                TrendSampler.Downsample(history.Series(app.Id), snapshot.AtUtc));
        }

        return new MemoryView(snapshot.AtUtc, snapshot.System, apps, snapshot.UnreadableProcesses, snapshot.Warnings, hasHistory);
    }
}
