using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Clearloft.App.Services;

/// <summary>Holds the main window handle and XAML root for APIs that need an owner window.</summary>
public sealed class WindowContext
{
    public nint Handle { get; set; }

    public XamlRoot? XamlRoot { get; set; }
}

public interface IFolderPicker
{
    /// <returns>The chosen folder path, or null if the user cancelled.</returns>
    Task<string?> PickFolderAsync();
}

public sealed class FolderPickerService(WindowContext window) : IFolderPicker
{
    public async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window.Handle);

        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }
}

public interface IDialogService
{
    Task<bool> ConfirmAsync(string title, string message, string confirmText);
}

public sealed class ContentDialogService(WindowContext window) : IDialogService
{
    public async Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = confirmText,
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = window.XamlRoot,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        };

        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}

public interface IShellService
{
    void OpenFolder(string path);
}

public sealed class ShellService : IShellService
{
    public void OpenFolder(string path)
    {
        if (Directory.Exists(path))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
    }
}
