using System.Runtime.Versioning;
using Clearloft.Core;

namespace Clearloft.Cleanup;

public enum CleanupMode
{
    /// <summary>Send to the Recycle Bin. The space is freed only when the Recycle Bin is emptied.</summary>
    RecycleBin,

    /// <summary>Delete permanently. Frees the space at once and cannot be undone.</summary>
    Permanent,
}

public readonly record struct CleanupProgress(int ItemsDone, int ItemsTotal, long FilesDeleted, long BytesFreed);

public sealed record CleanupResult(
    CleanupMode Mode,
    int ItemsTotal,
    int ItemsDone,
    int ItemsFailed,
    int ItemsRejected,
    long FilesDeleted,
    long FilesFailed,
    long BytesFreed,
    bool Cancelled,
    int ItemsNotRecyclable = 0);

public interface ICleanupExecutor
{
    /// <summary>Removes the selected rule findings, with the strict <see cref="TargetPolicy.Rules"/> checks.</summary>
    Task<CleanupResult> RunAsync(
        IReadOnlyList<CleanupFinding> findings,
        CleanupMode mode,
        nint ownerWindow,
        IProgress<CleanupProgress>? progress,
        CancellationToken cancellationToken);

    /// <summary>Removes files or folders the user picked by hand, with the <see cref="TargetPolicy.UserChoice"/> checks.</summary>
    Task<CleanupResult> RunPathsAsync(
        IReadOnlyList<string> paths,
        CleanupMode mode,
        nint ownerWindow,
        IProgress<CleanupProgress>? progress,
        CancellationToken cancellationToken);
}

/// <summary>
/// Removes the planned paths one by one, so one locked file never blocks the rest, the user can
/// cancel between items, and progress is always known.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class CleanupExecutor(CleanupPlanner planner) : ICleanupExecutor
{
    private const int PermanentParallelism = 4;
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(150);

    public async Task<CleanupResult> RunAsync(
        IReadOnlyList<CleanupFinding> findings,
        CleanupMode mode,
        nint ownerWindow,
        IProgress<CleanupProgress>? progress,
        CancellationToken cancellationToken)
    {
        CleanupPlan plan = await Task.Run(() => planner.BuildPlan(findings), cancellationToken);
        return await ExecuteAsync(plan, mode, ownerWindow, progress, cancellationToken);
    }

    public Task<CleanupResult> RunPathsAsync(
        IReadOnlyList<string> paths,
        CleanupMode mode,
        nint ownerWindow,
        IProgress<CleanupProgress>? progress,
        CancellationToken cancellationToken) =>
        ExecuteAsync(planner.BuildPlanForPaths(paths), mode, ownerWindow, progress, cancellationToken);

    private static async Task<CleanupResult> ExecuteAsync(
        CleanupPlan plan,
        CleanupMode mode,
        nint ownerWindow,
        IProgress<CleanupProgress>? progress,
        CancellationToken cancellationToken)
    {
        var counters = new DeleteCounters();
        int total = plan.Targets.Count;

        using var reporterStop = new CancellationTokenSource();
        Task reporter = progress is null
            ? Task.CompletedTask
            : ReportAsync(counters, total, progress, reporterStop.Token);

        bool cancelled = false;
        try
        {
            if (mode == CleanupMode.RecycleBin)
            {
                cancelled = await ShellOperations.RunOnStaThreadAsync(
                    () => Recycle(plan.Targets, ownerWindow, counters, cancellationToken));
            }
            else
            {
                await Parallel.ForEachAsync(
                    plan.Targets,
                    new ParallelOptions { MaxDegreeOfParallelism = PermanentParallelism, CancellationToken = cancellationToken },
                    (path, token) =>
                    {
                        counters.ItemFinished(PermanentDeleter.Delete(path, counters, token));
                        return ValueTask.CompletedTask;
                    });
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        finally
        {
            await reporterStop.CancelAsync();
            await reporter;
        }

        progress?.Report(counters.Snapshot(total));
        return new CleanupResult(
            mode,
            total,
            counters.ItemsDone,
            counters.ItemsFailed,
            plan.Rejected.Count,
            counters.FilesDeleted,
            counters.FilesFailed,
            counters.BytesFreed,
            cancelled,
            counters.ItemsNotRecyclable);
    }

    private static bool Recycle(IReadOnlyList<string> targets, nint ownerWindow, DeleteCounters counters, CancellationToken cancellationToken)
    {
        foreach (string path in targets)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return true;
            }

            // The shell has no exact form: it would send "twin" to the Recycle Bin for "twin.". Leave such an item.
            if (ExactPath.HasTrimmedName(path))
            {
                counters.ItemNotRecyclable();
                continue;
            }

            int result = ShellOperations.RecycleOne(path, ownerWindow);
            string exact = ExactPath.ToExtended(path);
            bool gone = !File.Exists(exact) && !Directory.Exists(exact);
            counters.ItemFinished(result == 0 && gone);
        }

        return false;
    }

    private static async Task ReportAsync(DeleteCounters counters, int total, IProgress<CleanupProgress> progress, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(ProgressInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                progress.Report(counters.Snapshot(total));
            }
        }
        catch (OperationCanceledException)
        {
            // The operation ended.
        }
    }
}

internal sealed class DeleteCounters
{
    private int _itemsDone;
    private int _itemsFailed;
    private int _itemsNotRecyclable;
    private long _filesDeleted;
    private long _filesFailed;
    private long _bytesFreed;

    public int ItemsDone => Volatile.Read(ref _itemsDone);

    public int ItemsFailed => Volatile.Read(ref _itemsFailed);

    /// <summary>Items left because a name in their path ends in a dot or a space.</summary>
    public int ItemsNotRecyclable => Volatile.Read(ref _itemsNotRecyclable);

    public long FilesDeleted => Interlocked.Read(ref _filesDeleted);

    public long FilesFailed => Interlocked.Read(ref _filesFailed);

    public long BytesFreed => Interlocked.Read(ref _bytesFreed);

    public void ItemFinished(bool success)
    {
        if (success)
        {
            Interlocked.Increment(ref _itemsDone);
        }
        else
        {
            Interlocked.Increment(ref _itemsFailed);
        }
    }

    public void ItemNotRecyclable() => Interlocked.Increment(ref _itemsNotRecyclable);

    public void FileDeleted(long bytes)
    {
        Interlocked.Increment(ref _filesDeleted);
        Interlocked.Add(ref _bytesFreed, bytes);
    }

    public void FileFailed() => Interlocked.Increment(ref _filesFailed);

    public CleanupProgress Snapshot(int total) =>
        new(ItemsDone + ItemsFailed + ItemsNotRecyclable, total, FilesDeleted, BytesFreed);
}

/// <summary>
/// Deletes a file or folder tree permanently. Skips files that are in use instead of stopping,
/// clears the read-only attribute, and removes junctions and symbolic links without following them.
/// </summary>
internal static class PermanentDeleter
{
    private static readonly EnumerationOptions DirectChildren = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    /// <returns>True if the path no longer exists.</returns>
    public static bool Delete(string path, DeleteCounters counters, CancellationToken cancellationToken)
    {
        // The exact form, or "twin." would delete "twin". Entries listed below it keep the form.
        path = ExactPath.ToExtended(path);
        FileSystemInfo? item = GetInfo(path);
        if (item is null)
        {
            return true;
        }

        if (item is FileInfo file)
        {
            DeleteFile(file, counters);
        }
        else if (item.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            RemoveLink((DirectoryInfo)item);
        }
        else
        {
            DeleteTree(path, counters, cancellationToken);
        }

        return !File.Exists(path) && !Directory.Exists(path);
    }

    private static void DeleteTree(string root, DeleteCounters counters, CancellationToken cancellationToken)
    {
        // Iterative post-order: delete the contents of a folder, then the folder.
        var stack = new Stack<(string Path, bool ContentsDone)>();
        stack.Push((root, false));

        while (stack.TryPop(out (string Path, bool ContentsDone) current))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (current.ContentsDone)
            {
                TryRemoveEmptyDirectory(current.Path);
                continue;
            }

            stack.Push((current.Path, true));

            List<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(current.Path).EnumerateFileSystemInfos("*", DirectChildren).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                counters.FileFailed();
                continue;
            }

            foreach (FileSystemInfo entry in entries)
            {
                if (entry is DirectoryInfo directory)
                {
                    if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        RemoveLink(directory);
                    }
                    else
                    {
                        stack.Push((directory.FullName, false));
                    }
                }
                else
                {
                    DeleteFile((FileInfo)entry, counters);
                }
            }
        }
    }

    private static void DeleteFile(FileInfo file, DeleteCounters counters)
    {
        try
        {
            long bytes = file.Attributes.HasFlag(FileAttributes.ReparsePoint) ? 0 : file.Length;
            if (file.Attributes.HasFlag(FileAttributes.ReadOnly))
            {
                file.Attributes &= ~FileAttributes.ReadOnly;
            }

            file.Delete();
            counters.FileDeleted(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            counters.FileFailed();
        }
    }

    /// <summary>Removes a junction or directory symbolic link. The folder it points to is not touched.</summary>
    private static void RemoveLink(DirectoryInfo link)
    {
        try
        {
            link.Delete(recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leave it.
        }
    }

    private static void TryRemoveEmptyDirectory(string path)
    {
        try
        {
            var directory = new DirectoryInfo(path);
            if (directory.Attributes.HasFlag(FileAttributes.ReadOnly))
            {
                directory.Attributes &= ~FileAttributes.ReadOnly;
            }

            directory.Delete(recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not empty: a file inside is in use.
        }
    }

    private static FileSystemInfo? GetInfo(string path)
    {
        var directory = new DirectoryInfo(path);
        if (directory.Exists)
        {
            return directory;
        }

        var file = new FileInfo(path);
        return file.Exists ? file : null;
    }
}
