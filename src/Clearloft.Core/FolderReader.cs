namespace Clearloft.Core;

/// <summary>What a read of one folder found.</summary>
public enum FolderReadOutcome
{
    /// <summary>The folder was read. <see cref="FolderRead.Fresh"/> holds its new tree.</summary>
    Updated,

    /// <summary>The folder is gone, and its parent folder is still there.</summary>
    Removed,

    /// <summary>The folder could not be read now. Its old numbers stay.</summary>
    Unreadable,
}

/// <summary>The result of <see cref="FolderReader.ReadAsync"/>. <paramref name="Fresh"/> is set only for <see cref="FolderReadOutcome.Updated"/>.</summary>
public sealed record FolderRead(FolderReadOutcome Outcome, DirectoryNode? Fresh);

/// <summary>Reads one folder again, for a refresh of a part of the tree and for the follow of a folder.</summary>
public static class FolderReader
{
    /// <summary>
    /// Reads the folder with its totals only: the lists of the largest files stay off. A missing folder is
    /// <see cref="FolderReadOutcome.Removed"/> only when its parent folder exists: a missing parent can be a drive or
    /// a network share that is away. Any other error is <see cref="FolderReadOutcome.Unreadable"/>.
    /// </summary>
    /// <remarks>
    /// All of the work, also the first checks of the scanner and the checks of a missing folder, runs on the thread
    /// pool: on a network share that is away, these calls can block for seconds, and the caller is the UI thread.
    /// </remarks>
    /// <exception cref="OperationCanceledException">The read was cancelled.</exception>
    public static Task<FolderRead> ReadAsync(IDiskScanner scanner, string path, CancellationToken ct) =>
        Task.Run(() => ReadCoreAsync(scanner, path, ct), ct);

    private static async Task<FolderRead> ReadCoreAsync(IDiskScanner scanner, string path, CancellationToken ct)
    {
        var options = new ScanOptions { LargestFilesCount = 0, LargeFilesCount = 0 };
        try
        {
            ScanResult result = await scanner.ScanAsync(path, options, cancellationToken: ct);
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

    private static bool IsRemoved(string path)
    {
        if (Directory.Exists(path))
        {
            return false;
        }

        string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
        return parent is not null && Directory.Exists(parent);
    }
}
