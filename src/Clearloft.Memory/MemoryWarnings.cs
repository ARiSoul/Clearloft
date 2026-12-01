namespace Clearloft.Memory;

/// <summary>The kind of a system-wide memory warning.</summary>
public enum MemoryWarningKind
{
    /// <summary>The kernel non-paged pool is large or keeps growing, which points at a driver.</summary>
    DriverLeak,

    /// <summary>The commit charge is close to the commit limit.</summary>
    CommitNearLimit,
}

/// <summary>A system-wide memory warning.</summary>
/// <param name="Kind">What the warning is about.</param>
/// <param name="Bytes">The non-paged pool size, or the commit charge.</param>
public sealed record MemoryWarning(MemoryWarningKind Kind, long Bytes);

/// <summary>Checks system memory for problems that no single app causes.</summary>
public static class MemoryWarnings
{
    /// <summary>A non-paged pool of this size or more is a warning by itself (1 GB).</summary>
    public const long NonPagedPoolLimitBytes = 1L << 30;

    /// <summary>The commit charge share of the commit limit that triggers a warning.</summary>
    public const double CommitWarningRatio = 0.9;

    /// <summary>Returns the warnings for the current system memory and the non-paged pool history.</summary>
    public static IReadOnlyList<MemoryWarning> Evaluate(SystemMemory system, IReadOnlyList<MemorySample> nonPagedPool) =>
        Evaluate(system, LeakDetector.Analyze(nonPagedPool, LeakThresholds.NonPagedPool));

    /// <summary>
    /// Returns the warnings for the current system memory and a non-paged pool trend computed before
    /// (null when the pool does not grow like a leak), so a caller that samples often does not refit the history.
    /// </summary>
    public static IReadOnlyList<MemoryWarning> Evaluate(SystemMemory system, LeakTrend? nonPagedTrend)
    {
        var warnings = new List<MemoryWarning>();

        if (system.CommitLimitBytes > 0 && system.CommitChargeBytes >= CommitWarningRatio * system.CommitLimitBytes)
            warnings.Add(new MemoryWarning(MemoryWarningKind.CommitNearLimit, system.CommitChargeBytes));

        if (system.KernelNonPagedBytes >= NonPagedPoolLimitBytes || nonPagedTrend is not null)
            warnings.Add(new MemoryWarning(MemoryWarningKind.DriverLeak, system.KernelNonPagedBytes));

        return warnings;
    }
}
