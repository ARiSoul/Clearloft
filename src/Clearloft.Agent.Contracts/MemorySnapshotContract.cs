using Clearloft.Memory;

namespace Clearloft.Agent.Contracts;

/// <summary>The memory picture the agent sends to the Memory view.</summary>
/// <param name="HasHistory">True when the agent has history samples to base the trends on.</param>
public sealed record MemoryView(
    DateTime AtUtc,
    SystemMemory System,
    IReadOnlyList<AppMemoryView> Apps,
    int UnreadableProcesses,
    IReadOnlyList<MemoryWarning> Warnings,
    bool HasHistory,
    FocusStatus? Focus = null,
    AppActionStatus? Action = null);

/// <summary>The memory use of one app (a group of processes).</summary>
/// <param name="Trend">The private bytes over 24 hours, oldest first; -1 marks a bucket without a sample.</param>
/// <param name="CanRestart">False when the agent never restarts this app (Windows, the shell, Clearloft, no path). Old JSON without the field means true.</param>
public sealed record AppMemoryView(
    string Id,
    string Name,
    string? Path,
    int ProcessCount,
    long PrivateBytes,
    long WorkingSetBytes,
    LeakTrend? Leak,
    long[] Trend,
    bool CanRestart = true);
