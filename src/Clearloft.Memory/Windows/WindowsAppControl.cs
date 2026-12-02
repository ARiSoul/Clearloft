using System.Runtime.InteropServices;
using Clearloft.Memory.Restart;
using static Clearloft.Memory.Windows.NativeMethods;

namespace Clearloft.Memory.Windows;

/// <summary>
/// Closes, ends and starts apps with Win32 calls. Each call on a process opens it with the fewest rights it needs and
/// checks its create time first, so a reused process id is never touched. Use it from one thread (the agent's window thread).
/// </summary>
public sealed unsafe class WindowsAppControl : IAppControl
{
    /// <summary>APPLICATION_USER_MODEL_ID_MAX_LENGTH, with the terminating null.</summary>
    private const int AppUserModelIdCapacity = 130;

    /// <inheritdoc />
    public int CloseWindows(ProcessKey key)
    {
        // Keep the handle open to the end: while it is open, Windows cannot give this process id to another process.
        using SafeKernelHandle? handle = Open(key, PROCESS_QUERY_LIMITED_INFORMATION);
        if (handle is null)
        {
            return 0;
        }

        var search = new WindowSearch((uint)key.Id);
        GCHandle state = GCHandle.Alloc(search);
        try
        {
            _ = EnumWindows(&OnWindow, GCHandle.ToIntPtr(state));
        }
        finally
        {
            state.Free();
        }

        int posted = 0;
        foreach (nint window in search.Windows)
        {
            if (PostMessage(window, WM_CLOSE, 0, 0))
            {
                posted++;
            }
        }

        return posted;
    }

    /// <inheritdoc />
    public bool IsRunning(ProcessKey key)
    {
        if (key.Id <= 0)
        {
            return false;
        }

        using SafeKernelHandle handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, inheritHandle: false, (uint)key.Id);
        if (handle.IsInvalid)
        {
            // No such process id any more. Any other failure (for example access denied) counts as running, so the
            // restarter never starts a second copy next to one it cannot see.
            return Marshal.GetLastPInvokeError() != ERROR_INVALID_PARAMETER;
        }

        if (!GetProcessTimes(handle, out long created, out long exited, out _, out _))
        {
            return true;
        }

        return created == key.CreateTime && exited == 0;
    }

    /// <inheritdoc />
    public bool End(ProcessKey key)
    {
        using SafeKernelHandle? handle = Open(key, PROCESS_TERMINATE | PROCESS_QUERY_LIMITED_INFORMATION);
        return handle is not null && TerminateProcess(handle, 1);
    }

    /// <inheritdoc />
    public string? PackagedAppId(ProcessKey key)
    {
        using SafeKernelHandle? handle = Open(key, PROCESS_QUERY_LIMITED_INFORMATION);
        if (handle is null)
        {
            return null;
        }

        char* buffer = stackalloc char[AppUserModelIdCapacity];
        uint length = AppUserModelIdCapacity;
        if (GetApplicationUserModelId(handle, ref length, buffer) != ERROR_SUCCESS || length <= 1)
        {
            // APPMODEL_ERROR_NO_APPLICATION: a desktop app. Any other error: no app id either.
            return null;
        }

        return new string(buffer, 0, (int)length - 1);
    }

    /// <inheritdoc />
    public string? LastStartError { get; private set; }

    /// <inheritdoc />
    public int? StartDesktop(string path)
    {
        LastStartError = null;
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
        {
            LastStartError = "The path is not a full path to an existing file: " + path;
            return null;
        }

        string folder = Path.GetDirectoryName(path) ?? "";

        // CreateProcessW may write to the command line, so it gets its own buffer. No arguments: only the quoted path.
        char[] commandLine = ("\"" + path + "\"\0").ToCharArray();
        var startup = new STARTUPINFOW { cb = (uint)sizeof(STARTUPINFOW) };
        PROCESS_INFORMATION process;
        fixed (char* application = path)
        fixed (char* command = commandLine)
        fixed (char* directory = folder)
        {
            if (!CreateProcess(application, command, 0, 0, false, NORMAL_PRIORITY_CLASS, 0, directory, &startup, &process))
            {
                LastStartError = $"CreateProcess failed: Win32 error {Marshal.GetLastPInvokeError()}, path {path}";
                return null;
            }
        }

        CloseHandle(process.hThread);
        CloseHandle(process.hProcess);
        return (int)process.dwProcessId;
    }

    /// <inheritdoc />
    public int? StartPackaged(string appUserModelId)
    {
        int? pid = ApplicationActivation.Activate(appUserModelId);
        LastStartError = pid is null ? $"{ApplicationActivation.LastError}, app id {appUserModelId}" : null;
        return pid;
    }

    /// <summary>Opens the process and checks its create time; null when it cannot be opened, has exited or is another process.</summary>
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

    [UnmanagedCallersOnly]
    private static int OnWindow(nint window, nint lParam)
    {
        var search = (WindowSearch)GCHandle.FromIntPtr(lParam).Target!;
        if (IsWindowVisible(window) && GetWindow(window, GW_OWNER) == 0
            && GetWindowThreadProcessId(window, out uint processId) != 0 && processId == search.ProcessId)
        {
            search.Windows.Add(window);
        }

        return 1; // Continue the enumeration.
    }

    /// <summary>The process whose windows <see cref="OnWindow"/> collects, and the windows found.</summary>
    private sealed class WindowSearch(uint processId)
    {
        public uint ProcessId { get; } = processId;

        public List<nint> Windows { get; } = [];
    }
}
