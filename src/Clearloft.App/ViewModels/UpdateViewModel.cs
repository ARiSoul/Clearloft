using Clearloft.App.Services;
using Clearloft.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Clearloft.App.ViewModels;

/// <summary>The app version, and a newer version on GitHub when there is one.</summary>
public sealed partial class UpdateViewModel : ObservableObject
{
    private readonly IUpdateService _updates;

    public UpdateViewModel(IUpdateService updates)
    {
        _updates = updates;
        VersionText = Loc.Format("App_Version", updates.CurrentVersion);
        Message = string.Empty;
    }

    public string VersionText { get; }

    [ObservableProperty]
    public partial bool IsUpdateAvailable { get; set; }

    [ObservableProperty]
    public partial string Message { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    public partial bool IsInstalling { get; set; }

    /// <summary>Checks GitHub once, quietly: no network, no message, unless there is an update.</summary>
    public async Task CheckAsync()
    {
        try
        {
            string? version = await _updates.CheckAsync();
            if (version is not null)
            {
                Message = Loc.Format("Update_Available", version);
                IsUpdateAvailable = true;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or InvalidOperationException)
        {
            // Offline, or GitHub did not answer: try again at the next start.
        }
    }

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAsync()
    {
        IsInstalling = true;

        // Velopack reports progress from a background thread. Progress<T>, made here on the UI
        // thread, posts each report back to it; changing a bound property from another thread
        // makes WinUI close the app at once (error 0xc000027b).
        var progress = new Progress<int>(percent => Message = Loc.Format("Update_Downloading", percent));
        try
        {
            await _updates.DownloadAndRestartAsync(progress);
        }
        catch (Exception ex)
        {
            // Any failure here must leave the app running, with the reason on screen.
            CrashLog.Write(ex);
            Message = Loc.Format("Update_Failed", ex.Message);
        }
        finally
        {
            IsInstalling = false;
        }
    }

    private bool CanInstall() => !IsInstalling;
}
