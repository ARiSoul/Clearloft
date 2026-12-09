using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Clearloft.Core;
using Clearloft.Localization;

namespace Clearloft.App.ViewModels;

/// <summary>
/// One row of the flattened folder tree. The tree is shown as a flat, virtualized list with
/// indentation, because a TreeView becomes slow with many thousands of nodes. This type has no UI dependency: the tests
/// compile it directly.
/// </summary>
public sealed partial class TreeRowViewModel : ObservableObject, IItemRow
{
    private const string FolderGlyph = "";
    private const string FilesGlyph = "";
    private const string ChevronRightGlyph = "";
    private const string ChevronDownGlyph = "";

    private readonly Action<TreeRowViewModel> _toggle;

    /// <summary>The read error that <see cref="Name"/> shows, or null before the first update.</summary>
    private DirectoryReadError? _readError;

    private TreeRowViewModel(FolderRowSpec spec, Action<TreeRowViewModel> toggle, Func<string, bool> canRemove)
    {
        IsFilesRow = spec.IsFilesRow;
        Depth = spec.Depth;
        _toggle = toggle;
        IconGlyph = IsFilesRow ? FilesGlyph : FolderGlyph;
        Name = string.Empty;
        PercentText = string.Empty;
        AllocatedText = string.Empty;
        SizeText = string.Empty;
        FilesText = string.Empty;

        // A files row stands for the files of its folder: it can show the folder, not refresh or remove it.
        Item = new ItemReference(spec.Node.GetFullPath(), 0);
        CanRemove = !IsFilesRow && canRemove(Item.Path);
        Update(spec.Node);
    }

    /// <summary>The folder this row stands for, for the actions menu.</summary>
    public ItemReference Item { get; private set; }

    public bool CanRemove { get; }

    public bool CanRefresh => !IsFilesRow;

    /// <summary>
    /// The folder of this row. For a files row, the folder that holds those files. Null after <see cref="Release"/>.
    /// </summary>
    public DirectoryNode? Node { get; private set; }

    public bool IsFilesRow { get; }

    public int Depth { get; }

    /// <summary>What the row stands for now, or null after <see cref="Release"/>.</summary>
    public FolderRowSpec? Spec => Node is { } node ? new FolderRowSpec(node, IsFilesRow, Depth) : null;

    // -1 until the first update, so the texts of an empty folder are made too.
    public long AllocatedBytes { get; private set; } = -1;

    public long Bytes { get; private set; } = -1;

    public long FileCount { get; private set; } = -1;

    [ObservableProperty]
    public partial string Name { get; private set; }

    /// <summary>The share of the space on disk of the folder above. It changes together with <see cref="PercentText"/>.</summary>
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

    [ObservableProperty]
    public partial bool CanExpand { get; private set; }

    public string IconGlyph { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChevronGlyph))]
    public partial bool IsExpanded { get; set; }

    public string ChevronGlyph => IsExpanded ? ChevronDownGlyph : ChevronRightGlyph;

    /// <summary>The row for a <see cref="FolderRowSpec"/>.</summary>
    /// <param name="canRemove">True for a path that the menu can offer to recycle and delete.</param>
    public static TreeRowViewModel For(FolderRowSpec spec, Action<TreeRowViewModel> toggle, Func<string, bool> canRemove) =>
        new(spec, toggle, canRemove);

    /// <summary>
    /// Shows the numbers of the folder now. <paramref name="node"/> has the path of this row, but can be a new object.
    /// Only a value that changed makes a new text and raises an event: a follow calls this for every row.
    /// </summary>
    public void Update(DirectoryNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        Node = node;

        long allocated = IsFilesRow ? node.OwnAllocatedBytes : node.TotalAllocatedBytes;
        if (allocated != AllocatedBytes)
        {
            AllocatedBytes = allocated;
            AllocatedText = ByteSize.Format(allocated);
            Item = Item with { AllocatedBytes = allocated };
        }

        long bytes = IsFilesRow ? node.OwnFileBytes : node.TotalBytes;
        if (bytes != Bytes)
        {
            Bytes = bytes;
            SizeText = ByteSize.Format(bytes);
        }

        long files = IsFilesRow ? node.OwnFileCount : node.TotalFileCount;
        if (files != FileCount)
        {
            FileCount = files;
            FilesText = files.ToString("N0", CultureInfo.CurrentCulture);
            if (IsFilesRow)
            {
                Name = Loc.Files(node.OwnFileCount);
            }
        }

        if (!IsFilesRow && node.ReadError != _readError)
        {
            _readError = node.ReadError;
            Name = node.ReadError switch
            {
                DirectoryReadError.AccessDenied => Loc.Format("Row_AccessDenied", node.Name),
                DirectoryReadError.Other => Loc.Format("Row_ReadError", node.Name),
                _ => node.Name,
            };
        }

        CanExpand = !IsFilesRow && node.Children.Count > 0;

        // The share of every row of a folder changes a little when one of them changes. The row shows it only when the
        // text changes too: the bar is too short for a smaller step.
        long parent = IsFilesRow ? node.TotalAllocatedBytes : node.Parent?.TotalAllocatedBytes ?? 0;
        double percent = parent <= 0 ? 0 : 100.0 * allocated / parent;
        if (percent != PercentOfParent || PercentText.Length == 0)
        {
            string text = string.Format(CultureInfo.CurrentCulture, "{0:0.0} %", percent);
            if (text != PercentText)
            {
                PercentText = text;
                PercentOfParent = percent;
            }
        }
    }

    /// <summary>
    /// Points the row at the object that its folder is now, or at nothing when the folder is gone. The texts stay until
    /// <see cref="Update"/>.
    /// </summary>
    public void MoveTo(DirectoryNode? node) => Node = node;

    /// <summary>
    /// Call it when the row leaves the list. A list container can keep its last row for a long time, and the folder
    /// would keep the whole tree of its scan in memory. The texts stay.
    /// </summary>
    public void Release() => Node = null;

    [RelayCommand]
    private void Toggle() => _toggle(this);
}
