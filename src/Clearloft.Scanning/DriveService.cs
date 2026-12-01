using System.Runtime.Versioning;
using Clearloft.Core;

namespace Clearloft.Scanning;

[SupportedOSPlatform("windows")]
public sealed class DriveService : IDriveService
{
    public IReadOnlyList<DriveSummary> GetDrives()
    {
        var drives = new List<DriveSummary>();
        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            DriveKind? kind = drive.DriveType switch
            {
                DriveType.Fixed => DriveKind.Fixed,
                DriveType.Removable => DriveKind.Removable,
                _ => null,
            };

            if (kind is null)
            {
                continue;
            }

            try
            {
                if (!drive.IsReady)
                {
                    continue;
                }

                drives.Add(new DriveSummary(
                    drive.Name,
                    drive.VolumeLabel,
                    drive.DriveFormat,
                    kind.Value,
                    drive.TotalSize,
                    drive.TotalFreeSpace));
            }
            catch (IOException)
            {
                // The drive went away while we read it.
            }
            catch (UnauthorizedAccessException)
            {
                // No permission to query this volume.
            }
        }

        return drives;
    }
}
