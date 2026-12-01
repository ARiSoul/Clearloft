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

        // The agent never runs with administrator rights. An elevated start (for example from an elevated
        // command prompt) ends at once; the next normal start of Clearloft starts it again.
        if (Environment.IsPrivilegedProcess)
        {
            return 0;
        }

        try
        {
            Mutex mutex;
            bool createdNew;
            try
            {
                mutex = new Mutex(initiallyOwned: true, AgentInstance.MutexName, out createdNew);
            }
            catch (UnauthorizedAccessException)
            {
                // The mutex exists but its access list denies us: another agent runs.
                return 0;
            }

            using (mutex)
            {
                if (!createdNew)
                {
                    return 0;
                }

                // Velopack needs its locator before the update checker is made. The agent never applies an update.
                VelopackApp.Build().SetAutoApplyOnStartup(false).Run();

                AgentSettingsStore store = AgentSettingsStore.Default;
                AppLanguages.Apply(store.ReadUiLanguage());
                AgentDiagnostics.WriteIfEnabled();
                return AgentHost.Run(mutex, store);
            }
        }
        catch (Exception e)
        {
            AgentCrashLog.Write(e);
            return 1;
        }
    }
}
