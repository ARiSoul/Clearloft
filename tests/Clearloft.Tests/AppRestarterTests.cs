using Clearloft.Agent;
using Clearloft.Agent.Contracts;
using Clearloft.Memory;
using Clearloft.Memory.Focus;
using Clearloft.Memory.Restart;

namespace Clearloft.Tests;

public sealed class AppRestarterTests
{
    private const int Session = 1;
    private const string AppPath = @"C:\Apps\leaky.exe";

    private static readonly FocusExclusionContext Context = new(
        Session, @"C:\Windows", new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    private readonly FakeTimeProvider time = new();
    private readonly FakeAppControl control;
    private AppRestarter? current;

    public AppRestarterTests() => control = new FakeAppControl(time);

    [Fact]
    public void A_polite_close_then_start_reports_restarted()
    {
        AppGroup app = App("g1", Proc(11, AppPath), Proc(12, AppPath));
        control.Run(app, windows: 1, exitsAfter: TimeSpan.FromSeconds(2));
        control.NextPid = 500;
        AppRestarter restarter = NewRestarter();

        Assert.True(restarter.Restart(app));
        Assert.Equal(AppActionPhase.Closing, restarter.Status!.Phase);
        Assert.True(restarter.IsBusy);

        TickFor(TimeSpan.FromSeconds(1.5));
        Assert.Equal(AppActionPhase.Closing, restarter.Status!.Phase);
        Assert.Empty(control.DesktopStarts);

        TickFor(TimeSpan.FromSeconds(1));
        Assert.Equal([AppPath], control.DesktopStarts);
        Assert.Equal(new AppActionStatus("g1", "LEAKY", AppActionPhase.Restarted, 500), restarter.Status);
        Assert.False(restarter.IsBusy);
        Assert.Empty(control.Ended);

        TickFor(TimeSpan.FromSeconds(2));
        Assert.Single(control.DesktopStarts);
    }

    [Fact]
    public void A_packaged_app_starts_through_its_app_id()
    {
        const string AppId = "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App";
        AppGroup app = App("g1", Proc(11, @"C:\Program Files\WindowsApps\Notepad\Notepad.exe"));
        control.Run(app, windows: 1, exitsAfter: TimeSpan.FromSeconds(1));
        control.PackagedIds[app.Processes[0].Key] = AppId;
        control.NextPid = 600;
        AppRestarter restarter = NewRestarter();

        Assert.True(restarter.Restart(app));
        TickFor(TimeSpan.FromSeconds(1.5));

        Assert.Equal([AppId], control.PackagedStarts);
        Assert.Empty(control.DesktopStarts);
        Assert.Equal(AppActionPhase.Restarted, restarter.Status!.Phase);
        Assert.Equal(600, restarter.Status.StartedProcessId);
    }

    [Fact]
    public void An_app_that_does_not_close_in_ten_seconds_is_not_ended()
    {
        AppGroup app = App("g1", Proc(11, AppPath));
        control.Run(app, windows: 1, exitsAfter: null);
        AppRestarter restarter = NewRestarter();

        Assert.True(restarter.Restart(app));
        TickFor(TimeSpan.FromSeconds(9.5));
        Assert.Equal(AppActionPhase.Closing, restarter.Status!.Phase);

        TickFor(TimeSpan.FromSeconds(1));
        Assert.Equal(AppActionPhase.NotClosed, restarter.Status!.Phase);
        Assert.False(restarter.IsBusy);
        Assert.Empty(control.Ended);
        Assert.Empty(control.DesktopStarts);
        Assert.Equal(TimeSpan.FromSeconds(10), AppRestarter.CloseWait);
        Assert.Equal(TimeSpan.FromMilliseconds(500), AppRestarter.PollInterval);
    }

    [Fact]
    public void An_app_without_windows_is_not_closed_at_once()
    {
        AppGroup app = App("g1", Proc(11, AppPath));
        control.Run(app, windows: 0, exitsAfter: null);
        AppRestarter restarter = NewRestarter();

        Assert.True(restarter.Restart(app));

        Assert.Equal(AppActionPhase.NotClosed, restarter.Status!.Phase);
        Assert.False(restarter.IsBusy);
        Assert.Empty(control.Ended);
        Assert.Empty(control.DesktopStarts);
    }

    [Fact]
    public void An_app_that_exited_before_the_close_is_started_without_asking_to_end_it()
    {
        AppGroup app = App("g1", Proc(11, AppPath));
        control.Run(app, windows: 1, exitsAfter: null);
        control.Exit(app.Processes[0].Key);
        control.NextPid = 800;
        AppRestarter restarter = NewRestarter();

        Assert.True(restarter.Restart(app));
        Assert.Equal(AppActionPhase.Closing, restarter.Status!.Phase);

        TickFor(AppRestarter.PollInterval);
        Assert.Equal([AppPath], control.DesktopStarts);
        Assert.Equal(AppActionPhase.Restarted, restarter.Status!.Phase);
        Assert.Empty(control.Ended);
    }

    [Fact]
    public void A_tick_inside_the_start_does_not_start_the_app_twice()
    {
        AppGroup app = App("g1", Proc(11, AppPath));
        control.Run(app, windows: 1, exitsAfter: TimeSpan.Zero);
        AppRestarter restarter = NewRestarter();
        control.OnStart = () => restarter.Tick();
        Assert.True(restarter.Restart(app));

        TickFor(AppRestarter.PollInterval);

        Assert.Single(control.DesktopStarts);
        Assert.Equal(AppActionPhase.Restarted, restarter.Status!.Phase);
    }

    [Fact]
    public void A_failed_start_keeps_the_reason_for_the_log()
    {
        AppGroup app = App("g1", Proc(11, AppPath));
        control.Run(app, windows: 1, exitsAfter: TimeSpan.Zero);
        control.NextPid = null;
        control.StartError = "CreateProcess failed: Win32 error 5";
        AppRestarter restarter = NewRestarter();
        Assert.True(restarter.Restart(app));

        TickFor(AppRestarter.PollInterval);

        Assert.Equal(AppActionPhase.StartFailed, restarter.Status!.Phase);
        Assert.Equal("CreateProcess failed: Win32 error 5", restarter.StartError);
    }

    [Fact]
    public void CanRestart_follows_the_exclusions()
    {
        AppRestarter restarter = NewRestarter();

        Assert.True(restarter.CanRestart(App("g1", Proc(11, AppPath))));
        Assert.False(restarter.CanRestart(App("g2", Proc(21, @"C:\Windows\explorer.exe"))));
        Assert.False(restarter.CanRestart(App("g3", Proc(31, @"C:\Apps\Clearloft.exe"))));
        Assert.False(restarter.CanRestart(App("g4", Proc(41, AppPath, session: 2))));
        Assert.False(restarter.CanRestart(App("g5", Proc(51, null))));
    }

    [Fact]
    public void End_and_restart_needs_a_not_closed_status_first()
    {
        AppGroup app = App("g1", Proc(11, AppPath));
        control.Run(app, windows: 1, exitsAfter: null);
        AppRestarter restarter = NewRestarter();

        Assert.False(restarter.EndAndRestart("g1"));
        Assert.Null(restarter.Status);

        // Closing is not enough either.
        Assert.True(restarter.Restart(app));
        Assert.False(restarter.EndAndRestart("g1"));
        Assert.Empty(control.Ended);
    }

    [Fact]
    public void End_and_restart_ends_then_starts()
    {
        ProcessMemory a = Proc(11, AppPath);
        ProcessMemory b = Proc(12, AppPath);
        ProcessMemory gone = Proc(13, AppPath);
        AppGroup app = App("g1", a, b, gone);
        control.Run(app, windows: 0, exitsAfter: null);
        control.Exit(gone.Key);
        control.NextPid = 700;
        AppRestarter restarter = NewRestarter();
        Assert.True(restarter.Restart(app));
        Assert.Equal(AppActionPhase.NotClosed, restarter.Status!.Phase);

        Assert.False(restarter.EndAndRestart("other"));
        Assert.True(restarter.EndAndRestart("g1"));

        Assert.Equal([a.Key, b.Key], control.Ended);
        Assert.Equal(AppActionPhase.Ending, restarter.Status!.Phase);
        Assert.True(restarter.IsBusy);

        TickFor(AppRestarter.PollInterval);
        Assert.Equal([AppPath], control.DesktopStarts);
        Assert.Equal(new AppActionStatus("g1", "LEAKY", AppActionPhase.Restarted, 700), restarter.Status);
    }

    [Fact]
    public void A_process_that_cannot_be_ended_fails()
    {
        ProcessMemory p = Proc(11, AppPath);
        AppGroup app = App("g1", p);
        control.Run(app, windows: 0, exitsAfter: null);
        control.Unendable.Add(p.Key);
        AppRestarter restarter = NewRestarter();
        Assert.True(restarter.Restart(app));

        restarter.EndAndRestart("g1");
        TickFor(TimeSpan.FromSeconds(11));

        Assert.Equal(AppActionPhase.Failed, restarter.Status!.Phase);
        Assert.False(restarter.IsBusy);
        Assert.Empty(control.DesktopStarts);
        Assert.Empty(control.PackagedStarts);
    }

    [Fact]
    public void Excluded_apps_are_refused()
    {
        AppGroup system = App("g1", Proc(11, AppPath), Proc(12, @"c:\windows\System32\svchost.exe"));
        AppGroup clearloft = App("g2", Proc(21, @"C:\Users\me\AppData\Local\Clearloft\current\Clearloft.exe"));
        AppGroup otherSession = App("g3", Proc(31, AppPath, session: 2));
        AppGroup noPath = App("g4", Proc(41, null));
        control.Run(system, windows: 1, exitsAfter: TimeSpan.Zero);
        control.Run(clearloft, windows: 1, exitsAfter: TimeSpan.Zero);
        control.Run(otherSession, windows: 1, exitsAfter: TimeSpan.Zero);
        control.Run(noPath, windows: 1, exitsAfter: TimeSpan.Zero);
        AppRestarter restarter = NewRestarter();

        Assert.False(restarter.Restart(system));
        Assert.False(restarter.Restart(clearloft));
        Assert.False(restarter.Restart(otherSession));
        Assert.False(restarter.Restart(noPath));

        Assert.Empty(control.Closed);
        Assert.False(restarter.IsBusy);
    }

    [Fact]
    public void A_second_restart_while_busy_is_refused()
    {
        AppGroup a = App("g1", Proc(11, AppPath));
        AppGroup b = App("g2", Proc(21, @"C:\Apps\other.exe"));
        control.Run(a, windows: 1, exitsAfter: null);
        control.Run(b, windows: 1, exitsAfter: null);
        AppRestarter restarter = NewRestarter();

        Assert.True(restarter.Restart(a));
        Assert.False(restarter.Restart(b));

        Assert.Equal([a.Processes[0].Key], control.Closed);
        Assert.Equal("g1", restarter.Status!.AppId);
    }

    private AppRestarter NewRestarter() => current = new AppRestarter(control, time, Context);

    /// <summary>Advances the clock in poll steps and ticks after each one.</summary>
    private void TickFor(TimeSpan span)
    {
        for (TimeSpan done = TimeSpan.Zero; done < span; done += AppRestarter.PollInterval)
        {
            time.Advance(AppRestarter.PollInterval);
            current!.Tick();
        }
    }

    private static ProcessMemory Proc(int id, string? path, int session = Session) =>
        new(id, 0, Path.GetFileNameWithoutExtension(path) ?? $"p{id}", path, session,
            PrivateBytes: 1 << 20, WorkingSetBytes: 1 << 20, CpuTime: TimeSpan.Zero, HasVisibleWindow: true, CreateTime: 1000 + id);

    private static AppGroup App(string id, params ProcessMemory[] processes) =>
        new(id, processes[0].Name.ToUpperInvariant(), processes[0].ExecutablePath, processes);
}

/// <summary>An app control over a table of running processes, each with a scripted exit after its windows close.</summary>
internal sealed class FakeAppControl(TimeProvider time) : IAppControl
{
    private readonly Dictionary<ProcessKey, int> windows = [];
    private readonly Dictionary<ProcessKey, TimeSpan?> exitsAfterClose = [];
    private readonly Dictionary<ProcessKey, DateTimeOffset?> exitAt = [];

    public Dictionary<ProcessKey, string> PackagedIds { get; } = [];

    public HashSet<ProcessKey> Unendable { get; } = [];

    public List<ProcessKey> Closed { get; } = [];

    public List<ProcessKey> Ended { get; } = [];

    public List<string> DesktopStarts { get; } = [];

    public List<string> PackagedStarts { get; } = [];

    public int? NextPid { get; set; } = 100;

    public string? StartError { get; set; }

    /// <summary>Runs inside every start, to test a re-entrant call.</summary>
    public Action? OnStart { get; set; }

    public string? LastStartError => StartError;

    /// <summary>Runs the processes of <paramref name="app"/>; each exits <paramref name="exitsAfter"/> after its windows close (never when null).</summary>
    public void Run(AppGroup app, int windows, TimeSpan? exitsAfter)
    {
        foreach (ProcessMemory p in app.Processes)
        {
            this.windows[p.Key] = windows;
            exitsAfterClose[p.Key] = exitsAfter;
            exitAt[p.Key] = null;
        }
    }

    public void Exit(ProcessKey key) => exitAt[key] = DateTimeOffset.MinValue;

    public int CloseWindows(ProcessKey key)
    {
        if (!IsRunning(key))
        {
            return 0;
        }

        Closed.Add(key);
        int count = windows[key];
        if (count > 0 && exitsAfterClose[key] is { } after)
        {
            exitAt[key] = time.GetUtcNow() + after;
        }

        return count;
    }

    public bool IsRunning(ProcessKey key) =>
        exitAt.TryGetValue(key, out DateTimeOffset? at) && (at is null || time.GetUtcNow() < at);

    public bool End(ProcessKey key)
    {
        if (!IsRunning(key) || Unendable.Contains(key))
        {
            return false;
        }

        Ended.Add(key);
        exitAt[key] = DateTimeOffset.MinValue;
        return true;
    }

    public string? PackagedAppId(ProcessKey key) => PackagedIds.GetValueOrDefault(key);

    public int? StartDesktop(string path)
    {
        DesktopStarts.Add(path);
        OnStart?.Invoke();
        return NextPid;
    }

    public int? StartPackaged(string appUserModelId)
    {
        PackagedStarts.Add(appUserModelId);
        OnStart?.Invoke();
        return NextPid;
    }
}
