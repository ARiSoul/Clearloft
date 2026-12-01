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
internal sealed class AgentState(string agentVersion, Action requestExit) : IAgentRequestHandler
{
    public const int MenuOpen = 1;
    public const int MenuStartWithWindows = 2;
    public const int MenuCheckForUpdates = 3;
    public const int MenuUpdate = 4;
    public const int MenuExit = 5;

    private AgentStatus _status = new(null, null);

    /// <summary>The agent version that the responses carry.</summary>
    public string AgentVersion => agentVersion;

    /// <summary>The status last published.</summary>
    public AgentStatus Status => Volatile.Read(ref _status);

    /// <summary>Replaces the status. Call it from the window thread.</summary>
    public void Publish(AgentStatus status) => Volatile.Write(ref _status, status);

    /// <summary>Answers a request. Runs on a pipe thread: it only reads the published status and never blocks.</summary>
    public AgentResponse Handle(AgentRequest request)
    {
        switch (request.Command)
        {
            case AgentCommands.Hello:
            case AgentCommands.UpdateStatus:
                AgentStatus status = Status;
                return new AgentResponse(true, AgentProtocol.Version, agentVersion, status.AvailableVersion, status.LastUpdateCheckUtc);

            case AgentCommands.Exit:
                requestExit();
                return new AgentResponse(true, AgentProtocol.Version, agentVersion);

            default:
                return new AgentResponse(false, AgentProtocol.Version, agentVersion, Error: $"The command '{request.Command}' is not known.");
        }
    }

    /// <summary>The tray menu items, in display order, in the current UI language.</summary>
    public IReadOnlyList<TrayMenuItem> BuildMenu(bool startWithWindows, bool checkForUpdates)
    {
        var items = new List<TrayMenuItem>(7)
        {
            new(MenuOpen, Loc.Get("Tray_Open")),
            new(0, "", Separator: true),
            new(MenuStartWithWindows, Loc.Get("Tray_StartWithWindows"), startWithWindows),
            new(MenuCheckForUpdates, Loc.Get("Tray_CheckForUpdates"), checkForUpdates),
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
