using System.Globalization;
using Clearloft.App.ViewModels;
using Clearloft.Core;
using Clearloft.Core.Lists;
using Clearloft.Scanning;

namespace Clearloft.Tests;

public sealed class FolderTreeLayoutTests
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-US");

    private static readonly SortState OnDiskDescending = new(FolderOrder.OnDisk, SortDirection.Descending);

    private static readonly SortState NameAscending = new(FolderOrder.Name, SortDirection.Ascending);

    private static readonly SortState FilesDescending = new(FolderOrder.Files, SortDirection.Descending);

    /// <summary>
    /// root: big (with own files, and sub "deep" > "deeper"), small, middle. The root has own files too.
    /// </summary>
    private static (DirectoryNode Root, DirectoryNode Big, DirectoryNode Deep, DirectoryNode Deeper) Tree()
    {
        var root = new DirectoryNode(@"C:\", parent: null);
        root.SetOwnFiles(5_000, 5_000, 1);
        DirectoryNode big = root.AddChild("big");
        big.SetOwnFiles(9_000, 9_000, 1);
        DirectoryNode deep = big.AddChild("deep");
        deep.SetOwnFiles(100, 100, 50);
        DirectoryNode deeper = deep.AddChild("deeper");
        deeper.SetOwnFiles(1, 1, 1);
        deeper.AddChild("deepest").SetOwnFiles(1, 1, 1);
        big.AddChild("alpha").SetOwnFiles(20, 20, 2);
        root.AddChild("small").SetOwnFiles(100, 100, 300);
        root.AddChild("middle").SetOwnFiles(1_000, 1_000, 3);
        TreeAggregator.ComputeTotals(root);
        return (root, big, deep, deeper);
    }

    private static string[] Names(IEnumerable<FolderRowSpec> rows) =>
        [.. rows.Select(r => $"{new string('.', r.Depth)}{(r.IsFilesRow ? $"[{r.Node.Name}]" : r.Node.Name)}")];

    [Fact]
    public void Children_sort_the_folders_and_put_the_files_row_last()
    {
        (DirectoryNode root, _, _, _) = Tree();

        List<FolderRowSpec> rows = FolderTreeLayout.Children(root, depth: 0, FolderOrder.For(OnDiskDescending, Culture));

        // The root's own files (5 000) are larger than "middle", and still come last.
        Assert.Equal(["big", "middle", "small", @"[C:\]"], Names(rows));
    }

    [Fact]
    public void Build_with_nothing_expanded_shows_the_first_level()
    {
        (DirectoryNode root, _, _, _) = Tree();

        List<FolderRowSpec> rows = FolderTreeLayout.Build(root, FolderOrder.For(NameAscending, Culture), new HashSet<DirectoryNode>(), TestContext.Current.CancellationToken);

        Assert.Equal(["big", "middle", "small", @"[C:\]"], Names(rows));
    }

    [Fact]
    public void Build_keeps_the_same_folders_open_in_every_sort()
    {
        (DirectoryNode root, DirectoryNode big, DirectoryNode deep, DirectoryNode deeper) = Tree();
        var expanded = new HashSet<DirectoryNode> { big, deep, deeper };

        Assert.Equal(
            ["big", ".deep", "..deeper", "...deepest", "...[deeper]", "..[deep]", ".alpha", ".[big]", "middle", "small", @"[C:\]"],
            Names(FolderTreeLayout.Build(root, FolderOrder.For(OnDiskDescending, Culture), expanded, TestContext.Current.CancellationToken)));

        Assert.Equal(
            ["big", ".alpha", ".deep", "..deeper", "...deepest", "...[deeper]", "..[deep]", ".[big]", "middle", "small", @"[C:\]"],
            Names(FolderTreeLayout.Build(root, FolderOrder.For(NameAscending, Culture), expanded, TestContext.Current.CancellationToken)));

        Assert.Equal(
            ["small", "big", ".deep", "..deeper", "...deepest", "...[deeper]", "..[deep]", ".alpha", ".[big]", "middle", @"[C:\]"],
            Names(FolderTreeLayout.Build(root, FolderOrder.For(FilesDescending, Culture), expanded, TestContext.Current.CancellationToken)));
    }

    [Fact]
    public void An_open_folder_under_a_closed_parent_stays_hidden()
    {
        (DirectoryNode root, _, DirectoryNode deep, _) = Tree();

        List<FolderRowSpec> rows = FolderTreeLayout.Build(
            root, FolderOrder.For(OnDiskDescending, Culture), new HashSet<DirectoryNode> { deep }, TestContext.Current.CancellationToken);

        Assert.Equal(["big", "middle", "small", @"[C:\]"], Names(rows));
    }

    [Fact]
    public void Build_stops_when_cancelled()
    {
        (DirectoryNode root, _, _, _) = Tree();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            FolderTreeLayout.Build(root, FolderOrder.For(OnDiskDescending, Culture), new HashSet<DirectoryNode>(), cts.Token));
    }
}
