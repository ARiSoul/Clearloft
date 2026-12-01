using Clearloft.Agent.Contracts;

namespace Clearloft.App.Services;

/// <summary>
/// The clean-up that runs before Velopack removes the app: it stops the tray agent, removes its
/// "Start with Windows" entry and deletes its settings. An uninstall must never fail because of the
/// agent, so every step has its own try/catch.
/// </summary>
public static class AgentUninstall
{
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(5);

    public static void Run()
    {
        try
        {
            if (AgentInstance.IsRunning())
            {
                new AgentClient(AgentProtocol.PipeName()).SendAsync(AgentCommands.Exit).GetAwaiter().GetResult();
                AgentInstance.WaitForExitAsync(ExitTimeout).GetAwaiter().GetResult();
            }
        }
        catch
        {
            // The agent may be gone already or not answer. Go on.
        }

        try
        {
            string agentPath = Path.Combine(AppContext.BaseDirectory, "Clearloft.Agent.exe");
            new AgentStartup(new CurrentUserRunKey(), agentPath).Disable();
        }
        catch
        {
            // The entry stays at worst. Windows ignores a Run value whose file is missing.
        }

        try
        {
            string settingsPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Clearloft",
                "agent.json");
            File.Delete(settingsPath);
        }
        catch
        {
            // A leftover settings file does no harm.
        }
    }
}
