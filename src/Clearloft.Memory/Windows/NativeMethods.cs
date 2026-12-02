using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Clearloft.Memory.Windows;

internal static partial class NativeMethods
{
    internal const int ERROR_INSUFFICIENT_BUFFER = 122;

    internal const int SystemProcessInformation = 5;
    internal const int STATUS_SUCCESS = 0;
    internal const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC000_0004);

    internal const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    internal const uint PROCESS_SET_QUOTA = 0x0100;
    internal const uint PROCESS_SET_INFORMATION = 0x0200;
    internal const int ProcessMemoryPriority = 0;
    internal const uint GW_OWNER = 4;
    internal const uint PROCESS_TERMINATE = 0x0001;
    internal const int ERROR_INVALID_PARAMETER = 87;
    internal const int ERROR_SUCCESS = 0;
    internal const int APPMODEL_ERROR_NO_APPLICATION = 15703;
    internal const uint WM_CLOSE = 0x0010;
    internal const uint NORMAL_PRIORITY_CLASS = 0x0000_0020;

    internal const uint PDH_FMT_DOUBLE = 0x0000_0200;
    internal const uint PDH_FMT_LARGE = 0x0000_0400;
    internal const uint PDH_CSTATUS_VALID_DATA = 0;
    internal const uint PDH_CSTATUS_NEW_DATA = 1;

    internal const uint COINIT_MULTITHREADED = 0x0;
    internal const uint CLSCTX_INPROC_SERVER = 0x1;
    internal const int S_OK = 0;
    internal const int S_FALSE = 1;
    internal const int RPC_E_CHANGED_MODE = unchecked((int)0x8001_0106);

    /// <summary>True on a thread where <see cref="EnsureCom"/> found COM ready.</summary>
    [ThreadStatic]
    private static bool t_comReady;

    /// <summary>A kernel handle that is closed with <c>CloseHandle</c>.</summary>
    internal sealed class SafeKernelHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeKernelHandle()
            : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PERFORMANCE_INFORMATION
    {
        public uint cb;
        public nuint CommitTotal;
        public nuint CommitLimit;
        public nuint CommitPeak;
        public nuint PhysicalTotal;
        public nuint PhysicalAvailable;
        public nuint SystemCache;
        public nuint KernelTotal;
        public nuint KernelPaged;
        public nuint KernelNonpaged;
        public nuint PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }


    [StructLayout(LayoutKind.Sequential)]
    internal struct UNICODE_STRING
    {
        /// <summary>The length in bytes, without a terminating null.</summary>
        public ushort Length;
        public ushort MaximumLength;
        public nint Buffer;
    }

    /// <summary>
    /// SYSTEM_PROCESS_INFORMATION from ntexapi.h (the layout that System.Diagnostics.Process reads), for 64-bit
    /// Windows (x64 and ARM64 share it). Thread entries follow each one; <see cref="NextEntryOffset"/> skips them.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SYSTEM_PROCESS_INFORMATION
    {
        public uint NextEntryOffset;
        public uint NumberOfThreads;
        public long WorkingSetPrivateSize;
        public uint HardFaultCount;
        public uint NumberOfThreadsHighWatermark;
        public ulong CycleTime;
        public long CreateTime;
        public long UserTime;
        public long KernelTime;
        public UNICODE_STRING ImageName;
        public int BasePriority;
        public nint UniqueProcessId;
        public nint InheritedFromUniqueProcessId;
        public uint HandleCount;
        public uint SessionId;
        public nuint UniqueProcessKey;
        public nuint PeakVirtualSize;
        public nuint VirtualSize;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;

        /// <summary>Private bytes (the name is historical: the value is in bytes, not pages).</summary>
        public nuint PrivatePageCount;
        public long ReadOperationCount;
        public long WriteOperationCount;
        public long OtherOperationCount;
        public long ReadTransferCount;
        public long WriteTransferCount;
        public long OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MEMORY_PRIORITY_INFORMATION
    {
        public uint MemoryPriority;
    }

    /// <summary>PDH_FMT_COUNTERVALUE: a status, then an 8-byte-aligned union of the value formats.</summary>
    [StructLayout(LayoutKind.Explicit)]
    internal struct PDH_FMT_COUNTERVALUE
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public long LargeValue;
        [FieldOffset(8)] public double DoubleValue;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool GlobalMemoryStatusEx(MEMORYSTATUSEX* buffer);

    [LibraryImport("kernel32.dll", EntryPoint = "K32GetPerformanceInfo", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool GetPerformanceInfo(PERFORMANCE_INFORMATION* information, uint cb);


    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial SafeKernelHandle OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint processId);


    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool QueryFullProcessImageName(
        SafeKernelHandle process,
        uint flags,
        char* exeName,
        ref uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetProcessTimes(
        SafeKernelHandle process,
        out long creationTime,
        out long exitTime,
        out long kernelTime,
        out long userTime);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool GetProcessInformation(
        SafeKernelHandle process,
        int informationClass,
        void* information,
        uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool SetProcessInformation(
        SafeKernelHandle process,
        int informationClass,
        void* information,
        uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetProcessWorkingSetSizeEx(
        SafeKernelHandle process,
        nuint minimum,
        nuint maximum,
        uint flags);

    /// <summary>Returns an NTSTATUS; <paramref name="returnLength"/> gets the size needed.</summary>
    [LibraryImport("ntdll.dll")]
    internal static unsafe partial int NtQuerySystemInformation(
        int systemInformationClass,
        void* systemInformation,
        uint systemInformationLength,
        uint* returnLength);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsWindowVisible(nint window);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial nint GetWindow(nint window, uint command);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint PdhOpenQuery(string? dataSource, nint userData, out nint query);

    [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint PdhAddEnglishCounter(nint query, string counterPath, nint userData, out nint counter);

    [LibraryImport("pdh.dll")]
    internal static partial uint PdhCollectQueryData(nint query);

    [LibraryImport("pdh.dll")]
    internal static partial uint PdhGetFormattedCounterValue(
        nint counter,
        uint format,
        out uint type,
        out PDH_FMT_COUNTERVALUE value);

    [LibraryImport("pdh.dll")]
    internal static partial uint PdhCloseQuery(nint query);

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct STARTUPINFOW
    {
        public uint cb;
        public char* lpReserved;
        public char* lpDesktop;
        public char* lpTitle;
        public uint dwX;
        public uint dwY;
        public uint dwXSize;
        public uint dwYSize;
        public uint dwXCountChars;
        public uint dwYCountChars;
        public uint dwFillAttribute;
        public uint dwFlags;
        public ushort wShowWindow;
        public ushort cbReserved2;
        public nint lpReserved2;
        public nint hStdInput;
        public nint hStdOutput;
        public nint hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PROCESS_INFORMATION
    {
        public nint hProcess;
        public nint hThread;
        public uint dwProcessId;
        public uint dwThreadId;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateProcessW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool CreateProcess(
        char* applicationName,
        char* commandLine,
        nint processAttributes,
        nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags,
        nint environment,
        char* currentDirectory,
        STARTUPINFOW* startupInfo,
        PROCESS_INFORMATION* processInformation);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool TerminateProcess(SafeKernelHandle process, uint exitCode);

    /// <summary>Returns a Win32 error code: 0 for a packaged process, APPMODEL_ERROR_NO_APPLICATION for a desktop app.</summary>
    [LibraryImport("kernel32.dll")]
    internal static unsafe partial int GetApplicationUserModelId(SafeKernelHandle process, ref uint length, char* applicationUserModelId);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("ole32.dll")]
    internal static partial int CoInitializeEx(nint reserved, uint coInit);

    [LibraryImport("ole32.dll")]
    internal static partial int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out nint instance);

    /// <summary>
    /// Joins the multithreaded apartment on this thread once. A thread that is already in an STA (the UI thread)
    /// works too. <paramref name="result"/> is the HRESULT of <c>CoInitializeEx</c>, or <c>S_OK</c> when already ready.
    /// </summary>
    internal static bool EnsureCom(out int result)
    {
        result = S_OK;
        if (t_comReady)
        {
            return true;
        }

        result = CoInitializeEx(0, COINIT_MULTITHREADED);
        t_comReady = result is S_OK or S_FALSE or RPC_E_CHANGED_MODE;
        return t_comReady;
    }
}
