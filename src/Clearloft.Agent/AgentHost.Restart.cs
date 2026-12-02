using Clearloft.Agent.Contracts;
using Clearloft.Memory;
using Clearloft.Memory.Focus;
using static Clearloft.Agent.NativeMethods;

namespace Clearloft.Agent;

/// <summary>
/// The restart wiring of the host: the restartApp and endAndRestartApp requests, the 500 ms timer while a restart
/// waits, and the status in the view. The logic lives in <see cref="AppRestarter"/>.
/// </summary>
internal sealed partial class AgentHost
{
    private const nuint ActionTimerId = 5;

    private bool _actionTimerOn;
    private bool _actionFailureLogged;
    private AppActionStatus? _startFailureLogged;

    /// <summary>
    /// Restarts an app group of the last snapshot. The id must name a group the agent found itself: the restarter
    /// only closes its processes and only starts its own path or app id. An unknown or refused id gives Failed.
    /// </summary>
    private void RestartApp(string appId)
    {
        RunAction(() =>
        {
            AppGroup? app = null;
            foreach (AppGroup group in _lastApps)
            {
                if (string.Equals(group.Id, appId, StringComparison.Ordinal))
                {
                    app = group;
                    break;
                }
            }

            if (app is null)
            {
                // An empty name: the window shows the name of the selected app, never the raw id.
                _restarter.Fail(appId, string.Empty);
            }
            else if (!_restarter.Restart(app))
            {
                _restarter.Fail(app.Id, app.DisplayName);
            }
        });
    }

    /// <summary>Ends the app that did not close, then starts it again. Only after a NotClosed status for that id.</summary>
    private void EndAndRestartApp(string appId) => RunAction(() => _restarter.EndAndRestart(appId));

    /// <summary>
    /// Runs one restart step, then publishes the status in the view (without a new sample) and starts or stops the
    /// 500 ms timer. A failed step is logged once; the agent keeps running.
    /// </summary>
    private void RunAction(Action step)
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
            if (!_actionFailureLogged)
            {
                _actionFailureLogged = true;
                AgentCrashLog.Write(e, "An app restart step failed. The agent keeps running.");
            }
        }

        // The last status stays in the view until the next restart request.
        AppActionStatus? status = _restarter.Status;
        if (status is { Phase: AppActionPhase.StartFailed } && !ReferenceEquals(status, _startFailureLogged))
        {
            _startFailureLogged = status;
            AgentCrashLog.WriteNote($"An app did not start again: {_restarter.StartError ?? "no error code"}");
        }

        if (_viewMode && status is not null && _state.Memory is { } view && !ReferenceEquals(view.Action, status))
        {
            _state.PublishMemory(view with { Action = status });
        }

        bool busy = _restarter.IsBusy;
        if (busy != _actionTimerOn)
        {
            _actionTimerOn = busy;
            if (busy)
            {
                SetTimer(_hwnd, ActionTimerId, ToTimerMs(AppRestarter.PollInterval), 0);
            }
            else
            {
                KillTimer(_hwnd, ActionTimerId);
            }
        }
    }

    /// <summary>What a restart skips: the same as focus mode, but without the diagnostic scope (it limits focus mode only).</summary>
    private static FocusExclusionContext RestartContext(AgentSettings settings) =>
        FocusContext(settings) with { OnlyImageName = null };
}
