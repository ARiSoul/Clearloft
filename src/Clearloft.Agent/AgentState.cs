using System.Collections.Concurrent;
using Clearloft.Agent.Contracts;
using Clearloft.Localization;
using Clearloft.Updates;

namespace Clearloft.Agent;

/// <summary>What the agent tells the window about updates. Immutable; the window thread publishes a new one.</summary>
/// <param name="AvailableVersion">The last newer version found, or null.</param>
/// <param name="LastUpdateCheckUtc">When the last update check succeeded, or null.</param>
internal sealed record AgentStatus(string? AvailableVersion, DateTime? LastUpdateCheckUtc);

/// <summary>The update notice that waits to be shown. Not thread-safe: use it from the window thread.</summary>
internal sealed class PendingNotice
{
    /// <summary>The version to announce, or null when nothing waits.</summary>
    public string? Version { get; private set; }

    /// <summary>Takes a check result: its version waits when it is newer and not the one already notified.</summary>
    public void Offer(string? availableVersion, string? lastNotifiedVersion) =>
        Version = UpdateNotices.ShouldNotify(availableVersion, lastNotifiedVersion) ? availableVersion : null;

    /// <summary>Shows the waiting notice with <paramref name="show"/>, which returns true when Windows took it.</summary>
    /// <returns>The version shown, to remember; null when nothing waited or the notice could not be shown.</returns>
    public string? TryShow(Func<string, bool> show)
    {
        if (Version is not { } version || !show(version))
        {
            return null;
        }

        Version = null;
        return version;
    }
}

/// <summary>
/// The part of the agent that does not touch Win32: the pipe request handling and the tray menu model.
/// </summary>
/// <param name="agentVersion">The agent version that the responses carry.</param>
/// <param name="requestExit">Asks the window thread to exit; must not block.</param>
/// <param name="lease">The view lease that a snapshot request renews; a new one on the system clock when null.</param>
/// <param name="viewRequested">Tells the window thread that the Memory view asks for snapshots; must not block.</param>
/// <param name="workQueued">Tells the window thread that <see cref="Work"/> holds a request; must not block.</param>
internal sealed class AgentState(
    string agentVersion,
    Action requestExit,
    ViewLease? lease = null,
    Action? viewRequested = null,
    Action? workQueued = null)
    : IAgentRequestHandler
{
    public const int MenuOpen = 1;
    public const int MenuStartWithWindows = 2;
    public const int MenuCheckForUpdates = 3;
    public const int MenuUpdate = 4;
    public const int MenuExit = 5;
    public const int MenuNotifications = 6;
    public const int MenuFocus = 7;

    private AgentStatus _status = new(null, null);
    private MemoryView? _memory;
    private FocusStatus _focus = new(FocusPhase.Off, 0, 0, [], null);

    /// <summary>The agent version that the responses carry.</summary>
    public string AgentVersion => agentVersion;

    /// <summary>The status last published.</summary>
    public AgentStatus Status => Volatile.Read(ref _status);

    /// <summary>Replaces the status. Call it from the window thread.</summary>
    public void Publish(AgentStatus status) => Volatile.Write(ref _status, status);

    /// <summary>The lease that snapshot requests renew.</summary>
    public ViewLease Lease { get; } = lease ?? new ViewLease(TimeProvider.System);

    /// <summary>The memory view last published, or null before the first one.</summary>
    public MemoryView? Memory => Volatile.Read(ref _memory);

    /// <summary>Replaces the memory view. Call it from the window thread.</summary>
    public void PublishMemory(MemoryView view) => Volatile.Write(ref _memory, view);

    /// <summary>The focus mode status last published. Every response carries it.</summary>
    public FocusStatus Focus => Volatile.Read(ref _focus);

    /// <summary>Replaces the focus mode status. Call it from the window thread.</summary>
    public void PublishFocus(FocusStatus status) => Volatile.Write(ref _focus, status);

    /// <summary>The requests that only the window thread can carry out, in the order they came.</summary>
    public ConcurrentQueue<AgentRequest> Work { get; } = new();

    /// <summary>Answers a request. Runs on a pipe thread: it only reads the published state and never blocks.</summary>
    public AgentResponse Handle(AgentRequest request)
    {
        switch (request.Command)
        {
            case AgentCommands.Hello:
            case AgentCommands.UpdateStatus:
                return Answer(true);

            case AgentCommands.MemorySnapshot:
                Lease.Renew();
                viewRequested?.Invoke();
                return Answer(true, memory: Memory);

            case AgentCommands.SetFocus:
                if (request.Enable is null)
                {
                    return Answer(false, error: "The setFocus command needs a value: enable true or false.");
                }

                // The window thread makes the change; the answer carries the status as it is now.
                Work.Enqueue(request);
                workQueued?.Invoke();
                return Answer(true);

            case AgentCommands.RestartApp:
            case AgentCommands.EndAndRestartApp:
                if (string.IsNullOrWhiteSpace(request.AppId))
                {
                    return Answer(false, error: $"The {request.Command} command needs the id of an app group from the last snapshot.");
                }

                // The window thread looks the id up in its own snapshot; the view carries the outcome.
                Work.Enqueue(request);
                workQueued?.Invoke();
                return Answer(true);

            case AgentCommands.SetStartupApp:
                if (string.IsNullOrWhiteSpace(request.AppId) || request.Enable is null)
                {
                    return Answer(false, error: "The setStartupApp command needs the id of a startup entry and a value: enable true or false.");
                }

                // The window thread writes the change; the next view carries the outcome.
                Work.Enqueue(request);
                workQueued?.Invoke();
                return Answer(true);

            case AgentCommands.RefreshStartup:
                Work.Enqueue(request);
                workQueued?.Invoke();
                return Answer(true);

            case AgentCommands.Exit:
                requestExit();
                return Answer(true);

            default:
                return Answer(false, error: $"The command '{request.Command}' is not known.");
        }
    }

    /// <summary>A response with the published update and focus status.</summary>
    private AgentResponse Answer(bool ok, MemoryView? memory = null, string? error = null)
    {
        AgentStatus status = Status;
        return new AgentResponse(
            ok, AgentProtocol.Version, agentVersion, status.AvailableVersion, status.LastUpdateCheckUtc, error, memory, Focus);
    }

    /// <summary>The tray menu items, in display order, in the current UI language.</summary>
    public IReadOnlyList<TrayMenuItem> BuildMenu(bool startWithWindows, bool checkForUpdates, bool notifications = true, bool focus = false)
    {
        var items = new List<TrayMenuItem>(9)
        {
            new(MenuOpen, Loc.Get("Tray_Open")),
            new(0, "", Separator: true),
            new(MenuStartWithWindows, Loc.Get("Tray_StartWithWindows"), startWithWindows),
            new(MenuCheckForUpdates, Loc.Get("Tray_CheckForUpdates"), checkForUpdates),
            new(MenuNotifications, Loc.Get("Tray_Notifications"), notifications),
            new(MenuFocus, Loc.Get("Tray_FocusMode"), focus),
        };

        if (Status.AvailableVersion is { } version)
        {
            items.Add(new(MenuUpdate, Loc.Format("Tray_UpdateTo", version)));
        }

        items.Add(new(0, "", Separator: true));
        items.Add(new(MenuExit, Loc.Get("Tray_Exit")));
        return items;
    }
}
