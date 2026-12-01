using System.Runtime.CompilerServices;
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

    /// <summary>The working set of "Memory Compression" from the last <see cref="ReadProcesses"/>, or null.</summary>
    private long? _compressedBytes;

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
    public unsafe ProcessReadResult ReadProcesses()
    {
        using SafeKernelHandle snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot.IsInvalid)
        {
            throw new InvalidOperationException($"CreateToolhelp32Snapshot failed with error {Marshal.GetLastPInvokeError()}.");
        }

        CollectWindowOwners();

        var processes = new List<ProcessMemory>(capacity: 512);
        int unreadable = 0;
        long? compressed = null;

        var entry = new PROCESSENTRY32W { dwSize = (uint)sizeof(PROCESSENTRY32W) };
        for (bool more = Process32First(snapshot, &entry); more; more = Process32Next(snapshot, &entry))
        {
            int id = (int)entry.th32ProcessID;
            if (id is IdleProcessId or SystemProcessId)
            {
                continue;
            }

            ProcessMemory? process = ReadProcess(ref entry, out bool exited);
            if (process is null)
            {
                if (!exited)
                {
                    unreadable++;
                }

                continue;
            }

            processes.Add(process);
            if (process.Name == MemoryCompressionName)
            {
                compressed = process.WorkingSetBytes;
            }
        }

        _compressedBytes = compressed;
        return new ProcessReadResult(processes, unreadable);
    }

    /// <summary>Closes the performance counter query.</summary>
    public void Dispose() => _pdh.Dispose();

    /// <summary>Reads one process. Returns null when it cannot be read; <paramref name="exited"/> tells if it is gone.</summary>
    private unsafe ProcessMemory? ReadProcess(ref PROCESSENTRY32W entry, out bool exited)
    {
        exited = false;
        uint id = entry.th32ProcessID;

        using SafeKernelHandle handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, inheritHandle: false, id);
        if (handle.IsInvalid)
        {
            // Access denied and any other failure count as unreadable; only a gone process is skipped.
            exited = Marshal.GetLastPInvokeError() == ERROR_INVALID_PARAMETER;
            return null;
        }

        var counters = new PROCESS_MEMORY_COUNTERS_EX { cb = (uint)sizeof(PROCESS_MEMORY_COUNTERS_EX) };
        if (!GetProcessMemoryInfo(handle, &counters, counters.cb))
        {
            return null;
        }

        TimeSpan cpuTime = GetProcessTimes(handle, out _, out _, out long kernelTime, out long userTime)
            ? TimeSpan.FromTicks(kernelTime + userTime)
            : TimeSpan.Zero;

        int sessionId = ProcessIdToSessionId(id, out uint session) ? (int)session : -1;

        var exeName = new ReadOnlySpan<char>(Unsafe.AsPointer(ref entry.szExeFile[0]), 260);
        int nameEnd = exeName.IndexOf('\0');
        string name = new(nameEnd < 0 ? exeName : exeName[..nameEnd]);

        return new ProcessMemory(
            Id: (int)id,
            ParentId: (int)entry.th32ParentProcessID,
            Name: name,
            ExecutablePath: ReadPath(handle),
            SessionId: sessionId,
            PrivateBytes: (long)counters.PrivateUsage,
            WorkingSetBytes: (long)counters.WorkingSetSize,
            CpuTime: cpuTime,
            HasVisibleWindow: _windowOwners.Contains((int)id));
    }

    private unsafe string? ReadPath(SafeKernelHandle handle)
    {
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
