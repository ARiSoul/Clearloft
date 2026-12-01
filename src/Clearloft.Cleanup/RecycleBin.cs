using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Clearloft.Cleanup;

public sealed record RecycleBinInfo(long Bytes, long Items);

public sealed record RecycleOutcome(int ItemsRequested, bool Cancelled, int ErrorCode);

public interface IRecycleBin
{
    RecycleBinInfo GetInfo();

    /// <summary>
    /// Sends the folders (or their contents) of the findings to the Recycle Bin with the Windows shell.
    /// Windows shows its own progress and error dialogs, and warns before anything is deleted
    /// permanently (for example, when an item is too large for the Recycle Bin).
    /// </summary>
    Task<RecycleOutcome> RecycleAsync(IReadOnlyList<CleanupFinding> findings, nint ownerWindow);

    /// <summary>Empties the Recycle Bin. Windows asks the user to confirm.</summary>
    Task EmptyAsync(nint ownerWindow);
}

[SupportedOSPlatform("windows")]
public sealed partial class ShellRecycleBin : IRecycleBin
{
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOCONFIRMMKDIR = 0x0200;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;
    private const int ERROR_CANCELLED = 1223;

    public RecycleBinInfo GetInfo()
    {
        var info = new SHQUERYRBINFO { cbSize = (uint)Marshal.SizeOf<SHQUERYRBINFO>() };
        int hr = SHQueryRecycleBinW(null, ref info);
        return hr == 0 ? new RecycleBinInfo(info.i64Size, info.i64NumItems) : new RecycleBinInfo(0, 0);
    }

    public Task<RecycleOutcome> RecycleAsync(IReadOnlyList<CleanupFinding> findings, nint ownerWindow)
    {
        List<string> paths = ExpandToPaths(findings);
        if (paths.Count == 0)
        {
            return Task.FromResult(new RecycleOutcome(0, Cancelled: false, ErrorCode: 0));
        }

        return RunOnStaThread(() =>
        {
            // pFrom is a list of paths separated by NUL and ended by a double NUL.
            var builder = new StringBuilder();
            foreach (string path in paths)
            {
                builder.Append(path).Append('\0');
            }

            builder.Append('\0');
            nint from = Marshal.StringToHGlobalUni(builder.ToString());
            try
            {
                var operation = new SHFILEOPSTRUCTW
                {
                    hwnd = ownerWindow,
                    wFunc = FO_DELETE,
                    pFrom = from,
                    fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOCONFIRMMKDIR | FOF_WANTNUKEWARNING),
                };

                int result = SHFileOperationW(ref operation);
                bool cancelled = operation.fAnyOperationsAborted != 0 || result == ERROR_CANCELLED;
                return new RecycleOutcome(paths.Count, cancelled, result);
            }
            finally
            {
                Marshal.FreeHGlobal(from);
            }
        });
    }

    public Task EmptyAsync(nint ownerWindow) =>
        RunOnStaThread(() => SHEmptyRecycleBinW(ownerWindow, null, 0));

    internal static List<string> ExpandToPaths(IEnumerable<CleanupFinding> findings)
    {
        var kept = CleanupAnalyzer.RemoveNested(findings.Where(static f => f.Rule.CanRecycle).Select(static f => f.Node));
        var keptSet = new HashSet<Core.DirectoryNode>(kept, ReferenceEqualityComparer.Instance);
        var paths = new List<string>();

        foreach (CleanupFinding finding in findings)
        {
            if (!keptSet.Remove(finding.Node))
            {
                continue;
            }

            string folder = finding.FullPath;
            if (finding.Rule.Action == CleanupAction.RecycleFolder)
            {
                paths.Add(folder);
                continue;
            }

            try
            {
                paths.AddRange(Directory.EnumerateFileSystemEntries(folder));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The folder is gone or locked: nothing to send.
            }
        }

        return paths;
    }

    private static Task<T> RunOnStaThread<T>(Func<T> work)
    {
        // Shell file operations show UI and expect a single-threaded apartment.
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
