using Clearloft.Agent;
using Clearloft.Agent.Contracts;
using Clearloft.Memory;
using Clearloft.Memory.Focus;

namespace Clearloft.Tests;

public sealed class FocusSessionTests
{
    private const int Session = 1;

    private static readonly FocusExclusionContext Context = new(
        Session, @"C:\Windows", new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    private readonly FakeProcessController controller = new();
    private readonly MemoryJournalStore journal = new();
    private readonly FakeTimeProvider time = new();
    private readonly FakeMeter meter = new();

    [Fact]
    public void Turning_on_measures_ten_seconds_before_the_change()
    {
        var (apps, a, b) = TwoApps();
        FocusSession session = NewSession();

        session.RequestOn(System(available: 100, commit: 200));
        Assert.Equal(FocusPhase.MeasuringBefore, session.Status.Phase);
        Assert.True(session.NeedsFastTicks);
        Assert.Equal(1, meter.Starts);

        time.Advance(TimeSpan.FromSeconds(9));
        session.Tick(apps, System(1, 1), a.Id);
        Assert.Equal(FocusPhase.MeasuringBefore, session.Status.Phase);
        Assert.Empty(controller.Sets);

        time.Advance(TimeSpan.FromSeconds(1));
        session.Tick(apps, System(1, 1), a.Id);
        Assert.Equal(FocusPhase.On, session.Status.Phase);
        Assert.Equal(FocusMode.LowPriority, controller.Priority(b));
        Assert.Equal(5, controller.Priority(a));
        Assert.Equal(1, session.Status.Changed);
        Assert.Equal(2, meter.Starts);
    }

    [Fact]
    public void The_effect_is_complete_a_minute_after_the_change()
    {
        var (apps, a, _) = TwoApps();
        FocusSession session = NewSession();
        meter.Rates.Enqueue(40);
        meter.Rates.Enqueue(12);

        session.RequestOn(System(available: 100, commit: 200));
        time.Advance(TimeSpan.FromSeconds(10));
        session.Tick(apps, System(1, 1), a.Id);

        FocusEffect? before = session.Status.Effect;
        Assert.NotNull(before);
        Assert.Equal(100, before.BeforeAvailableBytes);
        Assert.Equal(200, before.BeforeCommitBytes);
        Assert.Equal(40, before.BeforeHardFaultsPerSecond);
        Assert.Null(before.AfterHardFaultsPerSecond);
        Assert.True(session.NeedsFastTicks);

        time.Advance(TimeSpan.FromSeconds(59));
        session.Tick(apps, System(1, 1), a.Id);
        Assert.Null(session.Status.Effect?.AfterAvailableBytes);

        time.Advance(TimeSpan.FromSeconds(1));
        session.Tick(apps, System(available: 300, commit: 150), a.Id);

        FocusEffect? effect = session.Status.Effect;
        Assert.NotNull(effect);
        Assert.Equal(new FocusEffect(100, 200, 40, 300, 150, 12), effect);
        Assert.False(session.NeedsFastTicks);
        Assert.Equal(FocusPhase.On, session.Status.Phase);
        Assert.Equal(2, meter.Stops);
    }

    [Fact]
    public void Turning_off_while_measuring_changes_nothing()
    {
        var (apps, a, _) = TwoApps();
        FocusSession session = NewSession();

        session.RequestOn(System(100, 200));
        time.Advance(TimeSpan.FromSeconds(5));
        session.RequestOff();
        time.Advance(TimeSpan.FromSeconds(10));
        session.Tick(apps, System(1, 1), a.Id);

        Assert.Equal(FocusPhase.Off, session.Status.Phase);
        Assert.Null(session.Status.Effect);
        Assert.Empty(controller.Sets);
        Assert.False(session.NeedsFastTicks);
        Assert.Equal(1, meter.Stops);
    }

    [Fact]
    public void Shutdown_turns_focus_mode_off()
    {
        var (apps, a, b) = TwoApps();
        FocusSession session = NewSession();
        session.RequestOn(System(100, 200));
        time.Advance(TimeSpan.FromSeconds(10));
        session.Tick(apps, System(1, 1), a.Id);
        Assert.Equal(FocusMode.LowPriority, controller.Priority(b));
        Assert.True(journal.Exists);

        AgentHost.TurnFocusOff(session);

        Assert.Equal(4, controller.Priority(b));
        Assert.False(journal.Exists);
        Assert.Equal(FocusPhase.Off, session.Status.Phase);
    }

    [Fact]
    public void The_foreground_tracker_ignores_the_agent_itself()
    {
        var tracker = new ForegroundTracker(ownProcessId: 99, _ => null);

        Assert.True(tracker.Observe(10));
        Assert.False(tracker.Observe(99));
        Assert.False(tracker.Observe(0));

        Assert.Equal(10, tracker.Current);
        Assert.Equal(10, tracker.Pick(currentForeground: 99));
    }

    [Fact]
    public void The_foreground_tracker_keeps_the_last_other_process()
    {
        var tracker = new ForegroundTracker(ownProcessId: 99, _ => null);
        Assert.Equal(0, tracker.Current);
        Assert.Equal(99, tracker.Pick(currentForeground: 99)); // Nothing seen yet: the foreground as it is.

        tracker.Observe(10);
        tracker.Observe(20);
        tracker.Observe(99);

        Assert.Equal(20, tracker.Current);
        Assert.Equal(20, tracker.Pick(currentForeground: 30));
    }

    [Fact]
    public void The_foreground_tracker_ignores_the_shell()
    {
        var names = new Dictionary<int, string> { [10] = "game.exe", [20] = "explorer.exe", [30] = "SearchHost.exe" };
        var tracker = new ForegroundTracker(ownProcessId: 99, pid => names.GetValueOrDefault(pid));

        Assert.True(tracker.Observe(10));
        Assert.False(tracker.Observe(20));
        Assert.False(tracker.Observe(30));
        Assert.False(tracker.Observe(99));
        Assert.Equal(10, tracker.Current);
        Assert.Equal(10, tracker.Pick(currentForeground: 20));

        // A process whose name cannot be read is still accepted.
        Assert.True(tracker.Observe(40));
        Assert.False(tracker.Observe(20));
        Assert.Equal(40, tracker.Current);
    }

    private FocusSession NewSession() =>
        new(new FocusMode(controller, journal, time, Context), meter, time);

    private (IReadOnlyList<AppGroup> Apps, ProcessMemory A, ProcessMemory B) TwoApps()
    {
        ProcessMemory a = FocusModeTests.Proc(1, @"C:\Apps\a.exe");
        ProcessMemory b = FocusModeTests.Proc(2, @"C:\Apps\b.exe");
        controller.Add(a, 5);
        controller.Add(b, 4);
        return ([new AppGroup("ga", "A", a.ExecutablePath, [a]), new AppGroup("gb", "B", b.ExecutablePath, [b])], a, b);
    }

    private static SystemMemory System(long available, long commit) =>
        new(1000, available, commit, 2000, 0, 0, null, null, null, null, null);

    /// <summary>A meter that returns the queued rates, one per stop (null when none is queued).</summary>
    private sealed class FakeMeter : IFocusMeter
    {
        public Queue<double> Rates { get; } = new();

        public int Starts { get; private set; }

        public int Stops { get; private set; }

        public void Start() => Starts++;

        public double? Stop()
        {
            Stops++;
            return Rates.TryDequeue(out double rate) ? rate : null;
        }
    }
}
