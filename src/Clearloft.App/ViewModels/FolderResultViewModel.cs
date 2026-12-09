using System.Globalization;
using Clearloft.Core;
using Clearloft.Core.Lists;

namespace Clearloft.App.ViewModels;

/// <summary>One folder found by the Folders search. This type has no UI dependency: the tests compile it directly.</summary>
public sealed class FolderResultViewModel(FolderMatch match, string query)
{
    /// <summary>The folder, or null after <see cref="Release"/>.</summary>
    public DirectoryNode? Node { get; private set; } = match.Node;

    /// <summary>The raw folder name: the search matched this text.</summary>
    public string Name { get; } = match.Node.Name;

    public string ParentPath { get; } = match.ParentPath;

    /// <summary>The query, for the highlight of the name.</summary>
    public string MatchQuery => query;

    /// <summary>Share of the parent folder's space on disk, as in the tree.</summary>
    public double PercentOfParent { get; } = match.Node.Parent is { TotalAllocatedBytes: > 0 } parent
        ? 100.0 * match.Node.TotalAllocatedBytes / parent.TotalAllocatedBytes
        : 0;

    public string PercentText => string.Format(CultureInfo.CurrentCulture, "{0:0.0} %", PercentOfParent);

    public string AllocatedText { get; } = ByteSize.Format(match.Node.TotalAllocatedBytes);

    public string SizeText { get; } = ByteSize.Format(match.Node.TotalBytes);

    public string FilesText { get; } = match.Node.TotalFileCount.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>
    /// Call it when the result leaves the list. A list container can keep its last result for a long time, and the
    /// folder would keep the whole tree of its scan in memory. The texts stay.
    /// </summary>
    public void Release() => Node = null;

    /// <summary>The folder name: the list item's name for screen readers and UI Automation.</summary>
    public override string ToString() => Name;
}
