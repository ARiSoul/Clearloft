namespace Clearloft.Agent.Contracts;

/// <summary>The phase of focus mode.</summary>
public enum FocusPhase
{
    Off,
    MeasuringBefore,
    On,
}

/// <summary>The memory measured before and after focus mode changed the processes.</summary>
/// <param name="AfterAvailableBytes">Null until the 60 s after the change have passed (the same for the other After values).</param>
public sealed record FocusEffect(
    long BeforeAvailableBytes,
    long BeforeCommitBytes,
    double? BeforeHardFaultsPerSecond,
    long? AfterAvailableBytes,
    long? AfterCommitBytes,
    double? AfterHardFaultsPerSecond);

/// <summary>The state of focus mode.</summary>
/// <param name="NotChangedApps">The distinct display names of the apps that were not changed, at most 20.</param>
public sealed record FocusStatus(
    FocusPhase Phase,
    int Changed,
    int NotChanged,
    IReadOnlyList<string> NotChangedApps,
    FocusEffect? Effect);

/// <summary>The phase of a restart or end of one app.</summary>
public enum AppActionPhase
{
    Closing,
    Restarted,
    NotClosed,
    Ending,
    Failed,
    StartFailed,
}

/// <summary>The state of the last restart or end of one app.</summary>
public sealed record AppActionStatus(string AppId, string AppName, AppActionPhase Phase, int? StartedProcessId);
