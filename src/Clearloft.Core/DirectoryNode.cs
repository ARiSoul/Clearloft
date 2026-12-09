using System.Text;

namespace Clearloft.Core;

/// <summary>
/// A folder in the scan tree. Each node keeps only its own name; the full path is rebuilt
/// from the parent chain. Individual files are not stored: only the totals of the files
/// directly inside the folder. This keeps memory low on disks with millions of files.
/// </summary>
public sealed class DirectoryNode
{
    // A List while the scan adds children, then an exact-size array once the tree is aggregated:
    // one field instead of two, and no spare list capacity on hundreds of thousands of nodes.
    private object? _children;

    public DirectoryNode(string name, DirectoryNode? parent)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
        Parent = parent;
    }

    /// <summary>Folder name. For the scan root, this is the full root path.</summary>
    public string Name { get; }

    /// <summary>
    /// The parent folder. Only <see cref="TreeEditor"/> changes it, when it moves the children of a
    /// freshly read folder into the existing tree. A folder that left the tree keeps its old parent,
    /// but not its children.
    /// </summary>
    public DirectoryNode? Parent { get; internal set; }

    /// <summary>Subfolders. After <see cref="TreeAggregator.ComputeTotals"/>, sorted by space on disk, largest first.</summary>
    public IReadOnlyList<DirectoryNode> Children => _children switch
    {
        DirectoryNode[] array => array,
        List<DirectoryNode> list => list,
        _ => [],
    };

    /// <summary>Logical size of the files directly in this folder.</summary>
    public long OwnFileBytes { get; private set; }

    /// <summary>Space on disk of the files directly in this folder.</summary>
    public long OwnAllocatedBytes { get; private set; }

    public int OwnFileCount { get; private set; }

    /// <summary>Logical size of this folder and everything below it.</summary>
    public long TotalBytes { get; private set; }

    /// <summary>Space on disk of this folder and everything below it.</summary>
    public long TotalAllocatedBytes { get; private set; }

    public long TotalFileCount { get; private set; }

    /// <summary>Number of folders below this one (this folder not included).</summary>
    public long TotalDirectoryCount { get; private set; }

    public DirectoryReadError ReadError { get; private set; }

    /// <summary>
    /// Adds a subfolder. Not thread-safe: only the code that reads this folder may add children to it.
    /// </summary>
    public DirectoryNode AddChild(string name)
    {
        var child = new DirectoryNode(name, this);
        if (_children is not List<DirectoryNode> list)
        {
            list = _children is DirectoryNode[] frozen ? [.. frozen] : [];
            _children = list;
        }

        list.Add(child);
        return child;
    }

    public void SetOwnFiles(long bytes, long allocatedBytes, int fileCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        ArgumentOutOfRangeException.ThrowIfNegative(allocatedBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(fileCount);
        OwnFileBytes = bytes;
        OwnAllocatedBytes = allocatedBytes;
        OwnFileCount = fileCount;
    }

    public void MarkReadError(DirectoryReadError error) => ReadError = error;

    public string GetFullPath()
    {
        if (Parent is null)
        {
            return Name;
        }

        var names = new Stack<string>();
        for (DirectoryNode? node = this; node is not null; node = node.Parent)
        {
            names.Push(node.Name);
        }

        var builder = new StringBuilder(capacity: 128);
        foreach (string name in names)
        {
            if (builder.Length > 0 && builder[^1] != Path.DirectorySeparatorChar)
            {
                builder.Append(Path.DirectorySeparatorChar);
            }

            builder.Append(name);
        }

        return builder.ToString();
    }

    public override string ToString() => GetFullPath();

    internal void SetTotals(long bytes, long allocatedBytes, long fileCount, long directoryCount)
    {
        TotalBytes = bytes;
        TotalAllocatedBytes = allocatedBytes;
        TotalFileCount = fileCount;
        TotalDirectoryCount = directoryCount;
    }

    /// <summary>Sorts the children by space on disk and stores them as an exact-size array.</summary>
    internal void FreezeChildrenBySpaceOnDisk()
    {
        DirectoryNode[]? array = _children switch
        {
            List<DirectoryNode> list => list.ToArray(),
            DirectoryNode[] frozen => frozen,
            _ => null,
        };

        if (array is null)
        {
            return;
        }

        Array.Sort(array, CompareBySpaceOnDisk);
        _children = array;
    }

    /// <summary>Largest space on disk first, then by name.</summary>
    internal static int CompareBySpaceOnDisk(DirectoryNode a, DirectoryNode b)
    {
        int bySize = b.TotalAllocatedBytes.CompareTo(a.TotalAllocatedBytes);
        return bySize != 0 ? bySize : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
    }

    /// <summary>Stores an array that is already sorted. The caller passes a new array, never one that is in use.</summary>
    internal void ReplaceChildren(DirectoryNode[] sortedChildren) => _children = sortedChildren;

    /// <summary>Only for a folder that left the tree. The totals stay.</summary>
    internal void ClearChildren() => _children = null;
}

public enum DirectoryReadError
{
    None,
    AccessDenied,
    Other,
}
