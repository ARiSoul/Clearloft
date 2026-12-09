using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Clearloft.Scanning;

internal static partial class NativeMethods
{
    internal const uint FILE_LIST_DIRECTORY = 0x0001;
    internal const uint FILE_READ_ATTRIBUTES = 0x0080;
    internal const uint FILE_SHARE_READ_WRITE_DELETE = 0x0001 | 0x0002 | 0x0004;
    internal const uint OPEN_EXISTING = 3;
    internal const uint FILE_FLAG_BACKUP_SEMANTICS = 0x0200_0000;

    /// <summary>Opens a link itself, not the folder it points to.</summary>
    internal const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x0020_0000;

    internal const uint FILE_ATTRIBUTE_DIRECTORY = 0x0010;
    internal const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x0400;

    internal const int ERROR_ACCESS_DENIED = 5;
    internal const int ERROR_NO_MORE_FILES = 18;

    // FILE_INFO_BY_HANDLE_CLASS
    internal const int FileAttributeTagInfo = 9;
    internal const int FileFullDirectoryInfo = 14;
    internal const int FileFullDirectoryRestartInfo = 15;

    // FILE_FULL_DIR_INFO field offsets (bytes).
    internal const int OffsetNextEntry = 0;
    internal const int OffsetLastWriteTime = 24;
    internal const int OffsetEndOfFile = 40;
    internal const int OffsetAllocationSize = 48;
    internal const int OffsetFileAttributes = 56;
    internal const int OffsetFileNameLength = 60;
    internal const int OffsetEaSize = 64; // Holds the reparse tag when the entry is a reparse point.

    /// <summary>Reparse tags with this bit point to another name: junctions and symbolic links.</summary>
    internal const uint IO_REPARSE_TAG_NAME_SURROGATE = 0x2000_0000;
    internal const int OffsetFileName = 68;

    internal struct FILE_ATTRIBUTE_TAG_INFO
    {
        public uint FileAttributes;
        public uint ReparseTag;
    }

    /// <summary>
    /// True for a junction or a symbolic link. Other reparse points (OneDrive, deduplication...) are real folders.
    /// </summary>
    internal static bool IsNameSurrogate(uint attributes, uint reparseTag) =>
        (attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0 && (reparseTag & IO_REPARSE_TAG_NAME_SURROGATE) != 0;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial SafeFileHandle CreateFile(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        nint securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        nint templateFile);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool GetFileInformationByHandleEx(
        SafeFileHandle file,
        int fileInformationClass,
        void* fileInformation,
        uint bufferSize);
}
