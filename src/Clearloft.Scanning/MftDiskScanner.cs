using System.Diagnostics;
using System.Runtime.Versioning;
using Clearloft.Core;
using Clearloft.Scanning.Mft;

namespace Clearloft.Scanning;

/// <summary>
/// Scans a whole NTFS volume by reading its Master File Table directly, in large sequential
/// blocks, instead of asking Windows for each folder. Much faster on big drives, sees every
/// folder (no "access denied"), and counts hard links once. Needs administrator rights.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MftDiskScanner : IDiskScanner
{
    private const uint ReparsePointAttribute = 0x400;

    /// <summary>True when this scanner can read the folder: a drive root of an NTFS volume, as administrator.</summary>
    public static bool CanScan(string rootPath)
    {
        try
        {
            string full = PathUtil.NormalizeRoot(rootPath);
            string? root = Path.GetPathRoot(full);
            if (root is null || !string.Equals(full, root, StringComparison.OrdinalIgnoreCase) || root.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return false;
            }

            var drive = new DriveInfo(root);
            return Environment.IsPrivilegedProcess &&
                   drive.IsReady &&
                   drive.DriveType is DriveType.Fixed or DriveType.Removable &&
                   string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public async Task<ScanResult> ScanAsync(
        string rootPath,
        ScanOptions? options = null,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        options ??= ScanOptions.Default;
        string root = PathUtil.NormalizeRoot(rootPath);

        var stopwatch = Stopwatch.StartNew();
        var counters = new Counters();
        using var reporterStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task reporter = progress is null
            ? Task.CompletedTask
            : ReportAsync(counters, progress, options.ProgressInterval, stopwatch, reporterStop.Token);

        try
        {
            ScanResult result = await Task.Run(() => Scan(root, options, counters, stopwatch, cancellationToken), cancellationToken).ConfigureAwait(false);
            progress?.Report(new ScanProgress(result.Statistics.Files, result.Statistics.Directories, result.Root.TotalAllocatedBytes, stopwatch.Elapsed));
            return result;
        }
        finally
        {
            await reporterStop.CancelAsync().ConfigureAwait(false);
            await reporter.ConfigureAwait(false);
        }
    }

    private static ScanResult Scan(string root, ScanOptions options, Counters counters, Stopwatch stopwatch, CancellationToken cancellationToken)
    {
        using MftVolume volume = MftVolume.Open(root);
        if (volume.RecordCount > int.MaxValue)
        {
            throw new NotSupportedException("The MFT has too many records.");
        }

        MftIndex index = ReadIndex(volume, counters, cancellationToken);
        MftTree tree = MftTreeBuilder.Build(index, root);
        (IReadOnlyList<LargestFile> largest, IReadOnlyList<LargestFile> large) = ReadFileDetails(volume, index, tree, options);

        TreeAggregator.ComputeTotals(tree.Root);
        stopwatch.Stop();

        var statistics = new ScanStatistics(
            tree.Files,
            tree.Directories + 1,
            AccessDeniedDirectories: 0,
            OtherErrorDirectories: tree.Unreachable,
            SkippedReparsePoints: tree.ReparsePoints);

        return new ScanResult(tree.Root, largest, statistics, stopwatch.Elapsed, ScanMethod.Mft) { LargeFiles = large };
    }

    /// <summary>First pass: one sequential read of the whole MFT.</summary>
    private static MftIndex ReadIndex(MftVolume volume, Counters counters, CancellationToken cancellationToken)
    {
        var index = new MftIndex((int)volume.RecordCount);
        var record = new MftRecord();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> nameLookup = names.GetAlternateLookup<ReadOnlySpan<char>>();

        volume.ReadAll(
            (number, buffer) =>
            {
                if (!MftRecordParser.IsInUse(buffer) || !MftRecordParser.TryParse(buffer, record))
                {
                    return;
                }

                bool isBase = record.BaseRecord == 0;
                ulong target = isBase ? (ulong)number : record.BaseRecord;
                if (target >= (ulong)index.Count)
                {
                    return;
                }

                int slot = (int)target;
                if (isBase)
                {
                    byte flags = MftIndex.InUse;
                    if (record.IsDirectory)
                    {
                        flags |= MftIndex.Directory;
                    }

                    // Only junctions and symbolic links are skipped. A folder with another kind of
                    // reparse point (OneDrive, deduplication...) holds real files of its own.
                    if ((record.StandardAttributes & ReparsePointAttribute) != 0 && record.IsLink)
                    {
                        flags |= MftIndex.ReparsePoint;
                    }

                    index.Flags[slot] |= flags;
                    if (record.IsDirectory)
                    {
                        counters.Directories++;
                    }
                    else
                    {
                        counters.Files++;
                    }
                }

                // A name can be in the base record or, for big folders and files with many links,
                // in an extension record. Keep the first long name; a DOS 8.3 name only until then.
                int best = record.BestNameIndex();
                if (best >= 0)
                {
                    MftFileName name = record.Names[best];
                    bool isLong = name.Namespace != MftFileName.Dos;
                    byte current = index.Flags[slot];
                    bool hasName = (current & MftIndex.HasName) != 0;
                    bool hasLongName = (current & MftIndex.LongName) != 0;

                    if (!hasName || (isLong && !hasLongName))
                    {
                        index.Parent[slot] = (uint)Math.Min(name.ParentRecord, uint.MaxValue);
                        index.Flags[slot] |= (byte)(MftIndex.HasName | (isLong ? MftIndex.LongName : 0));

                        // Folder names are kept; an extension record does not say if it is a folder,
                        // so keep its name too (rare, and harmless for files).
                        if (!isBase || record.IsDirectory)
                        {
                            ReadOnlySpan<char> text = MftRecordParser.GetName(buffer, name);
                            index.DirectoryNames[(uint)slot] = nameLookup.TryGetValue(text, out string? shared)
                                ? shared
                                : Add(names, new string(text));
                        }
                    }
                }

                if (record.HasData)
                {
                    index.Bytes[slot] = record.DataBytes;
                    index.Allocated[slot] = record.DataAllocated;
                    counters.AllocatedBytes += record.DataAllocated;
                }
            },
            cancellationToken);

        return index;
    }

    /// <summary>
    /// Second pass: read again only the records of the largest files and of the large files, to
    /// get their names and last write times. File names are never kept for the whole volume.
    /// </summary>
    private static (IReadOnlyList<LargestFile> Largest, IReadOnlyList<LargestFile> Large) ReadFileDetails(
        MftVolume volume,
        MftIndex index,
        MftTree tree,
        ScanOptions options)
    {
        HashSet<int> largest = TopFiles(index, options.LargestFilesCount, minBytes: 0);
        HashSet<int> large = TopFiles(index, options.LargeFilesCount, options.LargeFileMinBytes);

        byte[] buffer = new byte[volume.RecordSize];
        var record = new MftRecord();
        var details = new Dictionary<int, LargestFile>(largest.Count + large.Count);

        foreach (int number in largest.Concat(large))
        {
            if (details.ContainsKey(number))
            {
                continue;
            }

            volume.ReadRecord(number, buffer);
            int best = MftRecordParser.TryParse(buffer, record) ? record.BestNameIndex() : -1;
            if (best < 0)
            {
                continue;
            }

            details[number] = new LargestFile(
                tree.FolderOfRecord(index.Parent[number]),
                new string(MftRecordParser.GetName(buffer, record.Names[best])),
                index.Bytes[number],
                index.Allocated[number],
                DateTime.FromFileTimeUtc(Math.Max(0, record.LastWriteTime)));
        }

        return (Sorted(largest), Sorted(large));

        List<LargestFile> Sorted(HashSet<int> numbers) => numbers
            .Where(details.ContainsKey)
            .Select(n => details[n])
            .OrderByDescending(static f => f.AllocatedBytes)
            .ThenBy(static f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The record numbers of the <paramref name="capacity"/> files with the most space on disk, from a minimum size.</summary>
    private static HashSet<int> TopFiles(MftIndex index, int capacity, long minBytes)
    {
        if (capacity <= 0)
        {
            return [];
        }

        var heap = new PriorityQueue<int, long>(capacity + 1);
        for (int i = 0; i < index.Count; i++)
        {
            long allocated = index.Allocated[i];
            if (!index.IsFile(i) || allocated < minBytes)
            {
                continue;
            }

            if (heap.Count < capacity)
            {
                heap.Enqueue(i, allocated);
            }
            else if (heap.TryPeek(out _, out long smallest) && allocated > smallest)
            {
                heap.EnqueueDequeue(i, allocated);
            }
        }

        return heap.UnorderedItems.Select(static item => item.Element).ToHashSet();
    }

    private static string Add(Dictionary<string, string> names, string name)
    {
        names[name] = name;
        return name;
    }

    private static async Task ReportAsync(
        Counters counters,
        IProgress<ScanProgress> progress,
        TimeSpan interval,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                progress.Report(new ScanProgress(
                    Volatile.Read(ref counters.Files),
                    Volatile.Read(ref counters.Directories),
                    Volatile.Read(ref counters.AllocatedBytes),
                    stopwatch.Elapsed));
            }
        }
        catch (OperationCanceledException)
        {
            // The scan ended or was cancelled.
        }
    }

    /// <summary>Written by the single reading thread, read by the progress timer.</summary>
    private sealed class Counters
    {
        public long Files;
        public long Directories;
        public long AllocatedBytes;
    }
}
