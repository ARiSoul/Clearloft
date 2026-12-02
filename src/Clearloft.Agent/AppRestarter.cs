using Clearloft.Agent.Contracts;
using Clearloft.Memory;
using Clearloft.Memory.Focus;
using Clearloft.Memory.Restart;

namespace Clearloft.Agent;

/// <summary>
/// Restarts one app group: it asks the windows to close, waits up to <see cref="CloseWait"/>, and starts the app again.
/// An app that does not close is ended only when the user asks (<see cref="EndAndRestart"/>). It only ends the
/// processes it captured (by id and create time) and only starts the captured app id or path.
/// </summary>
/// <remarks>Not thread-safe: the agent uses it from the window thread.</remarks>
internal sealed class AppRestarter(IAppControl control, TimeProvider time, FocusExclusionContext context)
{
    /// <summary>How long the polite close (and the end) may take before the restarter gives up.</summary>
    public static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(10);

    /// <summary>How often <see cref="Tick"/> should run while <see cref="IsBusy"/>.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    private IReadOnlyList<ProcessKey> _keys = [];
    private string? _packagedAppId;
    private string? _path;
    private DateTimeOffset _since;
    private bool _starting;

    /// <summary>The state of the last restart, or null before the first one.</summary>
    public AppActionStatus? Status { get; private set; }

    /// <summary>Why the last start failed (an HRESULT or a Win32 error, with the target), or null. For the log.</summary>
    public string? StartError { get; private set; }

    /// <summary>True while the restarter waits for the processes to exit.</summary>
    public bool IsBusy => Status?.Phase is AppActionPhase.Closing or AppActionPhase.Ending;

    /// <summary>True when <see cref="Restart"/> can accept the app: same exclusions, and a path to start it from.</summary>
    public bool CanRestart(AppGroup app) =>
        app.Processes.Count > 0
        && !app.Processes.Any(p => FocusExclusions.IsExcluded(p, context))
        && !string.IsNullOrEmpty(app.ExecutablePath ?? app.Processes[0].ExecutablePath);

    /// <summary>
    /// Starts the restart of <paramref name="app"/>. Refused while busy, for an empty group, and when any process of the
    /// group is excluded (Windows, the shell, Clearloft, another session, no readable path).
    /// </summary>
    public bool Restart(AppGroup app)
    {
        if (IsBusy || app.Processes.Count == 0 || app.Processes.Any(p => FocusExclusions.IsExcluded(p, context)))
        {
            return false;
        }

        string? path = app.ExecutablePath ?? app.Processes[0].ExecutablePath;
        string? packaged = null;
        foreach (ProcessMemory p in app.Processes)
        {
            if (control.PackagedAppId(p.Key) is { Length: > 0 } id)
            {
                packaged = id;
                break;
            }
        }

        if (packaged is null && string.IsNullOrEmpty(path))
        {
            return false;
        }

        _keys = [.. app.Processes.Select(p => p.Key)];
        _packagedAppId = packaged;
        _path = path;
        _since = time.GetUtcNow();

        int windows = 0;
        foreach (ProcessKey key in _keys)
        {
            windows += control.CloseWindows(key);
        }

        // Without a window to close, the app cannot be asked to exit: the user decides whether to end it. When no
        // process runs any more, there is nothing to end: the next Tick starts the app.
        bool exited = !_keys.Any(control.IsRunning);
        Status = new AppActionStatus(app.Id, app.DisplayName, windows > 0 || exited ? AppActionPhase.Closing : AppActionPhase.NotClosed, null);
        return true;
    }

    /// <summary>While busy: starts the app once no captured process runs, or gives up after <see cref="CloseWait"/>.</summary>
    public void Tick()
    {
        if (!IsBusy || _starting || Status is not { } status)
        {
            return;
        }

        if (!_keys.Any(control.IsRunning))
        {
            Start(status);
        }
        else if (time.GetUtcNow() - _since >= CloseWait)
        {
            Status = status with { Phase = status.Phase == AppActionPhase.Closing ? AppActionPhase.NotClosed : AppActionPhase.Failed };
        }
    }

    /// <summary>
    /// After a polite close that did not work (<see cref="AppActionPhase.NotClosed"/> for <paramref name="appId"/>):
    /// ends the captured processes that still run, then <see cref="Tick"/> starts the app again.
    /// </summary>
    /// <returns>False when the status is not NotClosed for that app; nothing is ended then.</returns>
    public bool EndAndRestart(string appId)
    {
        if (Status is not { Phase: AppActionPhase.NotClosed } status || !string.Equals(status.AppId, appId, StringComparison.Ordinal))
        {
            return false;
        }

        _since = time.GetUtcNow();
        foreach (ProcessKey key in _keys)
        {
            if (control.IsRunning(key) && !control.End(key))
            {
                Status = status with { Phase = AppActionPhase.Failed };
                return true;
            }
        }

        Status = status with { Phase = AppActionPhase.Ending };
        return true;
    }

    /// <summary>Reports a request that could not start (an unknown or refused app), unless a restart is busy.</summary>
    public void Fail(string appId, string appName)
    {
        if (!IsBusy)
        {
            Status = new AppActionStatus(appId, appName, AppActionPhase.Failed, null);
        }
    }

    private void Start(AppActionStatus status)
    {
        // Starting a packaged app can pump messages, so a timer tick can re-enter Tick. The flag stops a second start.
        if (_starting)
        {
            return;
        }

        _starting = true;
        _keys = [];
        int? started;
        try
        {
            started = _packagedAppId is { } id ? control.StartPackaged(id) : control.StartDesktop(_path!);
        }
        finally
        {
            _starting = false;
        }

        if (started is { } pid)
        {
            Status = status with { Phase = AppActionPhase.Restarted, StartedProcessId = pid };
        }
        else
        {
            Status = status with { Phase = AppActionPhase.StartFailed };
            StartError = control.LastStartError;
        }
    }
}
