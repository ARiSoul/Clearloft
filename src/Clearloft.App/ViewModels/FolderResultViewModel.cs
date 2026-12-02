using System.Globalization;
using Clearloft.Core;
using Clearloft.Core.Lists;

namespace Clearloft.App.ViewModels;

/// <summary>One folder found by the Folders search.</summary>
public sealed class FolderResultViewModel(FolderMatch match, string query)
{
    public FolderMatch Match => match;

    public DirectoryNode Node => match.Node;

    /// <summary>The raw folder name: the search matched this text.</summary>
    public string Name => match.Node.Name;

    public string ParentPath => match.ParentPath;

    /// <summary>The query, for the highlight of the name.</summary>
    public string MatchQuery => query;

    public string AllocatedText { get; } = ByteSize.Format(match.Node.TotalAllocatedBytes);

    public string SizeText { get; } = ByteSize.Format(match.Node.TotalBytes);

    public string FilesText { get; } = match.Node.TotalFileCount.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>The folder name: the list item's name for screen readers and UI Automation.</summary>
    public override string ToString() => Name;
}
