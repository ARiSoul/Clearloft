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

    /// <summary>Returns the trend when the series grows like a leak by <paramref name="thresholds"/>; otherwise null.</summary>
    public static LeakTrend? Analyze(IReadOnlyList<MemorySample> series, LeakThresholds thresholds)
    {
        // 1. Start the window at the last restart.
        var first = 0;
        for (var i = 1; i < series.Count; i++)
        {
            if (series[i].Bytes < RestartDropRatio * series[i - 1].Bytes)
                first = i;
        }

        var n = series.Count - first;
        if (n < 2)
            return null;

        // 2. Active hours: long gaps count as one minute.
        var x = new double[n];
        for (var i = 1; i < n; i++)
        {
            var gap = series[first + i].AtUtc - series[first + i - 1].AtUtc;
            if (gap > MaxGap)
                gap = TimeSpan.FromMinutes(1);
            x[i] = x[i - 1] + gap.TotalHours;
        }

        // 3. The active span must cover the window.
        var span = x[n - 1];
        if (span < thresholds.MinWindow.TotalHours)
            return null;

        // 4. Least-squares fit of bytes over active hours.
        double sumX = 0, sumY = 0;
        for (var i = 0; i < n; i++)
        {
            sumX += x[i];
            sumY += series[first + i].Bytes;
        }

        var meanX = sumX / n;
        var meanY = sumY / n;
        double sxx = 0, sxy = 0, syy = 0;
        for (var i = 0; i < n; i++)
        {
            var dx = x[i] - meanX;
            var dy = series[first + i].Bytes - meanY;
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
            var residual = series[first + i].Bytes - (intercept + slope * x[i]);
            ssRes += residual * residual;
        }

        // 5. Needs a rising, steady line.
        var rSquared = 1 - ssRes / syy;
        if (slope <= 0 || rSquared < thresholds.MinRSquared)
            return null;

        // 6-7. Growth of the fitted line must be large in bytes and in share.
        var start = intercept;
        var growth = slope * span;
        if (growth < thresholds.MinGrowthBytes || start <= 0 || growth / start < thresholds.MinGrowthRatio)
            return null;

        // 8.
        return new LeakTrend(series[first].AtUtc, (long)growth, slope);
    }
}
