using System.Diagnostics;
using Clearloft.Agent.Contracts;
using Clearloft.Updates;
using Velopack;

namespace Clearloft.App.Services;

/// <summary>Starts and stops the tray agent that runs next to the window.</summary>
public interface IAgentLauncher
{
    /// <summary>
    /// Starts the agent when it is not running, or replaces it when it speaks an older protocol.
    /// Does nothing for a copy that is not installed or from an elevated window. Never throws.
    /// </summary>
    Task EnsureRunningAsync();

    /// <summary>Asks the agent to exit and waits for it. Returns true when no agent remains.</summary>
    Task<bool> StopAsync();
}

public sealed class AgentLauncher : IAgentLauncher
{
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(5);

    private readonly string _agentPath = Path.Combine(AppContext.BaseDirectory, "Clearloft.Agent.exe");
    private readonly AgentClient _client = new(AgentProtocol.PipeName());

    public async Task EnsureRunningAsync()
    {
        try
        {
            // An elevated window never starts the agent (it would run elevated too); the window checks updates itself.
            if (Environment.IsPrivilegedProcess)
            {
                return;
            }

            await Task.Yield();

            bool installed = new UpdateManager(UpdateSources.Create()).IsInstalled;
            if (!AgentInstance.ShouldStart(installed, File.Exists(_agentPath), Environment.IsPrivilegedProcess))
            {
                return;
            }

            if (AgentInstance.IsRunning())
            {
                AgentResponse? hello = await _client.SendAsync(AgentCommands.Hello).ConfigureAwait(false);
                if (hello is null || hello.ProtocolVersion >= AgentProtocol.Version)
                {
                    return;
                }

                // An older agent runs (left over from before an update): replace it.
                if (!await StopAsync().ConfigureAwait(false))
                {
                    return;
                }
            }

            Start();
        }
        catch (Exception e)
        {
            CrashLog.Write(e);
        }
    }

    public async Task<bool> StopAsync()
    {
        try
        {
            if (!AgentInstance.IsRunning())
            {
                return true;
            }

            await _client.SendAsync(AgentCommands.Exit).ConfigureAwait(false);
            return await AgentInstance.WaitForExitAsync(ExitTimeout).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            CrashLog.Write(e);
            return false;
        }
    }

    private void Start()
    {
        using Process? _ = Process.Start(new ProcessStartInfo(_agentPath)
        {
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory,
            CreateNoWindow = true,
        });
    }
}
