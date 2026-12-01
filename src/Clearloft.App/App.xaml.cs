using Clearloft.App.Services;
using Clearloft.App.ViewModels;
using Clearloft.Cleanup;
using Clearloft.Core;
using Clearloft.Localization;
using Clearloft.Scanning;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;

namespace Clearloft.App;

public partial class App : Application
{
    /// <summary>Command-line option: scan this folder at startup. Used when the app restarts itself.</summary>
    public const string ScanArgument = "--scan";

    private readonly ServiceProvider _services;
    private Window? _window;

    public App()
    {
        // The UI language must be set before any window or resource is created.
        var settings = new JsonSettingsStore();
        AppLanguages.Apply(settings.Load().Language);

        InitializeComponent();
        UnhandledException += (_, e) => CrashLog.Write(e.Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => CrashLog.Write(e.Exception);
        _services = ConfigureServices(settings);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = _services.GetRequiredService<MainWindow>();
        _window.Activate();

        string? path = StartupScanPath(Environment.GetCommandLineArgs());
        MainViewModel main = _services.GetRequiredService<MainViewModel>();
        if (path is not null && main.ScanCommand.CanExecute(path))
        {
            main.ScanCommand.Execute(path);
        }

        // Installed copies look for a newer release on GitHub, once, in the background.
        _ = main.Updates.CheckAsync();
    }

    private static string? StartupScanPath(string[] arguments)
    {
        int index = Array.FindIndex(arguments, a => string.Equals(a, ScanArgument, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < arguments.Length && Directory.Exists(arguments[index + 1])
            ? arguments[index + 1]
            : null;
    }

    /// <summary>Composition root: the only place that knows the concrete classes.</summary>
    private static ServiceProvider ConfigureServices(ISettingsStore settings)
    {
        var services = new ServiceCollection();

        services.AddSingleton(settings);

        services.AddSingleton<Win32DiskScanner>();
        services.AddSingleton<MftDiskScanner>();
        services.AddSingleton<IDiskScanner, AutoDiskScanner>();
        services.AddSingleton<IDriveService, DriveService>();

        services.AddSingleton<IRuleCatalogSource, DefaultRuleCatalogSource>();
        services.AddSingleton<ICleanupEnvironment, SystemCleanupEnvironment>();
        services.AddSingleton<CleanupPlanner>();
        services.AddSingleton<ICleanupExecutor, CleanupExecutor>();
        services.AddSingleton<IRecycleBin, ShellRecycleBin>();

        services.AddSingleton<WindowContext>();
        services.AddSingleton<IFolderPicker, FolderPickerService>();
        services.AddSingleton<IDialogService, ContentDialogService>();
        services.AddSingleton<IShellService, ShellService>();

        services.AddSingleton<OperationViewModel>();
        services.AddSingleton<ItemActionsViewModel>();
        services.AddSingleton<TreemapViewModel>();
        services.AddSingleton<IUpdateService, VelopackUpdateService>();
        services.AddSingleton<UpdateViewModel>();
        services.AddSingleton<CleanupViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
    }
}
