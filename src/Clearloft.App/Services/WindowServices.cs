using System.ComponentModel;
using System.Diagnostics;
using Clearloft.Core;
using Clearloft.Localization;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Clearloft.App.Services;

/// <summary>Holds the main window's handle, id and XAML root for APIs that need an owner window.</summary>
public sealed class WindowContext
{
    public nint Handle { get; set; }

    public WindowId WindowId { get; set; }

    public XamlRoot? XamlRoot { get; set; }
}

public interface IFolderPicker
{
    /// <returns>The chosen folder path, or null if the user cancelled.</returns>
    Task<string?> PickFolderAsync();
}

/// <summary>Uses the Windows App SDK picker, which also works when the app runs as administrator.</summary>
public sealed class FolderPickerService(WindowContext window) : IFolderPicker
{
    public async Task<string?> PickFolderAsync()
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(window.WindowId)
        {
            SuggestedStartLocation = Microsoft.Windows.Storage.Pickers.PickerLocationId.ComputerFolder,
        };

        var result = await picker.PickSingleFolderAsync();
        return result?.Path;
    }
}

public interface IDialogService
{
    /// <param name="acknowledgement">
    /// When set, a check box with this text must be ticked before the confirm button turns on.
    /// Use it for actions that cannot be undone.
    /// </param>
    Task<bool> ConfirmAsync(string title, string message, string confirmText, string? acknowledgement = null);
}

public sealed class ContentDialogService(WindowContext window) : IDialogService
{
    /// <summary>
    /// The theme of the window's content. A dialog opens in a popup layer that does not inherit the theme chosen in
    /// Clearloft, so it is given that theme.
    /// </summary>
    public static ElementTheme ThemeOf(XamlRoot? root) =>
        root?.Content is FrameworkElement content ? content.ActualTheme : ElementTheme.Default;

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText, string? acknowledgement = null)
    {
        var content = new StackPanel { Spacing = 16 };
        content.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });

        var dialog = new ContentDialog
        {
            Title = title,
            Content = content,
            PrimaryButtonText = confirmText,
            CloseButtonText = Loc.Get("App_Cancel"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = window.XamlRoot,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            RequestedTheme = ThemeOf(window.XamlRoot),
        };

        if (acknowledgement is not null)
        {
            var check = new CheckBox { Content = acknowledgement };
            check.Checked += (_, _) => dialog.IsPrimaryButtonEnabled = true;
            check.Unchecked += (_, _) => dialog.IsPrimaryButtonEnabled = false;
            content.Children.Add(check);
            dialog.IsPrimaryButtonEnabled = false;
        }

        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}

public interface IShellService
{
    /// <summary>True when Clearloft runs as administrator.</summary>
    bool IsElevated { get; }

    void OpenFolder(string path);

    /// <summary>Opens File Explorer with the file or folder selected.</summary>
    void ShowInExplorer(string path);

    void CopyToClipboard(string text);

    /// <summary>Opens a web page in the default browser.</summary>
    void OpenUrl(string url);

    /// <summary>
    /// Starts a new instance of Clearloft with the arguments, and closes this one. Returns false, and keeps this
    /// instance, if the new one cannot start.
    /// </summary>
    bool RestartApp(params string[] arguments);

    /// <summary>
    /// Starts Clearloft as administrator with the arguments, and closes this one.
    /// Returns false, and keeps this instance, if the user declines the Windows prompt.
    /// </summary>
    bool RestartAsAdministrator(params string[] arguments);
}

public sealed class ShellService : IShellService
{
    private const int ErrorCancelled = 1223;

    public bool IsElevated => Environment.IsPrivilegedProcess;

    public void OpenFolder(string path)
    {
        // Explorer drops a dot or a space at the end of a name, so it gets the nearest folder without one.
        (string target, _) = ExactPath.ForExplorer(path);
        if (Directory.Exists(ExactPath.ToExtended(path)) && Directory.Exists(target))
        {
            StartExplorer($"\"{target}\"");
        }
    }

    public void ShowInExplorer(string path)
    {
        string exact = ExactPath.ToExtended(path);
        if (!File.Exists(exact) && !Directory.Exists(exact))
        {
            return;
        }

        // For "twin." Explorer would select "twin": open the nearest folder without such a name, and select nothing.
        (string target, bool select) = ExactPath.ForExplorer(path);
        StartExplorer(select ? $"/select,\"{target}\"" : $"\"{target}\"");
    }

    public void CopyToClipboard(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    public void OpenUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
    }

    public bool RestartApp(params string[] arguments)
    {
        if (!Start(arguments, elevated: false))
        {
            return false;
        }

        Application.Current.Exit();
        return true;
    }

    public bool RestartAsAdministrator(params string[] arguments)
    {
        if (!Start(arguments, elevated: true))
        {
            return false;
        }

        Application.Current.Exit();
        return true;
    }

    private static bool Start(string[] arguments, bool elevated)
    {
        string? executable = Environment.ProcessPath;
        if (executable is null)
        {
            return false;
        }

        var start = new ProcessStartInfo(executable) { UseShellExecute = true };
        if (elevated)
        {
            start.Verb = "runas";
        }

        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        // The new process must become the one Clearloft window, not hand itself back to this one.
        SingleInstance.Release();
        try
        {
            Process.Start(start);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            SingleInstance.Reclaim();
            return false; // The user said no to the administrator prompt.
        }
        catch
        {
            SingleInstance.Reclaim();
            throw;
        }
    }

    private static void StartExplorer(string arguments) =>
        Process.Start(new ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = true });
}
