using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Clearloft.Core;
using Clearloft.Localization;

namespace Clearloft.App.ViewModels;

/// <summary>
/// One row of the flattened folder tree. The tree is shown as a flat, virtualized list with
/// indentation, because a TreeView becomes slow with many thousands of nodes.
/// </summary>
public sealed partial class TreeRowViewModel : ObservableObject
{
    private const string FolderGlyph = "";
    private const string FilesGlyph = "";
    private const string ChevronRightGlyph = "";
    private const string ChevronDownGlyph = "";

    private readonly Action<TreeRowViewModel> _toggle;

    private TreeRowViewModel(
        DirectoryNode owner,
        bool isFilesRow,
        int depth,
        long parentAllocatedBytes,
        Action<TreeRowViewModel> toggle,
        ItemActionsViewModel actions)
    {
        Node = owner;
        Actions = actions;
        IsFilesRow = isFilesRow;
        Depth = depth;
        _toggle = toggle;

        AllocatedBytes = isFilesRow ? owner.OwnAllocatedBytes : owner.TotalAllocatedBytes;
        long bytes = isFilesRow ? owner.OwnFileBytes : owner.TotalBytes;
        long files = isFilesRow ? owner.OwnFileCount : owner.TotalFileCount;

        Name = isFilesRow
            ? Loc.Format("Row_Files", owner.OwnFileCount)
            : owner.ReadError switch
            {
                DirectoryReadError.AccessDenied => Loc.Format("Row_AccessDenied", owner.Name),
                DirectoryReadError.Other => Loc.Format("Row_ReadError", owner.Name),
                _ => owner.Name,
            };

        PercentOfParent = parentAllocatedBytes <= 0 ? 0 : 100.0 * AllocatedBytes / parentAllocatedBytes;
        PercentText = string.Format(CultureInfo.CurrentCulture, "{0:0.0} %", PercentOfParent);
        AllocatedText = ByteSize.Format(AllocatedBytes);
        SizeText = ByteSize.Format(bytes);
        FilesText = files.ToString("N0", CultureInfo.CurrentCulture);
        CanExpand = !isFilesRow && owner.Children.Count > 0;
        IconGlyph = isFilesRow ? FilesGlyph : FolderGlyph;

        // A files row stands for the files of its folder: it can show the folder, not remove it.
        Item = new ItemReference(owner.GetFullPath(), AllocatedBytes);
        CanRemove = !isFilesRow && actions.CanRemove(Item.Path);
    }

    public ItemActionsViewModel Actions { get; }

    /// <summary>The folder this row stands for, for the actions menu.</summary>
    public ItemReference Item { get; }

    public bool CanRemove { get; }

    /// <summary>The folder of this row. For a files row, the folder that holds those files.</summary>
    public DirectoryNode Node { get; }

    public bool IsFilesRow { get; }

    public int Depth { get; }

    public long AllocatedBytes { get; }

    public string Name { get; }

    public double PercentOfParent { get; }

    public string PercentText { get; }

    public string AllocatedText { get; }

    public string SizeText { get; }

    public string FilesText { get; }

    public bool CanExpand { get; }

    public string IconGlyph { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChevronGlyph))]
    public partial bool IsExpanded { get; set; }

    public string ChevronGlyph => IsExpanded ? ChevronDownGlyph : ChevronRightGlyph;

    public static TreeRowViewModel ForFolder(DirectoryNode node, int depth, long parentAllocatedBytes, Action<TreeRowViewModel> toggle, ItemActionsViewModel actions) =>
        new(node, isFilesRow: false, depth, parentAllocatedBytes, toggle, actions);

    public static TreeRowViewModel ForFiles(DirectoryNode owner, int depth, Action<TreeRowViewModel> toggle, ItemActionsViewModel actions) =>
        new(owner, isFilesRow: true, depth, owner.TotalAllocatedBytes, toggle, actions);

    [RelayCommand]
    private void Toggle() => _toggle(this);
}
