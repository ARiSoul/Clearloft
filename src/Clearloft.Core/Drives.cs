namespace Clearloft.Core;

public interface IDriveService
{
    IReadOnlyList<DriveSummary> GetDrives();
}

public enum DriveKind
{
    Fixed,
    Removable,
}

public sealed record DriveSummary(
    string RootPath,
    string Label,
    string Format,
    DriveKind Kind,
    long TotalBytes,
    long FreeBytes)
{
    public long UsedBytes => TotalBytes - FreeBytes;

    public double UsedFraction => TotalBytes <= 0 ? 0 : (double)UsedBytes / TotalBytes;
}
