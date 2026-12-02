using static Clearloft.Memory.Windows.NativeMethods;

namespace Clearloft.Memory.Windows;

/// <summary>Reads and changes processes with Win32 calls. Each call opens the process with the fewest rights it needs.</summary>
public sealed unsafe class WindowsProcessController : IProcessController
{
    /// <inheritdoc />
    public bool TryGetMemoryPriority(ProcessKey key, out int priority)
    {
        priority = 0;
        using SafeKernelHandle? handle = Open(key, PROCESS_QUERY_LIMITED_INFORMATION);
        if (handle is null)
        {
            return false;
        }

        MEMORY_PRIORITY_INFORMATION info = default;
        if (!GetProcessInformation(handle, ProcessMemoryPriority, &info, (uint)sizeof(MEMORY_PRIORITY_INFORMATION)))
        {
            return false;
        }

        priority = (int)info.MemoryPriority;
        return true;
    }

    /// <inheritdoc />
    public bool TrySetMemoryPriority(ProcessKey key, int priority)
    {
        using SafeKernelHandle? handle = Open(key, PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_INFORMATION);
        if (handle is null)
        {
            return false;
        }

        MEMORY_PRIORITY_INFORMATION info = new() { MemoryPriority = (uint)priority };
        return SetProcessInformation(handle, ProcessMemoryPriority, &info, (uint)sizeof(MEMORY_PRIORITY_INFORMATION));
    }

    /// <inheritdoc />
    public bool TryTrimWorkingSet(ProcessKey key)
    {
        using SafeKernelHandle? handle = Open(key, PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_QUOTA);
        return handle is not null && SetProcessWorkingSetSizeEx(handle, unchecked((nuint)(-1)), unchecked((nuint)(-1)), 0);
    }

    /// <summary>Opens the process and checks its create time; null when it cannot be opened or is another process.</summary>
    private static SafeKernelHandle? Open(ProcessKey key, uint access)
    {
        if (key.Id <= 0)
        {
            return null;
        }

        SafeKernelHandle handle = OpenProcess(access, inheritHandle: false, (uint)key.Id);
        if (!handle.IsInvalid && GetProcessTimes(handle, out long created, out long exited, out _, out _)
            && created == key.CreateTime
            && exited == 0)
        {
            return handle;
        }

        handle.Dispose();
        return null;
    }
}
