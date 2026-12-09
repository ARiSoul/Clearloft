using System.Runtime.Versioning;
using Clearloft.Core;
using Microsoft.Win32.SafeHandles;
using static Clearloft.Scanning.NativeMethods;

namespace Clearloft.Scanning;

/// <summary>Reads one folder again, for a refresh of a part of the tree and for the follow of a folder.</summary>
[SupportedOSPlatform("windows")]
public static class FolderReader
{
    /// <summary>
    /// Reads the folder with its totals only: the lists of the largest files stay off. A missing folder is
    /// <see cref="FolderReadOutcome.Removed"/> only when its parent folder exists: a missing parent can be a drive or
    /// a network share that is away. Any other error is <see cref="FolderReadOutcome.Unreadable"/>.
    /// </summary>
    /// <param name="scannedRoot">
    /// The root of the scan that the folder belongs to. It can be a link, as in a scan. When a folder below it, down to
    /// <paramref name="path"/>, is now a junction or a symbolic link, nothing is read and the outcome is
    /// <see cref="FolderReadOutcome.Removed"/>: a scan does not follow that link either.
    /// </param>
    /// <remarks>
    /// All of the work, also the first checks of the scanner and the checks of a missing folder, runs on the thread
    /// pool: on a network share that is away, these calls can block for seconds, and the caller is the UI thread.
    /// </remarks>
    /// <exception cref="OperationCanceledException">The read was cancelled.</exception>
    public static Task<FolderRead> ReadAsync(IDiskScanner scanner, string scannedRoot, string path, CancellationToken ct) =>
        Task.Run(() => ReadCoreAsync(scanner, ToExactPath(scannedRoot), ToExactPath(path), ct), ct);

    private static async Task<FolderRead> ReadCoreAsync(IDiskScanner scanner, string scannedRoot, string path, CancellationToken ct)
    {
        if (IsBehindLink(scannedRoot, path))
        {
            return new FolderRead(FolderReadOutcome.Removed, null);
        }

        var options = new ScanOptions { LargestFilesCount = 0, LargeFilesCount = 0 };
        try
        {
            ScanResult result = await scanner.ScanAsync(path, options, cancellationToken: ct).ConfigureAwait(false);
            return result.Root.ReadError == DirectoryReadError.None
                ? new FolderRead(FolderReadOutcome.Updated, result.Root)
                : new FolderRead(FolderReadOutcome.Unreadable, null);
        }
        catch (DirectoryNotFoundException)
        {
            return new FolderRead(IsRemoved(path) ? FolderReadOutcome.Removed : FolderReadOutcome.Unreadable, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new FolderRead(FolderReadOutcome.Unreadable, null);
        }
    }

    /// <summary>
    /// The \\?\ form of the path. Without it Windows drops a dot or a space at the end of a name, and "Photos." would
    /// give the numbers of "Photos". The scan of the whole tree opens its folders in this form too.
    /// </summary>
    private static string ToExactPath(string path) => PathUtil.ToLongPath(Path.TrimEndingDirectorySeparator(path));

    private static bool IsRemoved(string path) =>
        !Directory.Exists(path) && Path.GetDirectoryName(path) is { } parent && Directory.Exists(parent);

    /// <summary>True when the folder, or a folder between it and the scanned root, is a link. The root does not count.</summary>
    private static bool IsBehindLink(string scannedRoot, string path)
    {
        for (string? current = path; current is not null && current.Length > scannedRoot.Length; current = Path.GetDirectoryName(current))
        {
            if (IsLink(current))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True for a junction or a symbolic link, with the same test as a scan. Other reparse points (OneDrive,
    /// deduplication...) are real folders. False when the folder cannot be opened: the read then finds out why.
    /// </summary>
    private static unsafe bool IsLink(string path)
    {
        using SafeFileHandle handle = CreateFile(
            path,
            FILE_READ_ATTRIBUTES,
            FILE_SHARE_READ_WRITE_DELETE,
            securityAttributes: 0,
            OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
            templateFile: 0);

        FILE_ATTRIBUTE_TAG_INFO info;
        return !handle.IsInvalid
            && GetFileInformationByHandleEx(handle, FileAttributeTagInfo, &info, (uint)sizeof(FILE_ATTRIBUTE_TAG_INFO))
            && IsNameSurrogate(info.FileAttributes, info.ReparseTag);
    }
}
