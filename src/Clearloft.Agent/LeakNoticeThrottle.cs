using Clearloft.Memory;

namespace Clearloft.Agent;

/// <summary>
/// Lets one leak notice through per app per <see cref="Quiet"/> period. Kept in memory: an agent restart starts again.
/// Not thread-safe: use it from the window thread.
/// </summary>
/// <param name="time">The clock.</param>
internal sealed class LeakNoticeThrottle(TimeProvider time)
{
    /// <summary>The least time between two notices for the same app.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromHours(24);

    private readonly Dictionary<string, DateTimeOffset> _shown = new(StringComparer.Ordinal);

    /// <summary>True when no notice for <paramref name="appId"/> was shown in the last <see cref="Quiet"/>.</summary>
    public bool ShouldNotify(string appId) =>
        !_shown.TryGetValue(appId, out DateTimeOffset at) || time.GetUtcNow() - at >= Quiet;

    /// <summary>Records that a notice for <paramref name="appId"/> was shown now.</summary>
    public void MarkShown(string appId)
    {
        DateTimeOffset now = time.GetUtcNow();
        foreach (string id in _shown.Where(pair => now - pair.Value >= Quiet).Select(pair => pair.Key).ToList())
        {
            _shown.Remove(id);
        }

        _shown[appId] = now;
    }

    /// <summary>The suspect with the largest growth among those not throttled, or null.</summary>
    public LeakSuspect? Pick(IEnumerable<LeakSuspect> suspects)
    {
        LeakSuspect? best = null;
        foreach (LeakSuspect suspect in suspects)
        {
            if (ShouldNotify(suspect.AppId) && (best is null || suspect.Trend.GrowthBytes > best.Trend.GrowthBytes))
            {
                best = suspect;
            }
        }

        return best;
    }

    /// <summary>The hours in a leak notice: whole hours from <paramref name="sinceUtc"/> to <paramref name="nowUtc"/>, at least 1.</summary>
    public static int WholeHours(DateTime sinceUtc, DateTime nowUtc) =>
        (int)Math.Clamp((nowUtc - sinceUtc).TotalHours, 1, int.MaxValue);
}
