using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading.Channels;
using Clearloft.Core;
using Microsoft.Win32.SafeHandles;
using static Clearloft.Scanning.NativeMethods;

namespace Clearloft.Scanning;

/// <summary>
/// One scan run. Workers take folders from a shared queue, read them, and put the subfolders
/// they find back on the queue. The queue closes when the count of pending folders reaches zero.
/// Each folder node is written only by the worker that reads it, so the tree needs no locks.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class ScanSession
{
    private const int BufferSize = 64 * 1024;

    private readonly ScanOptions _options;
    private readonly CancellationToken _cancellationToken;
    private readonly Channel<WorkItem> _queue = Channel.CreateUnbounded<WorkItem>(
        new UnboundedChannelOptions { SingleReader = false, SingleWriter = false });
    private readonly TopFilesCollector[] _collectors;
    private readonly TopFilesCollector[] _largeCollectors;

    // Folder names repeat a lot (bin, obj, Debug, node_modules, en-US...): about three in four on a
    // system drive. Sharing one string per distinct name saves memory for the life of the tree.
    // The lookup by span finds an existing name without allocating a new string first.
    private readonly ConcurrentDictionary<string, string> _names = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> _nameLookup;

    private long _pending;
    private long _files;
    private long _directories;
    private long _allocatedBytes;
    private long _accessDenied;
    private long _otherErrors;
    private long _skippedReparsePoints;

    public ScanSession(DirectoryNode root, ScanOptions options, CancellationToken cancellationToken)
    {
        Root = root;
        _options = options;
        _cancellationToken = cancellationToken;
        _nameLookup = _names.GetAlternateLookup<ReadOnlySpan<char>>();
        _collectors = new TopFilesCollector[Math.Max(1, options.MaxDegreeOfParallelism)];
        _largeCollectors = new TopFilesCollector[_collectors.Length];
        for (int i = 0; i < _largeCollectors.Length; i++)
        {
            _largeCollectors[i] = new TopFilesCollector(options.LargeFilesCount);
        }

        for (int i = 0; i < _collectors.Length; i++)
        {
            _collectors[i] = new TopFilesCollector(options.LargestFilesCount);
        }
    }

    public DirectoryNode Root { get; }

    public async Task RunAsync()
    {
        _pending = 1;
        _queue.Writer.TryWrite(new WorkItem(Root, Root.Name));

        var workers = new Task[_collectors.Length];
        for (int i = 0; i < workers.Length; i++)
        {
            TopFilesCollector collector = _collectors[i];
            TopFilesCollector large = _largeCollectors[i];
            workers[i] = Task.Run(() => WorkerAsync(collector, large), _cancellationToken);
        }

        await Task.WhenAll(workers).ConfigureAwait(false);
    }

    public ScanProgress Snapshot(TimeSpan elapsed) => new(
        Interlocked.Read(ref _files),
        Interlocked.Read(ref _directories),
        Interlocked.Read(ref _allocatedBytes),
        elapsed);

    public ScanStatistics GetStatistics() => new(
        Interlocked.Read(ref _files),
        Interlocked.Read(ref _directories),
        Interlocked.Read(ref _accessDenied),
        Interlocked.Read(ref _otherErrors),
        Interlocked.Read(ref _skippedReparsePoints));

    public IReadOnlyList<LargestFile> GetLargestFiles() =>
        TopFilesCollector.Merge(_collectors, _options.LargestFilesCount);

    public IReadOnlyList<LargestFile> GetLargeFiles() =>
        TopFilesCollector.Merge(_largeCollectors, _options.LargeFilesCount);

    private async Task WorkerAsync(TopFilesCollector collector, TopFilesCollector large)
    {
        byte[] buffer = GC.AllocateUninitializedArray<byte>(BufferSize, pinned: true);
        ChannelReader<WorkItem> reader = _queue.Reader;

        try
        {
            while (await reader.WaitToReadAsync(_cancellationToken).ConfigureAwait(false))
            {
                while (reader.TryRead(out WorkItem item))
                {
                    try
                    {
                        ScanDirectory(item, buffer, collector, large);
                    }
                    finally
                    {
                        if (Interlocked.Decrement(ref _pending) == 0)
                        {
                            _queue.Writer.TryComplete();
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Stop the other workers too, so the scan fails instead of hanging.
            _queue.Writer.TryComplete(ex);
            throw;
        }
    }

    private unsafe void ScanDirectory(WorkItem item, byte[] buffer, TopFilesCollector collector, TopFilesCollector large)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _directories);

        using SafeFileHandle handle = CreateFile(
            PathUtil.ToLongPath(item.Path),
            FILE_LIST_DIRECTORY,
            FILE_SHARE_READ_WRITE_DELETE,
            securityAttributes: 0,
            OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS,
            templateFile: 0);

        if (handle.IsInvalid)
        {
            RecordError(item.Node, Marshal.GetLastPInvokeError());
            return;
        }

        long bytes = 0;
        long allocated = 0;
        int files = 0;
        int infoClass = FileFullDirectoryRestartInfo;

        fixed (byte* pointer = buffer)
        {
            while (GetFileInformationByHandleEx(handle, infoClass, pointer, (uint)buffer.Length))
            {
                infoClass = FileFullDirectoryInfo;
                var span = new ReadOnlySpan<byte>(pointer, buffer.Length);
                int offset = 0;

                while (true)
                {
                    ReadOnlySpan<byte> entry = span[offset..];
                    int next = (int)MemoryMarshal.Read<uint>(entry[OffsetNextEntry..]);
                    uint attributes = MemoryMarshal.Read<uint>(entry[OffsetFileAttributes..]);
                    int nameLength = (int)MemoryMarshal.Read<uint>(entry[OffsetFileNameLength..]);
                    ReadOnlySpan<char> name = MemoryMarshal.Cast<byte, char>(entry.Slice(OffsetFileName, nameLength));

                    if ((attributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
                    {
                        if (name is not "." and not "..")
                        {
                            uint reparseTag = MemoryMarshal.Read<uint>(entry[OffsetEaSize..]);
                            AddSubdirectory(item, name, attributes, reparseTag);
                        }
                    }
                    else
                    {
                        long size = MemoryMarshal.Read<long>(entry[OffsetEndOfFile..]);
                        long onDisk = MemoryMarshal.Read<long>(entry[OffsetAllocationSize..]);
                        bytes += size;
                        allocated += onDisk;
                        files++;

                        bool forLargest = onDisk > collector.Threshold;
                        bool forLarge = onDisk >= _options.LargeFileMinBytes && onDisk > large.Threshold;
                        if (forLargest || forLarge)
                        {
                            long lastWrite = MemoryMarshal.Read<long>(entry[OffsetLastWriteTime..]);
                            var file = new LargestFile(
                                item.Node,
                                new string(name),
                                size,
                                onDisk,
                                DateTime.FromFileTimeUtc(Math.Max(0, lastWrite)));

                            if (forLargest)
                            {
                                collector.Offer(file);
                            }

                            if (forLarge)
                            {
                                large.Offer(file);
                            }
                        }
                    }

                    if (next == 0)
                    {
                        break;
                    }

                    offset += next;
                }
            }
        }

        int error = Marshal.GetLastPInvokeError();
        if (error != ERROR_NO_MORE_FILES)
        {
            RecordError(item.Node, error);
        }

        item.Node.SetOwnFiles(bytes, allocated, files);
        Interlocked.Add(ref _files, files);
        Interlocked.Add(ref _allocatedBytes, allocated);
    }

    private void AddSubdirectory(WorkItem parent, ReadOnlySpan<char> name, uint attributes, uint reparseTag)
    {
        if ((attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0 && (reparseTag & IO_REPARSE_TAG_NAME_SURROGATE) != 0)
        {
            // Junction or symbolic link: following it would count data twice or loop forever.
            // Other reparse points (OneDrive, deduplication...) are real folders: read them.
            Interlocked.Increment(ref _skippedReparsePoints);
            return;
        }

        string childName = Intern(name);
        DirectoryNode child = parent.Node.AddChild(childName);
        Interlocked.Increment(ref _pending);
        _queue.Writer.TryWrite(new WorkItem(child, PathUtil.Combine(parent.Path, childName)));
    }

    private string Intern(ReadOnlySpan<char> name)
    {
        if (_nameLookup.TryGetValue(name, out string? existing))
        {
            return existing;
        }

        string created = new(name);
        return _names.GetOrAdd(created, created);
    }

    private void RecordError(DirectoryNode node, int error)
    {
        if (error == ERROR_ACCESS_DENIED)
        {
            node.MarkReadError(DirectoryReadError.AccessDenied);
            Interlocked.Increment(ref _accessDenied);
        }
        else
        {
            node.MarkReadError(DirectoryReadError.Other);
            Interlocked.Increment(ref _otherErrors);
        }
    }

    /// <summary>A folder to read. The full path lives only while the folder waits in the queue.</summary>
    private readonly record struct WorkItem(DirectoryNode Node, string Path);
}
