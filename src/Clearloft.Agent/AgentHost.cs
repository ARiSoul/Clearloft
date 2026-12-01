using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using Clearloft.Agent.Contracts;
using Clearloft.Localization;
using Clearloft.Memory;
using Clearloft.Memory.Windows;
using Clearloft.Updates;
using static Clearloft.Agent.NativeMethods;

namespace Clearloft.Agent;

/// <summary>
/// Wires the agent to Win32: the hidden window and its message loop, the tray icon and menu, the timers,
/// the memory sampling, the update checks and the pipe server. Everything except the pipe runs on one thread.
/// </summary>
internal sealed class AgentHost
{
    /// <summary>The environment variable that overrides the sampling interval, in seconds (positive integers only).</summary>
    public const string SampleSecondsVariable = "CLEARLOFT_AGENT_SAMPLE_SECONDS";

    private const string WindowClassName = "Clearloft.Agent.Window";
    private const uint TrayCallbackMessage = WM_APP + 1;
    private const uint UpdateDoneMessage = WM_APP + 2;
    private const nuint SampleTimerId = 1;
    private const nuint UpdateTimerId = 2;
    private const nuint CloseTimerId = 3;
    private const uint WS_EX_TOOLWINDOW = 0x0000_0080;
    private const uint UserTimerMaximum = 0x7FFF_FFFF;

    private static readonly TimeSpan DefaultSampleInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan UpdateTimerInterval = TimeSpan.FromMinutes(15);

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

    /// <summary>The result of the last update check, handed from the worker to the window thread.</summary>
    private UpdateResult? _updateResult;

    private AgentHost(Mutex mutex, AgentSettingsStore store)
    {
        _mutex = mutex;
        _store = store;
        _settings = store.Load();
        _schedule.LastCheckUtc = _settings.LastUpdateCheckUtc;
        _monitor = new MemoryMonitor(_reader, TimeProvider.System);
        _startup = new AgentStartup(new CurrentUserRunKey(), Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Clearloft.Agent.exe"));
        _state = new AgentState(AgentVersion, () => PostMessage(_hwnd, WM_CLOSE, 0, 0));
        _state.Publish(new AgentStatus(null, _settings.LastUpdateCheckUtc));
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

        _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
        _tray = new TrayIcon(_hwnd, TrayCallbackMessage, Path.Combine(AppContext.BaseDirectory, "Assets", "Clearloft.ico"));
        _tray.Add();

        SetTimer(_hwnd, SampleTimerId, ToTimerMs(SampleInterval()), 0);
        SetTimer(_hwnd, UpdateTimerId, ToTimerMs(UpdateTimerInterval), 0);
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
                _tray?.ShowMenu(_state.BuildMenu(_startup.IsEnabled, _settings.CheckForUpdates), x, y);
                break;

            case WM_LBUTTONDBLCLK:
            case NIN_BALLOONUSERCLICK:
                StartApp();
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
        }
        else if (id == UpdateTimerId && _schedule.IsDue())
        {
            StartUpdateCheck();
        }
        else if (id == CloseTimerId)
        {
            Shutdown(0);
        }
    }

    private void Sample()
    {
        try
        {
            _monitor.Sample();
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
        if (result is not { Succeeded: true } || _shutDown)
        {
            return;
        }

        _schedule.MarkChecked();
        AgentSettings settings = _settings with { LastUpdateCheckUtc = _schedule.LastCheckUtc };
        _state.Publish(new AgentStatus(result.Version, _schedule.LastCheckUtc));
        if (result.Version is { } version && UpdateNotices.ShouldNotify(version, settings.LastNotifiedVersion))
        {
            _tray?.ShowNotice(Loc.Format("Notice_UpdateTitle", version), Loc.Get("Notice_UpdateText"));
            settings = settings with { LastNotifiedVersion = version };
        }

        Save(settings);
    }

    private void Save(AgentSettings settings)
    {
        _settings = settings;
        _store.Save(settings);
    }

    /// <summary>Starts Clearloft.exe from the agent's folder. Does nothing when it is not there.</summary>
    private static unsafe void StartApp()
    {
        string folder = AppContext.BaseDirectory;
        string path = Path.Combine(folder, "Clearloft.exe");
        if (!File.Exists(path))
        {
            return;
        }

        // CreateProcessW may write to the command line, so it gets its own buffer.
        char[] commandLine = ("\"" + path + "\"\0").ToCharArray();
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
        if (_powerNotification != 0)
        {
            UnregisterSuspendResumeNotification(_powerNotification);
        }

        _tray?.Dispose();
        DestroyWindow(_hwnd);
        PostQuitMessage(exitCode);
        _reader.Dispose();

        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Not owned by this thread any more: the handle closes with the process.
        }
    }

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

    private sealed record UpdateResult(bool Succeeded, string? Version);
}
