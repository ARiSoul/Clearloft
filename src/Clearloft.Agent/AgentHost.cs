using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using Clearloft.Agent.Contracts;
using Clearloft.Core;
using Clearloft.Localization;
using Clearloft.Memory;
using Clearloft.Memory.Focus;
using Clearloft.Memory.Windows;
using Clearloft.Updates;
using static Clearloft.Agent.NativeMethods;

namespace Clearloft.Agent;

/// <summary>
/// Wires the agent to Win32: the hidden window and its message loop, the tray icon and menu, the timers,
/// the memory sampling, the update checks and the pipe server. Everything except the pipe runs on one thread.
/// </summary>
internal sealed partial class AgentHost
{
    /// <summary>The environment variable that overrides the sampling interval, in seconds (positive integers only).</summary>
    public const string SampleSecondsVariable = "CLEARLOFT_AGENT_SAMPLE_SECONDS";

    /// <summary>
    /// For memory measurements only, like <see cref="AgentDiagnostics.Variable"/>: when this environment variable is
    /// "1" at start, the first sample is followed by a full day of synthetic history for the apps it found, so a
    /// measurement sees full rings at once. Off by default.
    /// </summary>
    public const string DiagSeedVariable = "CLEARLOFT_AGENT_DIAG_SEED";

    private const string WindowClassName = "Clearloft.Agent.Window";
    private const uint TrayCallbackMessage = WM_APP + 1;
    private const uint UpdateDoneMessage = WM_APP + 2;
    private const uint ViewRequestedMessage = WM_APP + 3;
    private const uint WorkQueuedMessage = WM_APP + 4;
    private const nuint SampleTimerId = 1;
    private const nuint UpdateTimerId = 2;
    private const nuint CloseTimerId = 3;
    private const nuint CompactTimerId = 4;

    // ActionTimerId = 5 is in AgentHost.Restart.cs.
    private const nuint FocusTimerId = 6;
    private const uint WS_EX_TOOLWINDOW = 0x0000_0080;
    private const uint UserTimerMaximum = 0x7FFF_FFFF;

    private static readonly TimeSpan DefaultSampleInterval = TimeSpan.FromSeconds(60);

    /// <summary>The sampling interval while the Memory view keeps the lease.</summary>
    private static readonly TimeSpan ViewSampleInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan UpdateTimerInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan CompactTimerInterval = TimeSpan.FromMinutes(10);

    /// <summary>The focus tick while the before/after measure runs, so its 10 s and 60 s hold in the 60-second mode too.</summary>
    private static readonly TimeSpan FocusTickInterval = TimeSpan.FromSeconds(1);

    /// <summary>How often the agent looks for leaks. The history still records every minute; a leak takes hours.</summary>
    private static readonly TimeSpan LeakAnalysisInterval = TimeSpan.FromMinutes(10);

    /// <summary>How long <c>WM_CLOSE</c> waits before the shutdown, so the pipe can still send the answer to <c>exit</c>.</summary>
    private static readonly TimeSpan CloseDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>The one host of the process, found by the window procedure.</summary>
    private static AgentHost? s_current;

    private readonly Mutex _mutex;
    private readonly AgentSettingsStore _store;
    private readonly AgentState _state;
    private readonly AgentStartup _startup;
    private readonly IUpdateChecker? _checker = CreateUpdateChecker();
    private readonly UpdateCheckSchedule _schedule = new(TimeProvider.System);
    private readonly WindowsMemoryReader _reader = new();
    private readonly MemoryMonitor _monitor;
    private readonly CancellationTokenSource _stop = new();
    private readonly PendingNotice _notice = new();
    private readonly LeakNoticeThrottle _leakThrottle = new(TimeProvider.System);

    /// <summary>The trends of the views, reused until the history records again (once a minute).</summary>
    private readonly TrendCache _trends = new();

    /// <summary>Decides when a sample is followed by a compaction (about once a minute in the 2-second mode).</summary>
    private readonly CompactionPolicy _compaction = new();

    private readonly WindowsProcessController _processes = new();
    private readonly FocusJournalFile _focusJournal;
    private readonly HardFaultFocusMeter _focusMeter = new();
    private readonly FocusSession _focus;
    private readonly AppRestarter _restarter;

    /// <summary>The full app list of the last sample, kept only while focus mode is not off or the Memory view is open.</summary>
    private IReadOnlyList<AppGroup> _lastApps = [];

    /// <summary>The foreground hook, from start until <see cref="Shutdown"/>; 0 when it could not be set.</summary>
    private nint _foregroundHook;
    private bool _focusTimerOn;
    private bool _focusSaveErrorLogged;
    private bool _focusFailureLogged;

    /// <summary>The last foreground process that is not the agent: the app that focus mode keeps active.</summary>
    private readonly ForegroundTracker _foreground = new(Environment.ProcessId, ImageNameOf);

    /// <summary>True until the first sample when <see cref="DiagSeedVariable"/> is "1".</summary>
    private bool _seedPending = Environment.GetEnvironmentVariable(DiagSeedVariable) == "1";

    /// <summary>The suspects list of the last sample. The monitor makes a new list only when it analyses again.</summary>
    private IReadOnlyList<LeakSuspect>? _lastSuspects;

    /// <summary>The last notice shown: decides what a click opens. A timed-out notice stays in the notification centre, so only a click or a newer notice changes it.</summary>
    private ShownNotice? _lastNotice;

    private AgentSettings _settings;
    private nint _hwnd;
    private uint _taskbarCreatedMessage;
    private nint _powerNotification;
    private TrayIcon? _tray;
    private AgentServer? _server;
    private bool _checking;
    private bool _sampleFailureLogged;
    private bool _shutDown;
    private int _exitCode;

    /// <summary>True in the 2-second mode. Written on the window thread; the pipe thread reads it to skip needless posts.</summary>
    private bool _viewMode;

    /// <summary>The result of the last update check, handed from the worker to the window thread.</summary>
    private UpdateResult? _updateResult;

    private AgentHost(Mutex mutex, AgentSettingsStore store)
    {
        _mutex = mutex;
        _store = store;
        _settings = store.Load();
        _schedule.LastCheckUtc = _settings.LastUpdateCheckUtc;
        _monitor = new MemoryMonitor(_reader, TimeProvider.System, LeakAnalysisInterval);
        _startup = new AgentStartup(new CurrentUserRunKey(), Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Clearloft.Agent.exe"));

        // The status stays empty until this process completes a check: a saved stamp says nothing about the
        // version found then, so the window must not trust it. The saved stamp still drives the schedule.
        _state = new AgentState(
            AgentVersion,
            () => PostMessage(_hwnd, WM_CLOSE, 0, 0),
            new ViewLease(TimeProvider.System),
            OnViewRequestedFromPipe,
            () => PostMessage(_hwnd, WorkQueuedMessage, 0, 0));

        _focusJournal = new FocusJournalFile(store.Folder);
        _focus = new FocusSession(
            new FocusMode(_processes, _focusJournal, TimeProvider.System, FocusContext(_settings)),
            _focusMeter,
            TimeProvider.System);
        _restarter = new AppRestarter(new WindowsAppControl(), TimeProvider.System, RestartContext(_settings));

        // Start state: the 60-second mode, without the PDH query and its memory.
        _reader.IncludeListCounters = false;
    }

    /// <summary>The informational version of the agent, without the "+metadata" part.</summary>
    public static string AgentVersion { get; } =
        typeof(AgentHost).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";

    /// <summary>Runs the agent until it exits. The calling thread owns <paramref name="mutex"/> and becomes the window thread.</summary>
    /// <returns>The process exit code.</returns>
    public static int Run(Mutex mutex, AgentSettingsStore store)
    {
        var host = new AgentHost(mutex, store);
        s_current = host;
        return host.RunLoop();
    }

    private unsafe int RunLoop()
    {
        // Before anything can turn focus mode on: undo the changes of an agent that crashed.
        RestoreFocusJournal();

        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        nint instance = GetModuleHandle(null);
        fixed (char* className = WindowClassName)
        {
            var windowClass = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &WindowProcedure,
                hInstance = instance,
                lpszClassName = className,
            };
            if (RegisterClassEx(&windowClass) == 0)
            {
                throw new InvalidOperationException($"RegisterClassExW failed with error {Marshal.GetLastPInvokeError()}.");
            }

            // A hidden top-level window, not a message-only one: only top-level windows get the TaskbarCreated broadcast.
            _hwnd = CreateWindowEx(WS_EX_TOOLWINDOW, className, className, 0, 0, 0, 0, 0, 0, 0, instance, 0);
            if (_hwnd == 0)
            {
                throw new InvalidOperationException($"CreateWindowExW failed with error {Marshal.GetLastPInvokeError()}.");
            }
        }

        // For the agent's whole life: while focus mode is off, it only tracks the user's app.
        HookForeground();

        _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
        _tray = new TrayIcon(_hwnd, TrayCallbackMessage, Path.Combine(AppContext.BaseDirectory, "Assets", "Clearloft.ico"));
        _tray.Add();

        SetTimer(_hwnd, SampleTimerId, ToTimerMs(SampleInterval()), 0);
        SetTimer(_hwnd, UpdateTimerId, ToTimerMs(UpdateTimerInterval), 0);
        SetTimer(_hwnd, CompactTimerId, ToTimerMs(CompactTimerInterval), 0);
        _powerNotification = RegisterSuspendResumeNotification(_hwnd, DEVICE_NOTIFY_WINDOW_HANDLE);

        _server = new AgentServer(AgentProtocol.PipeName(), AgentVersion, _state);
        _server.Start();

        StartUpdateCheck();

        MSG message;
        while (GetMessage(&message, 0, 0, 0) > 0)
        {
            TranslateMessage(&message);
            DispatchMessage(&message);
        }

        Shutdown(_exitCode);
        return _exitCode;
    }

    [UnmanagedCallersOnly]
    private static nint WindowProcedure(nint hwnd, uint message, nint wParam, nint lParam)
    {
        AgentHost? host = s_current;
        if (host is null || host._hwnd != hwnd)
        {
            return DefWindowProc(hwnd, message, wParam, lParam);
        }

        try
        {
            return host.OnMessage(message, wParam, lParam);
        }
        catch (Exception e)
        {
            // An exception must not leave the window procedure: it would end the process without a log.
            AgentCrashLog.Write(e);
            host.Shutdown(1);
            return 0;
        }
    }

    private nint OnMessage(uint message, nint wParam, nint lParam)
    {
        if (message == _taskbarCreatedMessage && message != 0)
        {
            _tray?.Add();
            ShowPendingNotice();
            return 0;
        }

        switch (message)
        {
            case TrayCallbackMessage:
                OnTrayEvent((uint)(lParam & 0xFFFF), (short)(wParam & 0xFFFF), (short)((wParam >> 16) & 0xFFFF));
                return 0;

            case WM_COMMAND:
                OnMenuItem((int)(wParam & 0xFFFF));
                return 0;

            case WM_TIMER:
                OnTimer((nuint)wParam);
                return 0;

            case UpdateDoneMessage:
                OnUpdateDone();
                return 0;

            case ViewRequestedMessage:
                EnterViewMode();
                return 0;

            case WorkQueuedMessage:
                OnWorkQueued();
                return 0;

            case WM_POWERBROADCAST:
                if (wParam == PBT_APMRESUMEAUTOMATIC && _schedule.IsDueAfterResume())
                {
                    StartUpdateCheck();
                }

                return 1;

            case WM_CLOSE:
                // The exit request posts WM_CLOSE before its answer is written; stopping the server at once would cut it off.
                SetTimer(_hwnd, CloseTimerId, ToTimerMs(CloseDelay), 0);
                return 0;

            case WM_ENDSESSION:
                if (wParam != 0)
                {
                    Shutdown(0);
                }

                return 0;

            default:
                return DefWindowProc(_hwnd, message, wParam, lParam);
        }
    }

    private void OnTrayEvent(uint trayEvent, int x, int y)
    {
        switch (trayEvent)
        {
            case WM_CONTEXTMENU:
                _tray?.ShowMenu(
                    _state.BuildMenu(_startup.IsEnabled, _settings.CheckForUpdates, _settings.Notifications, _focus.Phase != FocusPhase.Off),
                    x,
                    y);
                break;

            case WM_LBUTTONDBLCLK:
                StartApp();
                break;

            case NIN_BALLOONUSERCLICK:
                ShownNotice? clicked = _lastNotice;
                _lastNotice = null;
                StartApp(clicked?.LeakAppId is { } appId ? LaunchArguments.ForMemory(appId) : null);
                break;
        }
    }

    private void OnMenuItem(int id)
    {
        switch (id)
        {
            case AgentState.MenuOpen:
            case AgentState.MenuUpdate:
                StartApp();
                break;

            case AgentState.MenuStartWithWindows:
                ToggleStartWithWindows();
                break;

            case AgentState.MenuCheckForUpdates:
                Save(_settings with { CheckForUpdates = !_settings.CheckForUpdates });
                if (_settings.CheckForUpdates && _schedule.IsDue())
                {
                    StartUpdateCheck();
                }

                break;

            case AgentState.MenuNotifications:
                Save(_settings with { Notifications = !_settings.Notifications });
                if (_settings.Notifications)
                {
                    ShowPendingNotice();
                }

                break;

            case AgentState.MenuFocus:
                SetFocus(_focus.Phase == FocusPhase.Off);
                break;

            case AgentState.MenuExit:
                Shutdown(0);
                break;
        }
    }

    private void OnTimer(nuint id)
    {
        if (id == SampleTimerId)
        {
            Sample();
            if (_focus.Phase != FocusPhase.Off && !_focus.NeedsFastTicks)
            {
                FocusTick();
            }
        }
        else if (id == FocusTimerId)
        {
            FocusTick();
        }
        else if (id == ActionTimerId)
        {
            RunAction(_restarter.Tick);
        }
        else if (id == UpdateTimerId && _schedule.IsDue())
        {
            StartUpdateCheck();
        }
        else if (id == CloseTimerId)
        {
            Shutdown(0);
        }
        else if (id == CompactTimerId)
        {
            Compact();
        }
    }

    /// <summary>
    /// Runs on a pipe thread for each snapshot request: only posts a message, and only when the host is not in the
    /// 2-second mode already. A request that renews the lease while the host leaves that mode can still see the mode
    /// on and post nothing; <see cref="LeaveViewMode"/> checks the lease again after it turns the mode off.
    /// </summary>
    private void OnViewRequestedFromPipe()
    {
        if (!Volatile.Read(ref _viewMode))
        {
            PostMessage(_hwnd, ViewRequestedMessage, 0, 0);
        }
    }

    /// <summary>Switches to the 2-second mode with the PDH counters open, and takes a sample at once when <paramref name="sampleNow"/>.</summary>
    private void EnterViewMode(bool sampleNow = true)
    {
        if (_viewMode || _shutDown)
        {
            return;
        }

        Volatile.Write(ref _viewMode, true);
        _reader.IncludeListCounters = true;
        CreateStartup();
        SetTimer(_hwnd, SampleTimerId, ToTimerMs(ViewSampleInterval), 0);
        if (sampleNow)
        {
            Sample();
        }
    }

    /// <summary>
    /// Switches back to the normal interval, closes the PDH query and stops building views. The last view stays published,
    /// without its startup list.
    /// Runs from <see cref="Sample"/>, which then samples in whatever mode this leaves.
    /// </summary>
    private void LeaveViewMode()
    {
        // A full fence, then the lease again: a renewal that saw the mode still on did not post, so catch it here.
        Interlocked.Exchange(ref _viewMode, false);
        if (_state.Lease.IsActive)
        {
            EnterViewMode(sampleNow: false);
            return;
        }

        _reader.IncludeListCounters = false;
        SetTimer(_hwnd, SampleTimerId, ToTimerMs(SampleInterval()), 0);
        DropStartup();

        // The 2-second mode allocated a view every sample: give that memory back at once, as after an update check.
        Compact();
    }

    private void Sample()
    {
        if (_viewMode && !_state.Lease.IsActive)
        {
            LeaveViewMode();
        }

        try
        {
            MemorySnapshot snapshot = _monitor.Sample();

            // Focus mode needs the full list (it forgets processes missing from it), and a restart from the Memory
            // view looks its app id up in it; otherwise the list is not kept.
            _lastApps = _focus.Phase == FocusPhase.Off && !_viewMode ? [] : snapshot.Apps;
            if (_seedPending)
            {
                _seedPending = false;
                _monitor.SeedForDiagnostics(snapshot);
            }

            // A new suspects list means that the monitor analysed again.
            bool analysed = !ReferenceEquals(snapshot.Suspects, _lastSuspects);
            NotifyLeaks(snapshot);
            if (_viewMode)
            {
                MemoryView view = MemoryViewBuilder.Build(snapshot, _monitor.History, hasHistory: true, _trends, _focus.Status, _restarter.Status, _restarter.CanRestart);
                _state.PublishMemory(view with { Startup = StartupViews(snapshot.Apps) });
            }

            // Give back the garbage of the per-sample work: the non-concurrent GC keeps it committed otherwise.
            if (_compaction.AfterSample(_monitor.History, _viewMode, analysed))
            {
                CompactNow();
            }
        }
        catch (Exception e)
        {
            if (!_sampleFailureLogged)
            {
                _sampleFailureLogged = true;
                AgentCrashLog.Write(e, "A memory sample failed. The agent skips failed samples and keeps running.");
            }
        }
    }

    private void ToggleStartWithWindows()
    {
        try
        {
            bool enable = !_startup.IsEnabled;
            if (enable)
            {
                _startup.Enable();
            }
            else
            {
                _startup.Disable();
            }

            Save(_settings with { StartWithWindows = enable });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            // The Run key is not writable: the menu shows the real state the next time it opens.
        }
    }

    private void StartUpdateCheck()
    {
        if (_checking || _shutDown || !_settings.CheckForUpdates || _checker is not { IsInstalled: true } checker)
        {
            return;
        }

        _checking = true;
        CancellationToken ct = _stop.Token;
        nint hwnd = _hwnd;
        _ = Task.Run(async () =>
        {
            UpdateResult result;
            try
            {
                result = new UpdateResult(true, await checker.CheckAsync(ct).ConfigureAwait(false));
            }
            catch (Exception)
            {
                // A failed check is silent: no notice, and the next due time tries again.
                result = new UpdateResult(false, null);
            }

            Volatile.Write(ref _updateResult, result);
            PostMessage(hwnd, UpdateDoneMessage, 0, 0);
        });
    }

    private void OnUpdateDone()
    {
        _checking = false;
        UpdateResult? result = Interlocked.Exchange(ref _updateResult, null);
        if (_shutDown)
        {
            return;
        }

        // An update check allocates much more than a sample (HTTP, TLS, JSON): give that memory back at once.
        Compact();
        if (result is not { Succeeded: true })
        {
            return;
        }

        _schedule.MarkChecked();
        _state.Publish(new AgentStatus(result.Version, _schedule.LastCheckUtc));
        Save(_settings with { LastUpdateCheckUtc = _schedule.LastCheckUtc });
        _notice.Offer(result.Version, _settings.LastNotifiedVersion);
        ShowPendingNotice();
    }

    /// <summary>
    /// Shows the pending update notice. Only a notice that Windows accepted is remembered in agent.json; otherwise it
    /// stays pending for the next <c>TaskbarCreated</c> or the next check result.
    /// </summary>
    private void ShowPendingNotice()
    {
        if (_shutDown || !_settings.Notifications || _tray is not { } tray)
        {
            return;
        }

        string? shown = _notice.TryShow(version =>
        {
            bool accepted = tray.ShowNotice(Loc.Format("Notice_UpdateTitle", version), Loc.Get("Notice_UpdateText"));
            if (accepted)
            {
                _lastNotice = ShownNotice.Update;
            }

            return accepted;
        });
        if (shown is not null)
        {
            Save(_settings with { LastNotifiedVersion = shown });
        }
    }

    /// <summary>
    /// After a sample that analysed again: shows a notice for the suspect with the largest growth that is not throttled.
    /// One notice at a time: the others wait for the next analysis. Nothing happens while notifications are off.
    /// </summary>
    private void NotifyLeaks(MemorySnapshot snapshot)
    {
        if (ReferenceEquals(snapshot.Suspects, _lastSuspects))
        {
            return;
        }

        _lastSuspects = snapshot.Suspects;
        if (!AgentFeatures.LeakNotices || !_settings.Notifications || _shutDown || _tray is not { } tray)
        {
            return;
        }

        LeakSuspect? next = _leakThrottle.Pick(snapshot.Suspects);
        if (next is null)
        {
            return;
        }

        int hours = LeakNoticeThrottle.WholeHours(next.Trend.SinceUtc, snapshot.AtUtc);
        string text = Loc.Format("Notice_LeakText", ByteSize.Format(next.Trend.GrowthBytes), hours);
        if (tray.ShowNotice(Loc.Format("Notice_LeakTitle", next.DisplayName), text))
        {
            _leakThrottle.MarkShown(next.AppId);
            _lastNotice = ShownNotice.ForLeak(next.AppId);
        }
    }

    private void Save(AgentSettings settings)
    {
        _settings = settings;
        _store.Save(settings);
    }

    /// <summary>The command line for <paramref name="path"/>: the quoted path, then <paramref name="arguments"/> when given.</summary>
    internal static string CommandLine(string path, string? arguments) =>
        "\"" + path + "\"" + (arguments is null ? "" : " " + arguments);

    /// <summary>Starts Clearloft.exe from the agent's folder. Does nothing when it is not there.</summary>
    private static unsafe void StartApp(string? arguments = null)
    {
        string folder = AppContext.BaseDirectory;
        string path = Path.Combine(folder, "Clearloft.exe");
        if (!File.Exists(path))
        {
            return;
        }

        // CreateProcessW may write to the command line, so it gets its own buffer.
        char[] commandLine = (CommandLine(path, arguments) + "\0").ToCharArray();
        var startup = new STARTUPINFOW { cb = (uint)sizeof(STARTUPINFOW) };
        PROCESS_INFORMATION process;
        fixed (char* application = path)
        fixed (char* command = commandLine)
        fixed (char* directory = folder)
        {
            if (CreateProcess(application, command, 0, 0, false, 0, 0, directory, &startup, &process))
            {
                CloseHandle(process.hThread);
                CloseHandle(process.hProcess);
            }
        }
    }

    /// <summary>The one exit path: stops the server, removes the icon, destroys the window, ends the loop and releases the mutex.</summary>
    private void Shutdown(int exitCode)
    {
        if (_shutDown)
        {
            return;
        }

        _shutDown = true;
        _exitCode = exitCode;
        _stop.Cancel();

        // Before the server stops: every way out (Exit, the exit request, WM_ENDSESSION) restores the processes.
        TurnFocusOff(_focus);
        Unhook();

        try
        {
            _server?.DisposeAsync().AsTask().Wait();
        }
        catch (AggregateException)
        {
            // The server is stopping anyway; nothing else to do.
        }

        KillTimer(_hwnd, SampleTimerId);
        KillTimer(_hwnd, UpdateTimerId);
        KillTimer(_hwnd, CloseTimerId);
        KillTimer(_hwnd, CompactTimerId);
        KillTimer(_hwnd, FocusTimerId);
        KillTimer(_hwnd, ActionTimerId);
        if (_powerNotification != 0)
        {
            UnregisterSuspendResumeNotification(_powerNotification);
        }

        _tray?.Dispose();
        DestroyWindow(_hwnd);
        PostQuitMessage(exitCode);
        _reader.Dispose();
        _focusMeter.Dispose();

        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Not owned by this thread any more: the handle closes with the process.
        }
    }

    /// <summary>
    /// A full, compacting collection that also returns free memory to Windows: after update checks, when leaving the
    /// 2-second mode and every 10 minutes. Samples compact through <see cref="CompactionPolicy"/>.
    /// </summary>
    private void Compact()
    {
        _compaction.Compacted(_monitor.History);
        CompactNow();
    }

    private static void CompactNow() =>
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

    /// <summary>The update checker, or null when Velopack cannot start: the agent then runs without update checks.</summary>
    private static IUpdateChecker? CreateUpdateChecker()
    {
        try
        {
            return new VelopackUpdateChecker();
        }
        catch (Exception e)
        {
            AgentCrashLog.Write(e, "The update checker could not start. The agent runs without update checks.");
            return null;
        }
    }

    private static TimeSpan SampleInterval()
    {
        string? value = Environment.GetEnvironmentVariable(SampleSecondsVariable);
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : DefaultSampleInterval;
    }

    private static uint ToTimerMs(TimeSpan interval) =>
        (uint)Math.Min((long)interval.TotalMilliseconds, UserTimerMaximum);

    /// <summary>The kind of notice on screen: an update (no app id) or a leak of one app.</summary>
    private sealed record ShownNotice(string? LeakAppId)
    {
        public static readonly ShownNotice Update = new((string?)null);

        public static ShownNotice ForLeak(string appId) => new(appId);
    }

    private sealed record UpdateResult(bool Succeeded, string? Version);
}
