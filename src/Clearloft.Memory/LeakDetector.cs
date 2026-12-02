namespace Clearloft.Memory;

/// <summary>What counts as a leak: how long, how much, how steady.</summary>
/// <param name="MinWindow">The shortest active time span to judge.</param>
/// <param name="MinGrowthBytes">The least growth, in bytes, over the window.</param>
/// <param name="MinGrowthRatio">The least growth relative to the start (0.5 is 50 %).</param>
/// <param name="MinRSquared">The least fit of a straight line (R squared), so that spikes and sawtooths do not count.</param>
public sealed record LeakThresholds(TimeSpan MinWindow, long MinGrowthBytes, double MinGrowthRatio, double MinRSquared)
{
    /// <summary>Thresholds for app private bytes: 2 h, 500 MB, 50 %, R squared 0.8.</summary>
    public static LeakThresholds Apps { get; } = new(TimeSpan.FromHours(2), 500L * 1024 * 1024, 0.5, 0.8);

    /// <summary>Thresholds for the kernel non-paged pool: 2 h, 200 MB, 50 %, R squared 0.8.</summary>
    public static LeakThresholds NonPagedPool { get; } = new(TimeSpan.FromHours(2), 200L * 1024 * 1024, 0.5, 0.8);
}

/// <summary>A steady growth found in a memory series.</summary>
/// <param name="SinceUtc">When the analyzed window started.</param>
/// <param name="GrowthBytes">The growth of the fitted line over the window.</param>
/// <param name="BytesPerHour">The slope of the fitted line, per active hour.</param>
public sealed record LeakTrend(DateTime SinceUtc, long GrowthBytes, double BytesPerHour);

/// <summary>An app whose memory grows like a leak.</summary>
public sealed record LeakSuspect(string AppId, string DisplayName, LeakTrend Trend);

/// <summary>Finds steady memory growth in a series of samples.</summary>
public static class LeakDetector
{
    /// <summary>A gap between samples longer than this (sleep, a stopped agent) counts as one minute.</summary>
    public static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(5);

    /// <summary>A sample below this share of the one before it marks a restart.</summary>
    public const double RestartDropRatio = 0.5;

    /// <summary>
    /// The trailing windows that are judged, shortest first. A leak that starts after a long stable
    /// period shows in a short window long before it shows over the whole day.
    /// </summary>
    private static readonly TimeSpan[] Windows =
        [TimeSpan.FromHours(2), TimeSpan.FromHours(4), TimeSpan.FromHours(8), TimeSpan.FromHours(24)];

    /// <summary>
    /// Returns the trend when the series grows like a leak by <paramref name="thresholds"/>; otherwise null.
    /// Each trailing window of 2, 4, 8 and 24 hours (cut at the last restart) is judged; the longest one that
    /// qualifies wins, so the trend starts as early as the data allows.
    /// </summary>
    /// <remarks>The samples must be in time order, oldest first.</remarks>
    public static LeakTrend? Analyze(IReadOnlyList<MemorySample> series, LeakThresholds thresholds) =>
        Analyze(SampleSpan.Of(series), thresholds);

    /// <summary>Like <see cref="Analyze(IReadOnlyList{MemorySample}, LeakThresholds)"/>, on samples read in place.</summary>
    internal static LeakTrend? Analyze(SampleSpan series, LeakThresholds thresholds)
    {
        // 1. Start at the last restart.
        var first = 0;
        for (var i = 1; i < series.Count; i++)
        {
            if (series[i].Bytes < RestartDropRatio * series[i - 1].Bytes)
                first = i;
        }

        var n = series.Count - first;
        if (n < 2)
            return null;

        // 2. Active time in ticks (exact, so window edges do not drift): long gaps count as one minute.
        //    A full day of samples is 11.5 KB: on the stack, so an analysis allocates nothing but its result.
        var x = n <= MemoryHistory.Capacity ? stackalloc long[n] : new long[n];
        x[0] = 0;
        for (var i = 1; i < n; i++)
        {
            var gap = series[first + i].AtUtc - series[first + i - 1].AtUtc;
            if (gap > MaxGap)
                gap = TimeSpan.FromMinutes(1);
            x[i] = x[i - 1] + gap.Ticks;
        }

        // 3. Judge the trailing windows, longest first. A window starts at the last sample that
        //    leaves at least its length of active time, or at the restart when the series is shorter.
        var end = x[n - 1];
        var lastStart = -1;
        for (var w = Windows.Length - 1; w >= 0; w--)
        {
            var length = Windows[w].Ticks;
            var windowStart = 0;
            for (var i = n - 1; i >= 0; i--)
            {
                if (end - x[i] >= length)
                {
                    windowStart = i;
                    break;
                }
            }

            if (windowStart == lastStart)
                continue;
            lastStart = windowStart;

            var trend = Fit(series, first + windowStart, x, windowStart, thresholds);
            if (trend is not null)
                return trend;
        }

        return null;
    }

    /// <summary>Active hours of sample <paramref name="i"/> since the window start <paramref name="from"/>.</summary>
    private static double Hours(ReadOnlySpan<long> x, int from, int i) => (double)(x[from + i] - x[from]) / TimeSpan.TicksPerHour;

    /// <summary>Fits a line over the samples from <paramref name="from"/> (index into <paramref name="x"/>) to the end.</summary>
    private static LeakTrend? Fit(SampleSpan series, int seriesFrom, ReadOnlySpan<long> x, int from, LeakThresholds thresholds)
    {
        var n = x.Length - from;
        if (n < 2)
            return null;

        // 4. The active span must cover the least window.
        if (x[^1] - x[from] < thresholds.MinWindow.Ticks)
            return null;

        var span = Hours(x, from, n - 1);

        // 5. Least-squares fit of bytes over active hours since the window start.
        double sumX = 0, sumY = 0;
        for (var i = 0; i < n; i++)
        {
            sumX += Hours(x, from, i);
            sumY += series[seriesFrom + i].Bytes;
        }

        var meanX = sumX / n;
        var meanY = sumY / n;
        double sxx = 0, sxy = 0, syy = 0;
        for (var i = 0; i < n; i++)
        {
            var dx = Hours(x, from, i) - meanX;
            var dy = series[seriesFrom + i].Bytes - meanY;
            sxx += dx * dx;
            sxy += dx * dy;
            syy += dy * dy;
        }

        if (sxx <= 0 || syy == 0)
            return null;

        var slope = sxy / sxx;
        var intercept = meanY - slope * meanX;

        double ssRes = 0;
        for (var i = 0; i < n; i++)
        {
            var residual = series[seriesFrom + i].Bytes - (intercept + slope * Hours(x, from, i));
            ssRes += residual * residual;
        }

        // 6. Needs a rising, steady line.
        var rSquared = 1 - ssRes / syy;
        if (slope <= 0 || rSquared < thresholds.MinRSquared)
            return null;

        // 7. Growth of the fitted line must be large in bytes and in share.
        var start = intercept;
        var growth = slope * span;
        if (growth < thresholds.MinGrowthBytes || start <= 0 || growth / start < thresholds.MinGrowthRatio)
            return null;

        return new LeakTrend(series[seriesFrom].AtUtc, (long)growth, slope);
    }
}
