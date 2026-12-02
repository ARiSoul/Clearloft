using Clearloft.Memory;
using Clearloft.Memory.Startup;

namespace Clearloft.Agent.Contracts;

/// <summary>The memory picture the agent sends to the Memory view.</summary>
/// <param name="HasHistory">True when the agent has history samples to base the trends on.</param>
/// <param name="Startup">The apps that start with Windows, or null when the agent has not listed them yet.</param>
public sealed record MemoryView(
    DateTime AtUtc,
    SystemMemory System,
    IReadOnlyList<AppMemoryView> Apps,
    int UnreadableProcesses,
    IReadOnlyList<MemoryWarning> Warnings,
    bool HasHistory,
    FocusStatus? Focus = null,
    AppActionStatus? Action = null,
    IReadOnlyList<StartupAppView>? Startup = null);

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

/// <summary>One app that starts with Windows, as the Memory view shows it.</summary>
/// <param name="Id">The entry id that <see cref="AgentCommands.SetStartupApp"/> takes, such as <c>run:user:discord</c>.</param>
/// <param name="PrivateBytes">The private bytes of the running app, or null when the app does not run.</param>
public sealed record StartupAppView(
    string Id,
    string Name,
    StartupScope Scope,
    StartupSource Source,
    string? Publisher,
    bool Enabled,
    long? PrivateBytes);
