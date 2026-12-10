using Clearloft.Agent.Contracts;
using Clearloft.App.Services;
using Clearloft.App.ViewModels;
using Clearloft.Cleanup;
using Clearloft.Core;
using Clearloft.Localization;
using Clearloft.Memory.Startup;
using Clearloft.Memory.Windows;
using Clearloft.Scanning;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;

namespace Clearloft.App;

public partial class App : Application
{
    /// <summary>Command-line option: scan this folder at startup. Used when the app restarts itself.</summary>
    public const string ScanArgument = "--scan";

    /// <summary>Command-line option: use this UI language for this run, without saving it.</summary>
    public const string LanguageArgument = "--language";

    /// <summary>Command-line option: use this number and date format for this run.</summary>
    public const string CultureArgument = "--culture";

    private readonly ServiceProvider _services;
    private Window? _window;

    public App()
    {
        // The UI language must be set before any window or resource is created.
        // --language en|es|pt overrides the saved choice for this run only (used for screenshots).
        var settings = new JsonSettingsStore();
        string[] arguments = Environment.GetCommandLineArgs();
        AppLanguages.Apply(ArgumentValue(arguments, LanguageArgument) ?? settings.Load().Language);

        // --culture en-US sets the number and date format for this run only (used for screenshots).
        if (ArgumentValue(arguments, CultureArgument) is { } culture)
        {
            try
            {
                System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(culture);
                System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.DefaultThreadCurrentCulture;
            }
            catch (System.Globalization.CultureNotFoundException)
            {
                // Unknown culture: keep the Windows regional format.
            }
        }

        InitializeComponent();
        UnhandledException += (_, e) => CrashLog.Write(e.Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => CrashLog.Write(e.Exception);
        _services = ConfigureServices(settings);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = _services.GetRequiredService<MainWindow>();
        _window.Activate();
        MainViewModel main = _services.GetRequiredService<MainViewModel>();
        SingleInstance.BringToFrontOnActivation(_window, arguments => HandleArguments(main, arguments));

        string[] commandLine = Environment.GetCommandLineArgs();
        string? path = StartupScanPath(commandLine);
        if (path is not null)
        {
            main.ScanCommand.Execute(new ScanRequest(path));
        }

        // The first launch can carry the same arguments as a redirected one. Skip the program path.
        HandleArguments(main, commandLine.Skip(1).ToList());

        // Installed copies start the tray agent, then look for a newer release, in the background.
        // The agent may still be starting: the check then falls back to its own.
        try
        {
            _ = _services.GetRequiredService<IAgentLauncher>().EnsureRunningAsync();
        }
        catch (Exception e)
        {
            CrashLog.Write(e);
        }

        _ = main.Updates.CheckAsync();
    }

    /// <summary>Acts on the arguments of a start: --memory opens the Memory view on that app.</summary>
    private static void HandleArguments(MainViewModel main, IReadOnlyList<string> arguments)
    {
        if (LaunchArguments.MemoryAppId(arguments) is { } appId)
        {
            main.RequestMemory(appId);
        }
    }

    private static string? StartupScanPath(string[] arguments) =>
        ArgumentValue(arguments, ScanArgument) is { } path && Directory.Exists(path) ? path : null;

    /// <summary>The value after an option, such as "C:\" in "--scan C:\", or null.</summary>
    private static string? ArgumentValue(string[] arguments, string option)
    {
        int index = Array.FindIndex(arguments, a => string.Equals(a, option, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < arguments.Length ? arguments[index + 1] : null;
    }

    /// <summary>Composition root: the only place that knows the concrete classes.</summary>
    private static ServiceProvider ConfigureServices(ISettingsStore settings)
    {
        var services = new ServiceCollection();

        services.AddSingleton(settings);

        services.AddSingleton<Win32DiskScanner>();
        services.AddSingleton<MftDiskScanner>();
        services.AddSingleton<IDiskScanner, AutoDiskScanner>();

        // One folder is always read with the folder scanner: the MFT scanner reads a whole drive.
        services.AddSingleton<Func<string, string, CancellationToken, Task<FolderRead>>>(provider =>
            (scannedRoot, path, ct) => FolderReader.ReadAsync(provider.GetRequiredService<Win32DiskScanner>(), scannedRoot, path, ct));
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
        services.AddSingleton<FollowViewModel>();
        services.AddSingleton<IAgentLauncher, AgentLauncher>();
        services.AddSingleton<IUpdateService, VelopackUpdateService>();
        services.AddSingleton<UpdateViewModel>();
        services.AddSingleton<IMemoryViewSource>(_ => new MemoryViewSource(
            new AgentClient(AgentProtocol.PipeName()), () => new WindowsMemoryReader(), TimeProvider.System));
        services.AddSingleton<IMemoryActions>(_ => new MemoryActions(new AgentClient(AgentProtocol.PipeName())));
        services.AddSingleton<Func<StartupCatalog>>(_ => () => new StartupCatalog(new WindowsStartupSources(), TimeProvider.System));
        services.AddSingleton<MemoryViewModel>();
        services.AddSingleton<CleanupViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
    }
}
