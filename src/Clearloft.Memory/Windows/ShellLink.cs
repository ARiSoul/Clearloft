using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using static Clearloft.Memory.Windows.NativeMethods;

namespace Clearloft.Memory.Windows;

/// <summary>
/// Reads the target of a <c>.lnk</c> file with <c>IShellLinkW</c> and <c>IPersistFile</c>. The COM wrappers come from
/// the source generator, so it works in NativeAOT.
/// </summary>
internal static unsafe partial class ShellLink
{
    /// <summary>The longest path that <c>GetPath</c> can give, in characters.</summary>
    private const int PathCapacity = 32_768;

    /// <summary>The first buffer, on the stack: enough for almost every target (MAX_PATH is 260).</summary>
    private const int ShortPathCapacity = 520;

    /// <summary>STGM_READ.</summary>
    private const uint STGM_READ = 0x0;

    private static readonly Guid ClassId = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid ShellLinkId = new("000214F9-0000-0000-C000-000000000046");

    /// <summary>One set of COM wrappers for every shortcut: each wrapper is a unique instance, released at once.</summary>
    private static readonly StrategyBasedComWrappers Wrappers = new();

    /// <summary>The expanded target path of the shortcut, or null when it has none or cannot be read.</summary>
    public static string? Target(string linkPath)
    {
        try
        {
            return WithShellLink<string?>(
                link =>
                {
                    if (((IPersistFile)link).Load(linkPath, STGM_READ) < 0)
                    {
                        return null;
                    }

                    var path = ReadPath(link);
                    if (path is null)
                    {
                        return null;
                    }

                    path = Environment.ExpandEnvironmentVariables(path).Trim();
                    return path.Length == 0 ? null : path;
                },
                failed: null);
        }
        catch (Exception)
        {
            // Any failure (COM, a broken file) means no target.
            return null;
        }
    }

    /// <summary>
    /// The target as stored, from a stack buffer; a target that fills it (it may be cut) is read again into a buffer
    /// of <see cref="PathCapacity"/>. Null when the shortcut has no path.
    /// </summary>
    private static string? ReadPath(IShellLinkW link)
    {
        char* small = stackalloc char[ShortPathCapacity];
        if (link.GetPath(small, ShortPathCapacity, 0, 0) != S_OK)
        {
            return null;
        }

        var path = new string(small);
        if (path.Length < ShortPathCapacity - 1)
        {
            return path;
        }

        var buffer = new char[PathCapacity];
        fixed (char* text = buffer)
        {
            return link.GetPath(text, buffer.Length, 0, 0) == S_OK ? new string(text) : null;
        }
    }

    /// <summary>Saves a shortcut to <paramref name="targetPath"/>. Tests use it, on temp folders only.</summary>
    internal static bool TryCreate(string linkPath, string targetPath) =>
        WithShellLink(
            link => link.SetPath(targetPath) >= 0 && ((IPersistFile)link).Save(linkPath, remember: 1) >= 0,
            failed: false);

    private static T WithShellLink<T>(Func<IShellLinkW, T> use, T failed)
    {
        if (!EnsureCom(out _))
        {
            return failed;
        }

        int created = CoCreateInstance(ClassId, 0, CLSCTX_INPROC_SERVER, ShellLinkId, out nint pointer);
        if (created < 0 || pointer == 0)
        {
            return failed;
        }

        object? wrapper = null;
        try
        {
            wrapper = Wrappers.GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.UniqueInstance);
            return use((IShellLinkW)wrapper);
        }
        finally
        {
            // The wrapper holds its own reference: release ours, then the wrapper's at once.
            Marshal.Release(pointer);
            (wrapper as ComObject)?.FinalRelease();
        }
    }

    /// <summary>IShellLinkW from shobjidl_core.h, with its methods in vtable order.</summary>
    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    internal partial interface IShellLinkW
    {
        [PreserveSig]
        int GetPath(char* file, int capacity, nint findData, uint flags);

        [PreserveSig]
        int GetIDList(out nint idList);

        [PreserveSig]
        int SetIDList(nint idList);

        [PreserveSig]
        int GetDescription(char* name, int capacity);

        [PreserveSig]
        int SetDescription(string name);

        [PreserveSig]
        int GetWorkingDirectory(char* directory, int capacity);

        [PreserveSig]
        int SetWorkingDirectory(string directory);

        [PreserveSig]
        int GetArguments(char* arguments, int capacity);

        [PreserveSig]
        int SetArguments(string arguments);

        [PreserveSig]
        int GetHotkey(out ushort hotkey);

        [PreserveSig]
        int SetHotkey(ushort hotkey);

        [PreserveSig]
        int GetShowCmd(out int showCommand);

        [PreserveSig]
        int SetShowCmd(int showCommand);

        [PreserveSig]
        int GetIconLocation(char* iconPath, int capacity, out int iconIndex);

        [PreserveSig]
        int SetIconLocation(string iconPath, int iconIndex);

        [PreserveSig]
        int SetRelativePath(string relativePath, uint reserved);

        [PreserveSig]
        int Resolve(nint window, uint flags);

        [PreserveSig]
        int SetPath(string file);
    }

    /// <summary>IPersistFile from objidl.h (IPersist first), with its methods in vtable order.</summary>
    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("0000010B-0000-0000-C000-000000000046")]
    internal partial interface IPersistFile
    {
        [PreserveSig]
        int GetClassID(out Guid classId);

        [PreserveSig]
        int IsDirty();

        [PreserveSig]
        int Load(string fileName, uint mode);

        [PreserveSig]
        int Save(string? fileName, int remember);

        [PreserveSig]
        int SaveCompleted(string? fileName);

        [PreserveSig]
        int GetCurFile(out nint fileName);
    }
}
