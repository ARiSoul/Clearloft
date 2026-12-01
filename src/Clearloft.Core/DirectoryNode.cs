using System.Text;

namespace Clearloft.Core;

/// <summary>
/// A folder in the scan tree. Each node keeps only its own name; the full path is rebuilt
/// from the parent chain. Individual files are not stored: only the totals of the files
/// directly inside the folder. This keeps memory low on disks with millions of files.
/// </summary>
public sealed class DirectoryNode
{
    private List<DirectoryNode>? _children;

    public DirectoryNode(string name, DirectoryNode? parent)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
        Parent = parent;
    }

    /// <summary>Folder name. For the scan root, this is the full root path.</summary>
    public string Name { get; }

    public DirectoryNode? Parent { get; }

    /// <summary>Subfolders. After <see cref="TreeAggregator.ComputeTotals"/>, sorted by space on disk, largest first.</summary>
    public IReadOnlyList<DirectoryNode> Children => (IReadOnlyList<DirectoryNode>?)_children ?? [];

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
        (_children ??= []).Add(child);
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

    internal void SortChildrenBySpaceOnDisk() =>
        _children?.Sort(static (a, b) =>
        {
            int bySize = b.TotalAllocatedBytes.CompareTo(a.TotalAllocatedBytes);
            return bySize != 0 ? bySize : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
        });
}

public enum DirectoryReadError
{
    None,
    AccessDenied,
    Other,
}
