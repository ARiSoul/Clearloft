using Clearloft.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Velopack;

namespace Clearloft.App;

/// <summary>
/// The entry point. It replaces the one WinUI generates (DISABLE_XAML_GENERATED_MAIN), because
/// Velopack must run before anything else: on install, update and uninstall it handles its hooks
/// and exits; on a normal start it returns at once.
/// </summary>
public static class Program
{
    [STAThread]
    private static void Main()
    {
        VelopackApp.Build()
            .OnBeforeUninstallFastCallback(static _ => AgentUninstall.Run())
            .Run();

        WinRT.ComWrappersSupport.InitializeComWrappers();

        // One window: a second start brings the running one to the front instead.
        if (!SingleInstance.TryBecomeMain())
        {
            return;
        }

        Application.Start(static parameters =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
    }
}
