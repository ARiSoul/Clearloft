using System.Runtime.InteropServices;
using static Clearloft.Memory.Windows.NativeMethods;

namespace Clearloft.Memory.Windows;

/// <summary>
/// Reads system and process memory from Windows with direct API calls, so a background agent can call it often.
/// Not thread-safe: use one instance from one caller.
/// </summary>
public sealed class WindowsMemoryReader : IMemoryReader, IDisposable
{
    private const string MemoryCompressionName = "Memory Compression";
    private const int IdleProcessId = 0;
    private const int SystemProcessId = 4;
    private const int MaxPathChars = 32_768;

    private readonly PdhCounters _pdh = new();
    private readonly HashSet<int> _windowOwners = [];
    private char[] _pathBuffer = new char[1_024];

    /// <summary>Image names and paths of the live processes; a null path is one that could not be read. Keyed by id and start time, so a reused id misses.</summary>
    private Dictionary<(int Id, long CreateTime), ProcessText> _paths = [];

    /// <summary>The cache being built by the current read; swapped with <see cref="_paths"/> at its end, which drops the processes that are gone.</summary>
    private Dictionary<(int Id, long CreateTime), ProcessText> _nextPaths = [];

    /// <summary>The buffer for the NT process list, kept between calls and grown when too small.</summary>
    private byte[] _processBuffer = new byte[256 * 1024];

    /// <summary>The working set of "Memory Compression" from the last <see cref="ReadProcesses"/>, or null.</summary>
    private long? _compressedBytes;

    /// <summary>
    /// True (the default) to read the standby, modified and free lists and the hard faults through PDH. Setting it to
    /// false closes the PDH query, which releases its memory, and those values are null; setting it to true opens the
    /// query again, and the first hard-fault rate after that is null.
    /// </summary>
    public bool IncludeListCounters
    {
        get;
        set
        {
            field = value;
            if (value)
            {
                _pdh.Open();
            }
            else
            {
                _pdh.Close();
            }
        }
    } = true;

    /// <summary>The <c>OpenProcess</c> attempts made by the last <see cref="ReadProcesses"/>.</summary>
    internal int PathLookups { get; private set; }

    /// <summary>The image name strings created by the last <see cref="ReadProcesses"/> (the group ids are cached by <see cref="AppGrouper"/>).</summary>
    internal int NameAllocations { get; private set; }

    /// <inheritdoc />
    public unsafe SystemMemory ReadSystem()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)sizeof(MEMORYSTATUSEX) };
        if (!GlobalMemoryStatusEx(&status))
        {
            throw new InvalidOperationException($"GlobalMemoryStatusEx failed with error {Marshal.GetLastPInvokeError()}.");
        }

        var performance = new PERFORMANCE_INFORMATION { cb = (uint)sizeof(PERFORMANCE_INFORMATION) };
        if (!GetPerformanceInfo(&performance, performance.cb))
        {
            throw new InvalidOperationException($"GetPerformanceInfo failed with error {Marshal.GetLastPInvokeError()}.");
        }

        long pageSize = (long)performance.PageSize;
        _pdh.Collect();

        return new SystemMemory(
            TotalPhysicalBytes: (long)status.ullTotalPhys,
            AvailablePhysicalBytes: (long)status.ullAvailPhys,
            CommitChargeBytes: (long)performance.CommitTotal * pageSize,
            CommitLimitBytes: (long)performance.CommitLimit * pageSize,
            KernelPagedBytes: (long)performance.KernelPaged * pageSize,
            KernelNonPagedBytes: (long)performance.KernelNonpaged * pageSize,
            StandbyBytes: _pdh.StandbyBytes,
            ModifiedBytes: _pdh.ModifiedBytes,
            FreeBytes: _pdh.FreeBytes,
            CompressedBytes: _compressedBytes,
            HardFaultsPerSecond: _pdh.HardFaultsPerSecond);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The numbers come from the NT process list, which needs no access to each process, so services and
    /// other users' processes are read too and <see cref="ProcessReadResult.UnreadableProcesses"/> is 0.
    /// A process is opened only for its path, once per life of the process; when that fails, its
    /// <see cref="ProcessMemory.ExecutablePath"/> is null and the failure is cached too.
    /// </remarks>
    public unsafe ProcessReadResult ReadProcesses()
    {
        CollectWindowOwners();
        PathLookups = 0;
        NameAllocations = 0;
        _nextPaths.Clear();

        var processes = new List<ProcessMemory>(capacity: 512);
        long? compressed = null;

        int length = QueryProcessList();
        fixed (byte* buffer = _processBuffer)
        {
            int offset = 0;
            while (offset + sizeof(SYSTEM_PROCESS_INFORMATION) <= length)
            {
                var entry = (SYSTEM_PROCESS_INFORMATION*)(buffer + offset);
                ProcessMemory? process = ReadProcess(entry);
                if (process is not null)
                {
                    processes.Add(process);
                    if (process.Name.Length == MemoryCompressionName.Length && process.Name == MemoryCompressionName)
                    {
                        compressed = process.WorkingSetBytes;
                    }
                }

                if (entry->NextEntryOffset == 0)
                {
                    break;
                }

                offset += (int)entry->NextEntryOffset;
            }
        }

        (_paths, _nextPaths) = (_nextPaths, _paths);
        _compressedBytes = compressed;
        return new ProcessReadResult(processes, UnreadableProcesses: 0);
    }

    /// <summary>Closes the performance counter query.</summary>
    public void Dispose() => _pdh.Dispose();

    /// <summary>Fills <see cref="_processBuffer"/> with the NT process list and returns its length in bytes.</summary>
    private unsafe int QueryProcessList()
    {
        while (true)
        {
            uint needed = 0;
            int status;
            fixed (byte* buffer = _processBuffer)
            {
                status = NtQuerySystemInformation(SystemProcessInformation, buffer, (uint)_processBuffer.Length, &needed);
            }

            if (status == STATUS_INFO_LENGTH_MISMATCH)
            {
                // The list can grow before the next call; leave room for a few more processes.
                _processBuffer = new byte[Math.Max((int)needed + (int)needed / 4, _processBuffer.Length * 2)];
                continue;
            }

            if (status < STATUS_SUCCESS)
            {
                throw new InvalidOperationException($"NtQuerySystemInformation failed with status 0x{status:X8}.");
            }

            return (int)Math.Min(needed, (uint)_processBuffer.Length);
        }
    }

    /// <summary>Builds one process from its NT list entry; null for the idle and system processes.</summary>
    private unsafe ProcessMemory? ReadProcess(SYSTEM_PROCESS_INFORMATION* entry)
    {
        int id = (int)entry->UniqueProcessId;
        if (id is IdleProcessId or SystemProcessId)
        {
            return null;
        }

        var key = (id, (long)entry->CreateTime);
        if (!_paths.TryGetValue(key, out ProcessText text))
        {
            PathLookups++;
            string name = string.Empty;
            if (entry->ImageName.Length != 0)
            {
                name = new string((char*)entry->ImageName.Buffer, 0, entry->ImageName.Length / sizeof(char));
                NameAllocations++;
            }

            text = new ProcessText(name, ReadPath((uint)id));
        }

        _nextPaths[key] = text;

        return new ProcessMemory(
            Id: id,
            ParentId: (int)entry->InheritedFromUniqueProcessId,
            Name: text.Name,
            ExecutablePath: text.Path,
            SessionId: (int)entry->SessionId,
            PrivateBytes: (long)entry->PrivatePageCount,
            WorkingSetBytes: (long)entry->WorkingSetSize,
            CpuTime: TimeSpan.FromTicks(entry->KernelTime + entry->UserTime),
            HasVisibleWindow: _windowOwners.Contains(id),
            CreateTime: entry->CreateTime);
    }

    /// <summary>The strings of one process, kept while it lives so a read does not create them again.</summary>
    private readonly record struct ProcessText(string Name, string? Path);

    /// <summary>Reads the full path of a process, or null when it cannot be opened (access denied, exited).</summary>
    private unsafe string? ReadPath(uint processId)
    {
        using SafeKernelHandle handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, inheritHandle: false, processId);
        if (handle.IsInvalid)
        {
            return null;
        }

        while (true)
        {
            uint size = (uint)_pathBuffer.Length;
            bool ok;
            fixed (char* buffer = _pathBuffer)
            {
                ok = QueryFullProcessImageName(handle, 0, buffer, ref size);
            }

            if (ok)
            {
                return new string(_pathBuffer, 0, (int)size);
            }

            if (Marshal.GetLastPInvokeError() != ERROR_INSUFFICIENT_BUFFER || _pathBuffer.Length >= MaxPathChars)
            {
                return null;
            }

            _pathBuffer = new char[MaxPathChars];
        }
    }

    /// <summary>Fills <see cref="_windowOwners"/> with the ids of processes that own a visible, unowned top-level window.</summary>
    private unsafe void CollectWindowOwners()
    {
        _windowOwners.Clear();
        GCHandle owners = GCHandle.Alloc(_windowOwners);
        try
        {
            _ = EnumWindows(&OnWindow, GCHandle.ToIntPtr(owners));
        }
        finally
        {
            owners.Free();
        }
    }

    [UnmanagedCallersOnly]
    private static int OnWindow(nint window, nint lParam)
    {
        if (IsWindowVisible(window) && GetWindow(window, GW_OWNER) == 0)
        {
            _ = GetWindowThreadProcessId(window, out uint processId);
            var owners = (HashSet<int>)GCHandle.FromIntPtr(lParam).Target!;
            owners.Add((int)processId);
        }

        return 1; // Continue the enumeration.
    }
}
