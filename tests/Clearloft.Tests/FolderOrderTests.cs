using System.Globalization;
using Clearloft.Core;
using Clearloft.Core.Lists;
using Clearloft.Scanning;

namespace Clearloft.Tests;

public sealed class FolderOrderTests
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-US");

    private static DirectoryNode[] Nodes()
    {
        var root = new DirectoryNode(@"C:\", parent: null);
        DirectoryNode b = root.AddChild("banana");
        b.SetOwnFiles(100, 100, 1);
        DirectoryNode a = root.AddChild("Apple");
        a.SetOwnFiles(300, 300, 2);
        DirectoryNode c = root.AddChild("cherry");
        c.SetOwnFiles(200, 200, 30);
        TreeAggregator.ComputeTotals(root);
        return [b, a, c];
    }

    private static string[] Sorted(SortState sort)
    {
        DirectoryNode[] nodes = Nodes();
        Array.Sort(nodes, FolderOrder.For(sort, Culture));
        return [.. nodes.Select(n => n.Name)];
    }

    [Fact]
    public void On_disk_descending_is_the_default_order()
    {
        Assert.Equal(["Apple", "cherry", "banana"], Sorted(new SortState(FolderOrder.OnDisk, SortDirection.Descending)));
    }

    [Fact]
    public void Name_sorts_with_the_culture_ignoring_case()
    {
        Assert.Equal(["Apple", "banana", "cherry"], Sorted(new SortState(FolderOrder.Name, SortDirection.Ascending)));
        Assert.Equal(["cherry", "banana", "Apple"], Sorted(new SortState(FolderOrder.Name, SortDirection.Descending)));
    }

    [Fact]
    public void Files_and_size_sort_numerically()
    {
        Assert.Equal(["banana", "Apple", "cherry"], Sorted(new SortState(FolderOrder.Files, SortDirection.Ascending)));
        Assert.Equal(["banana", "cherry", "Apple"], Sorted(new SortState(FolderOrder.Size, SortDirection.Ascending)));
    }

    [Fact]
    public void Percent_sorts_as_on_disk()
    {
        Assert.Equal(
            Sorted(new SortState(FolderOrder.OnDisk, SortDirection.Ascending)),
            Sorted(new SortState(FolderOrder.Percent, SortDirection.Ascending)));
    }
}
