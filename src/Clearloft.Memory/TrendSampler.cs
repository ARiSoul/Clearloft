namespace Clearloft.Memory;

/// <summary>Reduces a memory history series to a fixed number of evenly spaced points.</summary>
public static class TrendSampler
{
    /// <summary>The default number of points (30-minute buckets over 24 hours).</summary>
    public const int Points = 48;

    /// <summary>
    /// Splits the span that ends at <paramref name="nowUtc"/> into <paramref name="points"/> buckets, oldest first.
    /// Each value is the bytes of the last sample in its bucket, or -1 when the bucket has no sample.
    /// Buckets are half-open; the end of the last bucket is inclusive. Samples outside the span are ignored.
    /// </summary>
    public static long[] Downsample(IReadOnlyList<MemorySample> series, DateTime nowUtc, int points = Points, TimeSpan? span = null) =>
        Downsample(SampleSpan.Of(series), nowUtc, points, span);

    /// <summary>Like <see cref="Downsample(IReadOnlyList{MemorySample}, DateTime, int, TimeSpan?)"/>, on samples read in place.</summary>
    internal static long[] Downsample(SampleSpan series, DateTime nowUtc, int points = Points, TimeSpan? span = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(points, 1);
        var total = span ?? TimeSpan.FromHours(24);
        var start = nowUtc - total;
        var result = new long[points];
        Array.Fill(result, -1L);

        Span<DateTime> lastAt = points <= Points ? stackalloc DateTime[points] : new DateTime[points];
        for (var s = 0; s < series.Count; s++)
        {
            var sample = series[s];
            if (sample.AtUtc < start || sample.AtUtc > nowUtc)
                continue;

            var index = (int)((sample.AtUtc - start).Ticks * points / total.Ticks);
            if (index >= points)
                index = points - 1;

            if (result[index] == -1 || sample.AtUtc >= lastAt[index])
            {
                result[index] = sample.Bytes;
                lastAt[index] = sample.AtUtc;
            }
        }

        return result;
    }
}
