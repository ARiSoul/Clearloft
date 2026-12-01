using System.Runtime.Versioning;
using Clearloft.Core;

namespace Clearloft.Scanning;

/// <summary>
/// Picks the best scanner for each scan: the MFT scanner for a whole NTFS drive when the app runs
/// as administrator, and the directory scanner for everything else. If the MFT read fails for any
/// reason, it falls back to the directory scanner, so a scan never fails because of the MFT.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AutoDiskScanner(Win32DiskScanner directoryScanner, MftDiskScanner mftScanner) : IDiskScanner
{
    public async Task<ScanResult> ScanAsync(
        string rootPath,
        ScanOptions? options = null,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (MftDiskScanner.CanScan(rootPath))
        {
            try
            {
                return await mftScanner.ScanAsync(rootPath, options, progress, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Unusual volume layout or a read error: the directory scanner still works.
            }
        }

        return await directoryScanner.ScanAsync(rootPath, options, progress, cancellationToken).ConfigureAwait(false);
    }
}
