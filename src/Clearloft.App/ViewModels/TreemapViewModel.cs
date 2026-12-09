using System.Collections.ObjectModel;
using System.Globalization;
using Clearloft.Core;
using Clearloft.Core.Treemap;
using Clearloft.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Clearloft.App.ViewModels;

/// <summary>
/// One step of the path from the scanned folder to the folder the treemap shows. Only a name: the bar can keep an old
/// step for a long time, and a folder would keep the whole tree of its scan in memory.
/// </summary>
public sealed record TreemapCrumb(string Name)
{
    public override string ToString() => Name;
}

/// <summary>Which folder the treemap shows, the path to it, and what is under the pointer.</summary>
public sealed partial class TreemapViewModel : ObservableObject
{
    private DirectoryNode? _scanRoot;

    public TreemapViewModel()
    {
        HoverText = Loc.Get("Treemap_Empty");
    }

    /// <summary>Raised when the content of the shown folder changed: the map must draw it again now.</summary>
    public event Action? RedrawRequested;

    public ObservableCollection<TreemapCrumb> Path { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpCommand))]
    public partial DirectoryNode? Focus { get; set; }

    [ObservableProperty]
    public partial string HoverText { get; set; }

    /// <summary>Shows a new scan, or nothing (null) while a scan runs.</summary>
    public void SetRoot(DirectoryNode? root)
    {
        _scanRoot = root;
        Path.Clear();
        Focus = null;
        if (root is not null)
        {
            ZoomTo(root);
        }
        else
        {
            HoverText = Loc.Get("Treemap_Empty");
        }
    }

    /// <summary>Shows the new tree of a refresh: the same folder, or its nearest parent that still exists.</summary>
    public void ReplaceRoot(DirectoryNode root)
    {
        ArgumentNullException.ThrowIfNull(root);
        DirectoryNode? shown = Focus;
        _scanRoot = root;
        ZoomTo(shown is null ? root : TreePath.Nearest(root, shown));
    }

    /// <summary>
    /// Call it when a part of the tree changed in place. Draws the same folder again if the change is in it. When that
    /// folder left the tree, shows the one with its path, or the nearest parent that still exists.
    /// </summary>
    public void Update(TreeChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (_scanRoot is null || Focus is not { } shown)
        {
            return;
        }

        DirectoryNode current = TreePath.Nearest(_scanRoot, shown);
        if (!ReferenceEquals(current, shown))
        {
            ZoomTo(current);
        }
        else if (!change.IsIn(shown))
        {
            return;
        }

        // Also after a zoom, which alone draws a moment later: until then the map would show the old folders.
        RedrawRequested?.Invoke();
    }

    /// <summary>Shows the folder with this path, if it still exists. For a menu, which can stay open across a refresh.</summary>
    public void ZoomTo(string path)
    {
        if (_scanRoot is not null && TreePath.Find(_scanRoot, path) is { } node)
        {
            ZoomTo(node);
        }
    }

    public void ZoomTo(DirectoryNode node)
    {
        if (_scanRoot is null)
        {
            return;
        }

        var steps = new Stack<DirectoryNode>();
        for (DirectoryNode? current = node; current is not null; current = current.Parent)
        {
            steps.Push(current);
            if (ReferenceEquals(current, _scanRoot))
            {
                break;
            }
        }

        // The same path stays as it is: a follow comes here after each change, and the bar must keep its focus.
        List<TreemapCrumb> path =
            [.. steps.Select(step => new TreemapCrumb(ReferenceEquals(step, _scanRoot) ? step.GetFullPath() : step.Name))];
        if (!Path.SequenceEqual(path))
        {
            Path.Clear();
            foreach (TreemapCrumb step in path)
            {
                Path.Add(step);
            }
        }

        Focus = node;
        Hover(null);
    }

    public void NavigateTo(int index)
    {
        if (index < 0 || index >= Path.Count)
        {
            return;
        }

        // The last step is the shown folder, and each step before it is one parent up.
        DirectoryNode? node = Focus;
        for (int i = Path.Count - 1; i > index; i--)
        {
            node = node?.Parent;
        }

        if (node is not null)
        {
            ZoomTo(node);
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    private void Up()
    {
        if (Focus?.Parent is { } parent && !ReferenceEquals(Focus, _scanRoot))
        {
            ZoomTo(parent);
        }
    }

    private bool CanGoUp() => Focus is not null && !ReferenceEquals(Focus, _scanRoot);

    public void Hover(TreemapItem? item)
    {
        if (Focus is null)
        {
            HoverText = Loc.Get("Treemap_Empty");
            return;
        }

        if (item is null)
        {
            HoverText = Loc.Get("Treemap_Hint");
            return;
        }

        string name = item.IsFiles ? $"{item.Node.GetFullPath()} {Loc.Files(item.Node.OwnFileCount)}" : item.Node.GetFullPath();
        double percent = Focus.TotalAllocatedBytes <= 0 ? 0 : 100.0 * item.AllocatedBytes / Focus.TotalAllocatedBytes;
        HoverText = string.Format(CultureInfo.CurrentCulture, "{0} · {1} · {2:0.0} %", name, ByteSize.Format(item.AllocatedBytes), percent);
    }
}
