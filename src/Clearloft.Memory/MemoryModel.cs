namespace Clearloft.Memory;

/// <summary>A snapshot of the system-wide memory counters. Optional values are null when the platform does not report them.</summary>
public sealed record SystemMemory(
    long TotalPhysicalBytes,
    long AvailablePhysicalBytes,
    long CommitChargeBytes,
    long CommitLimitBytes,
    long KernelPagedBytes,
    long KernelNonPagedBytes,
    long? StandbyBytes,
    long? ModifiedBytes,
    long? FreeBytes,
    long? CompressedBytes,
    double? HardFaultsPerSecond);

/// <summary>The memory use of one process at one moment.</summary>
/// <param name="SessionId">The Windows session of the process, or -1 when it cannot be read.</param>
/// <param name="CpuTime">Kernel plus user CPU time, or zero when it cannot be read.</param>
public sealed record ProcessMemory(
    int Id,
    int ParentId,
    string Name,
    string? ExecutablePath,
    int SessionId,
    long PrivateBytes,
    long WorkingSetBytes,
    TimeSpan CpuTime,
    bool HasVisibleWindow);

/// <summary>The processes that were read, and how many could not be read (for example, access denied).</summary>
public sealed record ProcessReadResult(IReadOnlyList<ProcessMemory> Processes, int UnreadableProcesses);

/// <summary>All processes of one application, with their summed memory.</summary>
public sealed record AppGroup(
    string Id,
    string DisplayName,
    string? ExecutablePath,
    IReadOnlyList<ProcessMemory> Processes)
{
    /// <summary>Sum of the private bytes of all processes in the group.</summary>
    public long PrivateBytes => Processes.Sum(p => p.PrivateBytes);

    /// <summary>Sum of the working sets of all processes in the group.</summary>
    public long WorkingSetBytes => Processes.Sum(p => p.WorkingSetBytes);
}
