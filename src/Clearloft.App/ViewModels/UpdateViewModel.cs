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
        try
        {
            await _updates.DownloadAndRestartAsync(percent => Message = Loc.Format("Update_Downloading", percent));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
        {
            Message = Loc.Format("Update_Failed", ex.Message);
        }
        finally
        {
            IsInstalling = false;
        }
    }

    private bool CanInstall() => !IsInstalling;
}
