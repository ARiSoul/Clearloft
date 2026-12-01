using Clearloft.Agent.Contracts;
using Clearloft.Localization;
using Velopack;

namespace Clearloft.Agent;

internal static class Program
{
    /// <summary>Starts the tray agent, or exits at once when one is already running for this session.</summary>
    private static int Main()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AgentCrashLog.Write(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => AgentCrashLog.Write(e.Exception);

        try
        {
            using var mutex = new Mutex(initiallyOwned: true, AgentInstance.MutexName, out bool createdNew);
            if (!createdNew)
            {
                return 0;
            }

            // Velopack needs its locator before the update checker is made. The agent never applies an update.
            VelopackApp.Build().SetAutoApplyOnStartup(false).Run();

            AgentSettingsStore store = AgentSettingsStore.Default;
            AppLanguages.Apply(store.ReadUiLanguage());
            return AgentHost.Run(mutex, store);
        }
        catch (UnauthorizedAccessException)
        {
            // The mutex exists but its access list denies us: another agent runs.
            return 0;
        }
        catch (Exception e)
        {
            AgentCrashLog.Write(e);
            return 1;
        }
    }
}
