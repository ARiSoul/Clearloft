using System.Globalization;
using Clearloft.Core;
using Clearloft.Localization;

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

public sealed class LargestFileViewModel(LargestFile file, ItemActionsViewModel actions)
{
    public ItemActionsViewModel Actions => actions;

    public ItemReference Item { get; } = new(file.FullPath, file.AllocatedBytes);

    public bool CanRemove { get; } = actions.CanRemove(file.FullPath);

    public string Name => file.Name;

    public string Folder { get; } = file.Directory.GetFullPath();

    public string AllocatedText { get; } = ByteSize.Format(file.AllocatedBytes);

    public string SizeText { get; } = ByteSize.Format(file.Bytes);

    public string LastWriteText { get; } =
        file.LastWriteTimeUtc.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);
}
