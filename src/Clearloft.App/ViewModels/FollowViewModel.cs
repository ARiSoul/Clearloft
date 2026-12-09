using System.Globalization;
using Clearloft.Core;
using Clearloft.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Clearloft.App.ViewModels;

/// <summary>
/// The bar above the folder tree while Clearloft follows a folder: how much space on disk it uses and how that changed
/// since the first read. This type has no UI dependency: the tests compile it directly.
/// </summary>
public sealed partial class FollowViewModel : ObservableObject
{
    private long? _baseline;
    private DateTimeOffset _baselineTime;

    /// <summary>True while the bar shows. It hides when the user presses the button.</summary>
    [ObservableProperty]
    public partial bool IsVisible { get; private set; }

    /// <summary>True while the follow reads. After the folder is removed it is false, and the button closes the bar.</summary>
    [ObservableProperty]
    public partial bool IsRunning { get; private set; }

    /// <summary>The followed folder, or null when the bar is not in use.</summary>
    [ObservableProperty]
    public partial string? Path { get; private set; }

    /// <summary>The title with the full path.</summary>
    [ObservableProperty]
    public partial string Title { get; private set; } = string.Empty;

    /// <summary>The title without <see cref="TitleName"/>. The bar shows the two side by side and trims this one first.</summary>
    [ObservableProperty]
    public partial string TitleStart { get; private set; } = string.Empty;

    /// <summary>The name of the folder, with the separator before it. Empty for a path that is only a root.</summary>
    [ObservableProperty]
    public partial string TitleName { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Text { get; private set; } = string.Empty;

    /// <summary>Stop while the follow runs, Close after the folder is removed.</summary>
    [ObservableProperty]
    public partial string ButtonText { get; private set; } = string.Empty;

    /// <summary>Raised when the user presses the button, for Stop and for Close.</summary>
    public event Action? Stopped;

    /// <summary>Shows the bar for a folder and forgets the numbers of an earlier follow.</summary>
    public void Start(string path)
    {
        _baseline = null;
        Path = path;
        Title = Loc.Format("Follow_Title", path);
        int name = NameStart(path);
        TitleStart = Loc.Format("Follow_Title", path[..name]);
        TitleName = path[name..];
        Text = Loc.Get("Follow_Reading");
        ButtonText = Loc.Get("Follow_Stop");
        IsRunning = true;
        IsVisible = true;
    }

    /// <summary>Shows the space on disk after a read. The first report sets the baseline.</summary>
    public void Report(long allocatedBytes, DateTimeOffset now)
    {
        if (_baseline is not long baseline)
        {
            _baseline = allocatedBytes;
            _baselineTime = now;
            Text = Loc.Format("Follow_Same", ByteSize.Format(allocatedBytes), Short(now));
            return;
        }

        string onDisk = ByteSize.Format(allocatedBytes);
        string since = Short(_baselineTime);
        long change = allocatedBytes - baseline;
        Text = change switch
        {
            < 0 => Loc.Format("Follow_Less", onDisk, ByteSize.Format(-change), since),
            > 0 => Loc.Format("Follow_More", onDisk, ByteSize.Format(change), since),
            _ => Loc.Format("Follow_Same", onDisk, since),
        };
    }

    /// <summary>Shows that the last read failed. The baseline stays, and the follow goes on.</summary>
    public void ReportUnreadable(DateTimeOffset now) => Text = Loc.Format("Follow_Unreadable", Short(now));

    /// <summary>Shows that the folder is gone. The bar stays, with Close, until the user closes it.</summary>
    public void ReportRemoved()
    {
        Text = Loc.Get("Follow_Removed");
        ButtonText = Loc.Get("Follow_Close");
        IsRunning = false;
    }

    [RelayCommand]
    private void Stop()
    {
        IsRunning = false;
        IsVisible = false;
        Path = null;
        Stopped?.Invoke();
    }

    /// <summary>The index of the separator before the last name of the path, or the length of a path without one.</summary>
    private static int NameStart(string path)
    {
        string trimmed = System.IO.Path.TrimEndingDirectorySeparator(path);
        return System.IO.Path.GetDirectoryName(trimmed) is null
            ? path.Length
            : trimmed.LastIndexOf(System.IO.Path.DirectorySeparatorChar);
    }

    private static string Short(DateTimeOffset time) => time.ToString("t", CultureInfo.CurrentCulture);
}
