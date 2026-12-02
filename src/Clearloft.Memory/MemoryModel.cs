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
/// <param name="ExecutablePath">The full path of the executable, or null when the process cannot be opened (for example, a service at normal level).</param>
/// <param name="SessionId">The Windows session of the process, or -1 when it cannot be read.</param>
/// <param name="CpuTime">Kernel plus user CPU time, or zero when it cannot be read.</param>
/// <param name="CreateTime">The NT create time of the process (a FILETIME value), or 0 when the reader does not know it. With the id it names one process for its whole life.</param>
public sealed record ProcessMemory(
    int Id,
    int ParentId,
    string Name,
    string? ExecutablePath,
    int SessionId,
    long PrivateBytes,
    long WorkingSetBytes,
    TimeSpan CpuTime,
    bool HasVisibleWindow,
    long CreateTime = 0)
{
    /// <summary>The id and create time together: a reused id has a different create time.</summary>
    public ProcessKey Key => new(Id, CreateTime);
}

/// <summary>The processes that were read, and how many had no numbers at all.</summary>
/// <param name="Processes">The processes with their numbers. A process whose path cannot be read is still here, with a null path.</param>
/// <param name="UnreadableProcesses">
/// The processes that were seen but have no numbers. The Windows reader reads every process from the NT
/// process list, so this is normally 0.
/// </param>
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
