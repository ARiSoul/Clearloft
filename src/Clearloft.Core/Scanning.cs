namespace Clearloft.Core;

/// <summary>Reads a folder tree from disk.</summary>
public interface IDiskScanner
{
    /// <exception cref="DirectoryNotFoundException">The root folder does not exist, or it was gone at the end of the scan.</exception>
    /// <exception cref="OperationCanceledException">The scan was cancelled.</exception>
    Task<ScanResult> ScanAsync(
        string rootPath,
        ScanOptions? options = null,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

public sealed record ScanOptions
{
    public static ScanOptions Default { get; } = new();

    /// <summary>Number of folders read at the same time.</summary>
    public int MaxDegreeOfParallelism { get; init; } = Math.Clamp(Environment.ProcessorCount, 2, 16);

    /// <summary>How many of the largest files to keep. Zero turns the list off.</summary>
    public int LargestFilesCount { get; init; } = 200;

    /// <summary>Files this big or bigger go to <see cref="ScanResult.LargeFiles"/>, for cleanup rules.</summary>
    public long LargeFileMinBytes { get; init; } = 32L * 1024 * 1024;

    /// <summary>How many large files to keep, largest first. Zero turns the list off.</summary>
    public int LargeFilesCount { get; init; } = 5000;

    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(150);
}

public readonly record struct ScanProgress(long Files, long Directories, long AllocatedBytes, TimeSpan Elapsed);

public sealed record ScanStatistics(
    long Files,
    long Directories,
    long AccessDeniedDirectories,
    long OtherErrorDirectories,
    long SkippedReparsePoints);

public sealed record ScanResult(
    DirectoryNode Root,
    IReadOnlyList<LargestFile> LargestFiles,
    ScanStatistics Statistics,
    TimeSpan Duration,
    ScanMethod Method = ScanMethod.Directory)
{
    /// <summary>
    /// Every file of at least <see cref="ScanOptions.LargeFileMinBytes"/> (up to
    /// <see cref="ScanOptions.LargeFilesCount"/>, largest first), with its last write time.
    /// The cleanup rules for old large files read this list.
    /// </summary>
    public IReadOnlyList<LargestFile> LargeFiles { get; init; } = [];
}

public enum ScanMethod
{
    /// <summary>Folder by folder, through the Windows directory APIs.</summary>
    Directory,

    /// <summary>The NTFS Master File Table, read directly (administrator only).</summary>
    Mft,
}

public sealed record LargestFile(
    DirectoryNode Directory,
    string Name,
    long Bytes,
    long AllocatedBytes,
    DateTime LastWriteTimeUtc)
{
    public string FullPath => Path.Join(Directory.GetFullPath(), Name);
}
