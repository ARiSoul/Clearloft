using Clearloft.Agent.Contracts;
using Clearloft.Memory;
using Clearloft.Memory.Focus;
using Clearloft.Memory.Windows;

namespace Clearloft.Agent;

/// <summary>Measures the system-wide hard faults between a start and a stop.</summary>
internal interface IFocusMeter
{
    void Start();

    /// <summary>The average rate since <see cref="Start"/>, or null when it could not be measured.</summary>
    double? Stop();
}

/// <summary>The <see cref="IFocusMeter"/> of the agent: a <see cref="HardFaultMeter"/>, with its query open only while it measures.</summary>
internal sealed class HardFaultFocusMeter : IFocusMeter, IDisposable
{
    private readonly HardFaultMeter _meter = new();

    public void Start() => _meter.Start();

    public double? Stop() => _meter.Stop();

    public void Dispose() => _meter.Dispose();
}

/// <summary>
/// Focus mode with its before/after measure: on a request, it measures for <see cref="BeforeTime"/>, then changes
/// the processes, then measures for <see cref="AfterTime"/>. The status the window sees comes from here.
/// </summary>
/// <remarks>Not thread-safe: the agent uses it from the window thread.</remarks>
internal sealed class FocusSession(FocusMode mode, IFocusMeter meter, TimeProvider time)
{
    /// <summary>How long the hard faults are measured before the change.</summary>
    public static readonly TimeSpan BeforeTime = TimeSpan.FromSeconds(10);

    /// <summary>How long the hard faults are measured after the change.</summary>
    public static readonly TimeSpan AfterTime = TimeSpan.FromSeconds(60);

    /// <summary>The most app names in <see cref="FocusStatus.NotChangedApps"/>.</summary>
    public const int MaxNotChangedApps = 20;

    private static readonly FocusStatus OffStatus = new(FocusPhase.Off, 0, 0, [], null);

    private FocusPhase _phase;

    /// <summary>When the current measure started (the request, then the change).</summary>
    private DateTimeOffset _since;

    private long _beforeAvailable;
    private long _beforeCommit;
    private FocusEffect? _effect;

    /// <summary>True from the change until the after values are in the effect.</summary>
    private bool _measuringAfter;

    /// <summary>The state for the window. A new instance after each change.</summary>
    public FocusStatus Status { get; private set; } = OffStatus;

    public FocusPhase Phase => _phase;

    /// <summary>True while the agent must tick every second: before the change, and until the after values are in.</summary>
    public bool NeedsFastTicks => _phase == FocusPhase.MeasuringBefore || _measuringAfter;

    /// <summary>True when the next <see cref="Tick"/> changes the processes. The host takes a fresh sample first.</summary>
    public bool ChangeIsDue => _phase == FocusPhase.MeasuringBefore && time.GetUtcNow() - _since >= BeforeTime;

    /// <summary>Starts the measure before the change. Does nothing unless focus mode is off.</summary>
    /// <param name="now">The memory now: its available and commit bytes are the "before" values.</param>
    public void RequestOn(SystemMemory now)
    {
        if (_phase != FocusPhase.Off)
        {
            return;
        }

        _phase = FocusPhase.MeasuringBefore;
        _since = time.GetUtcNow();
        _beforeAvailable = now.AvailablePhysicalBytes;
        _beforeCommit = now.CommitChargeBytes;
        _effect = null;
        meter.Start();
        UpdateStatus();
    }

    /// <summary>Turns focus mode off at once: restores every process and clears the effect.</summary>
    public void RequestOff()
    {
        if (_phase == FocusPhase.Off)
        {
            return;
        }

        if (NeedsFastTicks)
        {
            meter.Stop(); // Closes the query; the value is not needed.
        }

        mode.Disable();
        _phase = FocusPhase.Off;
        _measuringAfter = false;
        _effect = null;
        Status = OffStatus;
    }

    /// <summary>Moves the measure on, makes the change when it is due, and lets focus mode check idleness.</summary>
    /// <param name="apps">The full list of apps of the last snapshot. Focus mode forgets processes missing from it.</param>
    /// <param name="system">The memory now: the "after" values when the after measure ends.</param>
    /// <param name="foregroundProcessId">The process of the foreground window, for the change.</param>
    public void Tick(IReadOnlyList<AppGroup> apps, SystemMemory system, int foregroundProcessId)
    {
        DateTimeOffset now = time.GetUtcNow();
        if (_phase == FocusPhase.MeasuringBefore)
        {
            if (now - _since < BeforeTime)
            {
                return;
            }

            double? before = meter.Stop();
            mode.Enable(apps, foregroundProcessId);
            meter.Start();
            _phase = FocusPhase.On;
            _since = now;
            _measuringAfter = true;
            _effect = new FocusEffect(_beforeAvailable, _beforeCommit, before, null, null, null);
            UpdateStatus();
            return;
        }

        if (_phase != FocusPhase.On)
        {
            return;
        }

        mode.Tick(apps);
        if (_measuringAfter && now - _since >= AfterTime)
        {
            double? after = meter.Stop();
            _measuringAfter = false;
            _effect = _effect! with
            {
                AfterAvailableBytes = system.AvailablePhysicalBytes,
                AfterCommitBytes = system.CommitChargeBytes,
                AfterHardFaultsPerSecond = after,
            };
        }

        UpdateStatus();
    }

    /// <summary>The foreground moved: focus mode follows it. Does nothing unless focus mode is on.</summary>
    public void OnForeground(int processId, IReadOnlyList<AppGroup> apps)
    {
        if (_phase != FocusPhase.On)
        {
            return;
        }

        mode.OnForeground(processId, apps);
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        IReadOnlyList<string> names = mode.NotChangedApps;
        if (names.Count > MaxNotChangedApps)
        {
            names = [.. names.Take(MaxNotChangedApps)];
        }

        Status = new FocusStatus(_phase, mode.Changed, mode.NotChanged, names, _effect);
    }
}

/// <summary>
/// Remembers the last foreground process that is the user's app: not the agent itself and not the shell. A tray
/// click makes the taskbar (explorer.exe) and then the agent foreground; focus mode must follow the user's app.
/// </summary>
/// <param name="ownProcessId">The agent's own process id, which is never kept.</param>
/// <param name="imageName">The image name of a process (for example "explorer.exe"), or null when it cannot be read.</param>
internal sealed class ForegroundTracker(int ownProcessId, Func<int, string?> imageName)
{
    /// <summary>The last foreground process that is the user's app, or 0 when none was seen.</summary>
    public int Current { get; private set; }

    /// <summary>
    /// Keeps <paramref name="processId"/> unless it is 0, the agent, or a process whose image name is in
    /// <see cref="FocusExclusions.ImageNames"/>. A process whose name cannot be read is kept. True when it was kept.
    /// </summary>
    public bool Observe(int processId)
    {
        if (processId == 0 || processId == ownProcessId)
        {
            return false;
        }

        if (imageName(processId) is { } name && FocusExclusions.ImageNames.Contains(name))
        {
            return false;
        }

        Current = processId;
        return true;
    }

    /// <summary>The process for the change: <see cref="Current"/>, or <paramref name="currentForeground"/> when none was seen.</summary>
    public int Pick(int currentForeground) => Current != 0 ? Current : currentForeground;
}
