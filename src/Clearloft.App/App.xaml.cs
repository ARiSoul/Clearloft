using Clearloft.App.Services;
using Clearloft.App.ViewModels;
using Clearloft.Cleanup;
using Clearloft.Core;
using Clearloft.Scanning;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;

namespace Clearloft.App;

public partial class App : Application
{
    private readonly ServiceProvider _services;
    private Window? _window;

    public App()
    {
        InitializeComponent();
        _services = ConfigureServices();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = _services.GetRequiredService<MainWindow>();
        _window.Activate();
    }

    /// <summary>Composition root: the only place that knows the concrete classes.</summary>
    private static ServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        services.AddSingleton<IDiskScanner, Win32DiskScanner>();
        services.AddSingleton<IDriveService, DriveService>();

        services.AddSingleton<IRuleCatalogSource, DefaultRuleCatalogSource>();
        services.AddSingleton<ICleanupEnvironment, SystemCleanupEnvironment>();
        services.AddSingleton<IRecycleBin, ShellRecycleBin>();

        services.AddSingleton<WindowContext>();
        services.AddSingleton<IFolderPicker, FolderPickerService>();
        services.AddSingleton<IDialogService, ContentDialogService>();
        services.AddSingleton<IShellService, ShellService>();

        services.AddSingleton<CleanupViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
    }
}
