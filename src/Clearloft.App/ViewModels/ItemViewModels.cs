using System.Globalization;
using Clearloft.Core;
using Clearloft.Localization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Clearloft.App.ViewModels;

public sealed class DriveItemViewModel(DriveSummary drive)
{
    public string RootPath => drive.RootPath;

    public string Title { get; } =
        $"{(string.IsNullOrWhiteSpace(drive.Label) ? Loc.Get("Drive_LocalDisk") : drive.Label)} ({drive.RootPath.TrimEnd('\\')})";

    public string Subtitle { get; } =
        Loc.Format("Drive_Subtitle", ByteSize.Format(drive.FreeBytes), ByteSize.Format(drive.TotalBytes), drive.Format);

    public double UsedPercent { get; } = drive.UsedFraction * 100;
}

public sealed partial class LargestFileViewModel(LargestFile file, ItemActionsViewModel actions) : ObservableObject
{
    public ItemActionsViewModel Actions => actions;

    /// <summary>The query of the Largest files search, for the highlight. Empty when there is none.</summary>
    [ObservableProperty]
    public partial string MatchQuery { get; set; } = string.Empty;

    public long Bytes => file.Bytes;

    public long AllocatedBytes => file.AllocatedBytes;

    public DateTime LastWriteTimeUtc => file.LastWriteTimeUtc;

    public ItemReference Item { get; } = new(file.FullPath, file.AllocatedBytes);

    public bool CanRemove { get; } = actions.CanRemove(file.FullPath);

    public string Name => file.Name;

    public string Folder { get; } = file.Directory.GetFullPath();

    public string AllocatedText { get; } = ByteSize.Format(file.AllocatedBytes);

    public string SizeText { get; } = ByteSize.Format(file.Bytes);

    public string LastWriteText { get; } =
        file.LastWriteTimeUtc.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);
}
