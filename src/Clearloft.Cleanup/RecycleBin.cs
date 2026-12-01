using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Clearloft.Cleanup;

public sealed record RecycleBinInfo(long Bytes, long Items);

public interface IRecycleBin
{
    RecycleBinInfo GetInfo();

    /// <summary>Empties the Recycle Bin. Windows asks the user to confirm.</summary>
    Task EmptyAsync(nint ownerWindow);
}

[SupportedOSPlatform("windows")]
public sealed class ShellRecycleBin : IRecycleBin
{
    public RecycleBinInfo GetInfo() => ShellOperations.QueryRecycleBin();

    public Task EmptyAsync(nint ownerWindow) =>
        ShellOperations.RunOnStaThreadAsync(() => ShellOperations.EmptyRecycleBin(ownerWindow));
}

/// <summary>Thin wrappers over the Windows shell file APIs.</summary>
[SupportedOSPlatform("windows")]
internal static partial class ShellOperations
{
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOCONFIRMMKDIR = 0x0200;
    private const ushort FOF_NOERRORUI = 0x0400;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    /// <summary>
    /// Sends one file or folder to the Recycle Bin. No progress or error windows: a failure
    /// (file in use, access denied) returns a non-zero code instead of waiting for the user.
    /// Windows still asks before it deletes permanently an item too large for the Recycle Bin.
    /// </summary>
    /// <returns>Zero on success.</returns>
    public static int RecycleOne(string path, nint ownerWindow)
    {
        // pFrom is a list of paths ended by a double NUL.
        nint from = Marshal.StringToHGlobalUni(path + "\0\0");
        try
        {
            var operation = new SHFILEOPSTRUCTW
            {
                hwnd = ownerWindow,
                wFunc = FO_DELETE,
                pFrom = from,
                fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOCONFIRMMKDIR |
                                  FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING),
            };

            int result = SHFileOperationW(ref operation);
            return result == 0 && operation.fAnyOperationsAborted != 0 ? -1 : result;
        }
        finally
        {
            Marshal.FreeHGlobal(from);
        }
    }

    public static RecycleBinInfo QueryRecycleBin()
    {
        var info = new SHQUERYRBINFO { cbSize = (uint)Marshal.SizeOf<SHQUERYRBINFO>() };
        int hr = SHQueryRecycleBinW(null, ref info);
        return hr == 0 ? new RecycleBinInfo(info.i64Size, info.i64NumItems) : new RecycleBinInfo(0, 0);
    }

    public static int EmptyRecycleBin(nint ownerWindow) => SHEmptyRecycleBinW(ownerWindow, null, 0);

    /// <summary>Shell operations can show UI and expect a single-threaded apartment.</summary>
    public static Task<T> RunOnStaThreadAsync<T>(Func<T> work)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.SetResult(work());
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "Clearloft shell operation",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHFILEOPSTRUCTW
    {
        public nint hwnd;
        public uint wFunc;
        public nint pFrom;
        public nint pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public nint hNameMappings;
        public nint lpszProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public uint cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHFileOperationW(ref SHFILEOPSTRUCTW operation);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHQueryRecycleBinW(string? rootPath, ref SHQUERYRBINFO info);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHEmptyRecycleBinW(nint hwnd, string? rootPath, uint flags);
}
