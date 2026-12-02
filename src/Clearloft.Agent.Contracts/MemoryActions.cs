namespace Clearloft.Agent.Contracts;

/// <summary>Asks the agent to change focus mode or to restart an app. The agent does the work.</summary>
public interface IMemoryActions
{
    /// <summary>Turns focus mode on or off. Returns the agent's focus status, or null when the agent does not answer Ok.</summary>
    Task<FocusStatus?> SetFocusAsync(bool on, CancellationToken ct);

    /// <summary>Asks the agent to close the app politely and start it again. False when the agent does not answer Ok.</summary>
    Task<bool> RestartAsync(string appId, CancellationToken ct);

    /// <summary>Asks the agent to end the app and start it again. False when the agent does not answer Ok.</summary>
    Task<bool> EndAndRestartAsync(string appId, CancellationToken ct);
}

/// <summary>Sends the Memory view's actions to the agent over the pipe.</summary>
public sealed class MemoryActions(AgentClient client) : IMemoryActions
{
    /// <inheritdoc />
    public async Task<FocusStatus?> SetFocusAsync(bool on, CancellationToken ct)
    {
        var reply = await client.SendAsync(new AgentRequest(AgentCommands.SetFocus, Enable: on), ct).ConfigureAwait(false);
        return reply is { Ok: true } ? reply.Focus : null;
    }

    /// <inheritdoc />
    public Task<bool> RestartAsync(string appId, CancellationToken ct) => SendAppAsync(AgentCommands.RestartApp, appId, ct);

    /// <inheritdoc />
    public Task<bool> EndAndRestartAsync(string appId, CancellationToken ct) =>
        SendAppAsync(AgentCommands.EndAndRestartApp, appId, ct);

    private async Task<bool> SendAppAsync(string command, string appId, CancellationToken ct)
    {
        var reply = await client.SendAsync(new AgentRequest(command, AppId: appId), ct).ConfigureAwait(false);
        return reply is { Ok: true };
    }
}
