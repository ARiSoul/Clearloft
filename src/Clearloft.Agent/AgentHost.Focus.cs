using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Clearloft.Agent.Contracts;
using Clearloft.Memory.Focus;
using static Clearloft.Agent.NativeMethods;

namespace Clearloft.Agent;

/// <summary>
/// The focus mode wiring of the host: the setFocus request and the tray item, the 1 s measure timer, the foreground
/// hook, the journal restore at start and the shutdown step. The logic lives in <see cref="FocusSession"/>.
/// </summary>
internal sealed partial class AgentHost
{
    /// <summary>Carries out the pipe requests that need the window thread.</summary>
    private void OnWorkQueued()
    {
        while (_state.Work.TryDequeue(out AgentRequest? request))
        {
            if (_shutDown)
            {
                continue;
            }

            if (request.Command == AgentCommands.SetFocus && request.Enable is bool enable)
            {
                SetFocus(enable);
            }
            else if (request.Command == AgentCommands.RestartApp && request.AppId is { } restartId)
            {
                RestartApp(restartId);
            }
            else if (request.Command == AgentCommands.EndAndRestartApp && request.AppId is { } endId)
            {
                EndAndRestartApp(endId);
            }
            else if (request.Command == AgentCommands.SetStartupApp && request.AppId is { } startupId && request.Enable is bool startupOn)
            {
                SetStartupApp(startupId, startupOn);
            }
            else if (request.Command == AgentCommands.RefreshStartup)
            {
                RefreshStartup();
            }
        }
    }

    /// <summary>The one path of the setFocus request and the tray item.</summary>
    private void SetFocus(bool enable)
    {
        RunFocus(() =>
        {
            if (!enable)
            {
                _focus.RequestOff();
            }
            else if (_focus.Phase == FocusPhase.Off)
            {
                _focusSaveErrorLogged = false; // A failed save is logged once per focus session.
                _focus.RequestOn(_reader.ReadSystem());
            }
        });
    }

    /// <summary>Moves the focus session on, with a fresh sample just before it changes the processes.</summary>
    private void FocusTick()
    {
        RunFocus(() =>
        {
            if (_focus.ChangeIsDue)
            {
                Sample();
            }

            // The user's app, not the agent or the shell: a tray click leaves them in the foreground.
            _focus.Tick(_lastApps, _reader.ReadSystem(), _foreground.Pick(ForegroundProcessId()));
        });
    }

    /// <summary>The work of the foreground hook: focus mode follows the foreground window.</summary>
    private void OnForegroundChanged(nint window)
    {
        if (window == 0 || GetWindowThreadProcessId(window, out uint processId) == 0)
        {
            return;
        }

        // The agent itself (its tray menu) and the shell are ignored: the user's app keeps its priority.
        if (_foreground.Observe((int)processId) && _focus.Phase != FocusPhase.Off)
        {
            RunFocus(() => _focus.OnForeground((int)processId, _lastApps));
        }
    }

    /// <summary>
    /// Runs one focus step, then publishes the status, starts or stops the 1 s timer, and
    /// logs a failed journal save once per focus session. A failed step is logged once; the agent keeps running.
    /// </summary>
    private void RunFocus(Action step)
    {
        if (_shutDown)
        {
            return;
        }

        try
        {
            step();
        }
        catch (Exception e)
        {
            if (!_focusFailureLogged)
            {
                _focusFailureLogged = true;
                AgentCrashLog.Write(e, "A focus mode step failed. The agent keeps running.");
            }
        }

        FocusStatus status = _focus.Status;
        _state.PublishFocus(status);
        if (_viewMode && _state.Memory is { } view && !ReferenceEquals(view.Focus, status))
        {
            _state.PublishMemory(view with { Focus = status });
        }

        bool fast = _focus.NeedsFastTicks;
        if (fast != _focusTimerOn)
        {
            _focusTimerOn = fast;
            if (fast)
            {
                SetTimer(_hwnd, FocusTimerId, ToTimerMs(FocusTickInterval), 0);
            }
            else
            {
                KillTimer(_hwnd, FocusTimerId);
            }
        }

        // The Memory view keeps the list too: a restart looks its app id up there.
        if (_focus.Phase == FocusPhase.Off && !_viewMode)
        {
            _lastApps = [];
        }

        if (_focusJournal.LastSaveError is { } error && !_focusSaveErrorLogged)
        {
            _focusSaveErrorLogged = true;
            AgentCrashLog.Write(error, "focus.json could not be saved. Focus mode keeps running, but a crash cannot be undone at the next start.");
        }
    }

    private unsafe void HookForeground()
    {
        _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, &OnForegroundEvent, 0, 0, WINEVENT_OUTOFCONTEXT);
        if (_foregroundHook == 0)
        {
            AgentCrashLog.WriteNote("SetWinEventHook failed. Focus mode cannot follow the foreground app.");
        }
    }

    /// <summary>The lower-case image name of a process ("explorer.exe"), or null when it cannot be read.</summary>
    private static unsafe string? ImageNameOf(int processId)
    {
        nint process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)processId);
        if (process == 0)
        {
            return null;
        }

        try
        {
            const int Capacity = 1024;
            char* buffer = stackalloc char[Capacity];
            uint size = Capacity;
            return QueryFullProcessImageName(process, 0, buffer, ref size)
                ? Path.GetFileName(new string(buffer, 0, (int)size)).ToLowerInvariant()
                : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private void Unhook()
    {
        if (_foregroundHook != 0)
        {
            UnhookWinEvent(_foregroundHook);
            _foregroundHook = 0;
        }
    }

    /// <summary>The out-of-context foreground event. It arrives on the window thread, through its message loop.</summary>
    [UnmanagedCallersOnly]
    private static void OnForegroundEvent(nint hook, uint eventType, nint window, int objectId, int childId, uint threadId, uint timeMs)
    {
        AgentHost? host = s_current;
        if (host is null || host._shutDown || hook != host._foregroundHook)
        {
            return;
        }

        try
        {
            host.OnForegroundChanged(window);
        }
        catch (Exception e)
        {
            // An exception must not leave the callback. RunFocus catches the focus step; this catches the rest.
            if (!host._focusFailureLogged)
            {
                host._focusFailureLogged = true;
                AgentCrashLog.Write(e, "The foreground hook failed. The agent keeps running.");
            }
        }
    }

    private static int ForegroundProcessId()
    {
        nint window = GetForegroundWindow();
        return window != 0 && GetWindowThreadProcessId(window, out uint processId) != 0 ? (int)processId : 0;
    }

    /// <summary>Restores the priorities that a crashed agent left in focus.json, and deletes it.</summary>
    private void RestoreFocusJournal()
    {
        try
        {
            int restored = FocusMode.RestoreJournal(_focusJournal, _processes);
            if (restored > 0)
            {
                AgentCrashLog.WriteNote(string.Create(
                    CultureInfo.InvariantCulture,
                    $"focus.json was left by an earlier agent: {restored} processes got their memory priority back."));
            }
        }
        catch (Exception e)
        {
            AgentCrashLog.Write(e, "focus.json could not be restored.");
        }
    }

    /// <summary>The shutdown step for focus mode: restores every process and deletes focus.json. Never throws.</summary>
    internal static void TurnFocusOff(FocusSession focus)
    {
        try
        {
            focus.RequestOff();
        }
        catch (Exception e)
        {
            AgentCrashLog.Write(e, "Focus mode could not be turned off at exit. The next start restores it from focus.json.");
        }
    }

    /// <summary>What focus mode skips: other sessions, Windows, the exclusions of agent.json, and the diagnostic scope.</summary>
    private static FocusExclusionContext FocusContext(AgentSettings settings)
    {
        using Process self = Process.GetCurrentProcess();
        string? scope = Environment.GetEnvironmentVariable(AgentDiagnostics.FocusScopeVariable);
        return new FocusExclusionContext(
            self.SessionId,
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            new HashSet<string>(settings.FocusExclusions ?? [], StringComparer.OrdinalIgnoreCase),
            string.IsNullOrWhiteSpace(scope) ? null : scope.Trim());
    }
}
