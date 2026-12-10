using System.Globalization;
using Clearloft.Core;
using Clearloft.Core.Lists;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Clearloft.App.ViewModels;

/// <summary>One folder found by the Folders search. This type has no UI dependency: the tests compile it directly.</summary>
public sealed partial class FolderResultViewModel : ObservableObject
{
    public FolderResultViewModel(FolderMatch match, string query)
    {
        ArgumentNullException.ThrowIfNull(match);
        Name = match.Node.Name;
        ParentPath = match.ParentPath;
        MatchQuery = query;
        PercentText = string.Empty;
        AllocatedText = string.Empty;
        SizeText = string.Empty;
        FilesText = string.Empty;
        Update(match.Node);
    }

    /// <summary>The folder, or null after <see cref="Release"/>.</summary>
    public DirectoryNode? Node { get; private set; }

    /// <summary>The raw folder name: the search matched this text.</summary>
    public string Name { get; }

    public string ParentPath { get; }

    /// <summary>The query, for the highlight of the name.</summary>
    public string MatchQuery { get; }

    /// <summary>Share of the parent folder's space on disk, as in the tree.</summary>
    [ObservableProperty]
    public partial double PercentOfParent { get; private set; }

    [ObservableProperty]
    public partial string PercentText { get; private set; }

    [ObservableProperty]
    public partial string AllocatedText { get; private set; }

    [ObservableProperty]
    public partial string SizeText { get; private set; }

    [ObservableProperty]
    public partial string FilesText { get; private set; }

    /// <summary>
    /// Shows the numbers of the folder now. <paramref name="node"/> has the same path, but can be a new object. Only a
    /// value that changed raises an event.
    /// </summary>
    public void Update(DirectoryNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        Node = node;
        PercentOfParent = node.Parent is { TotalAllocatedBytes: > 0 } parent
            ? 100.0 * node.TotalAllocatedBytes / parent.TotalAllocatedBytes
            : 0;
        PercentText = string.Format(CultureInfo.CurrentCulture, "{0:0.0} %", PercentOfParent);
        AllocatedText = ByteSize.Format(node.TotalAllocatedBytes);
        SizeText = ByteSize.Format(node.TotalBytes);
        FilesText = node.TotalFileCount.ToString("N0", CultureInfo.CurrentCulture);
    }

    /// <summary>
    /// Call it when the result leaves the list. A list container can keep its last result for a long time, and the
    /// folder would keep the whole tree of its scan in memory. The texts stay.
    /// </summary>
    public void Release() => Node = null;

    /// <summary>The folder name: the list item's name for screen readers and UI Automation.</summary>
    public override string ToString() => Name;
}
