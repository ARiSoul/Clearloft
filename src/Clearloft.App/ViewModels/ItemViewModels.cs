using System.Globalization;
using Clearloft.Core;

namespace Clearloft.App.ViewModels;

public sealed class DriveItemViewModel(DriveSummary drive)
{
    public string RootPath => drive.RootPath;

    public string Title { get; } =
        $"{(string.IsNullOrWhiteSpace(drive.Label) ? "Disco local" : drive.Label)} ({drive.RootPath.TrimEnd('\\')})";

    public string Subtitle { get; } =
        $"{ByteSize.Format(drive.FreeBytes)} livres de {ByteSize.Format(drive.TotalBytes)} · {drive.Format}";

    public double UsedPercent { get; } = drive.UsedFraction * 100;
}

public sealed class LargestFileViewModel(LargestFile file)
{
    public string Name => file.Name;

    public string Folder { get; } = file.Directory.GetFullPath();

    public string AllocatedText { get; } = ByteSize.Format(file.AllocatedBytes);

    public string SizeText { get; } = ByteSize.Format(file.Bytes);

    public string LastWriteText { get; } =
        file.LastWriteTimeUtc.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);
}
