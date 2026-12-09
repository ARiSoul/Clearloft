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
public sealed partial class TreeRowViewModel : ObservableObject, IItemRow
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
        IsFilesRow = isFilesRow;
        Depth = depth;
        _toggle = toggle;

        AllocatedBytes = isFilesRow ? owner.OwnAllocatedBytes : owner.TotalAllocatedBytes;
        Bytes = isFilesRow ? owner.OwnFileBytes : owner.TotalBytes;
        FileCount = isFilesRow ? owner.OwnFileCount : owner.TotalFileCount;

        Name = isFilesRow
            ? Loc.Files(owner.OwnFileCount)
            : owner.ReadError switch
            {
                DirectoryReadError.AccessDenied => Loc.Format("Row_AccessDenied", owner.Name),
                DirectoryReadError.Other => Loc.Format("Row_ReadError", owner.Name),
                _ => owner.Name,
            };

        PercentOfParent = parentAllocatedBytes <= 0 ? 0 : 100.0 * AllocatedBytes / parentAllocatedBytes;
        PercentText = string.Format(CultureInfo.CurrentCulture, "{0:0.0} %", PercentOfParent);
        AllocatedText = ByteSize.Format(AllocatedBytes);
        SizeText = ByteSize.Format(Bytes);
        FilesText = FileCount.ToString("N0", CultureInfo.CurrentCulture);
        CanExpand = !isFilesRow && owner.Children.Count > 0;
        IconGlyph = isFilesRow ? FilesGlyph : FolderGlyph;

        // A files row stands for the files of its folder: it can show the folder, not refresh or remove it.
        Item = new ItemReference(owner.GetFullPath(), AllocatedBytes);
        CanRemove = !isFilesRow && actions.CanRemove(Item.Path);
    }

    /// <summary>The folder this row stands for, for the actions menu.</summary>
    public ItemReference Item { get; }

    public bool CanRemove { get; }

    public bool CanRefresh => !IsFilesRow;

    /// <summary>
    /// The folder of this row. For a files row, the folder that holds those files. Null after <see cref="Release"/>.
    /// </summary>
    public DirectoryNode? Node { get; private set; }

    public bool IsFilesRow { get; }

    public int Depth { get; }

    public long AllocatedBytes { get; }

    /// <summary>The logical size of the row, for sorting.</summary>
    public long Bytes { get; }

    /// <summary>The number of files of the row, for sorting.</summary>
    public long FileCount { get; }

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

    /// <summary>The row for a <see cref="FolderRowSpec"/>. The share of a row is of the folder above it.</summary>
    public static TreeRowViewModel For(FolderRowSpec spec, Action<TreeRowViewModel> toggle, ItemActionsViewModel actions) =>
        spec.IsFilesRow
            ? ForFiles(spec.Node, spec.Depth, toggle, actions)
            : ForFolder(spec.Node, spec.Depth, spec.Node.Parent?.TotalAllocatedBytes ?? 0, toggle, actions);

    /// <summary>
    /// Call it when the row leaves the list. A list container can keep its last row for a long time, and the folder
    /// would keep the whole tree of its scan in memory. The texts stay.
    /// </summary>
    public void Release() => Node = null;

    [RelayCommand]
    private void Toggle() => _toggle(this);
}
