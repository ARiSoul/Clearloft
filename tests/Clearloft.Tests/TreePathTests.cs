using Clearloft.Core;

namespace Clearloft.Tests;

public sealed class TreePathTests
{
    private static DirectoryNode Child(DirectoryNode parent, string name) => parent.Children.Single(c => c.Name == name);

    [Fact]
    public void Find_walks_from_a_drive_root_and_from_a_folder_root()
    {
        var drive = new DirectoryNode(@"C:\", null);
        DirectoryNode photos = drive.AddChild("Photos").AddChild("2024");
        TreeAggregator.ComputeTotals(drive);
        Assert.Same(drive, TreePath.Find(drive, @"C:\"));
        Assert.Same(photos, TreePath.Find(drive, @"C:\Photos\2024"));
        Assert.Same(photos, TreePath.Find(drive, @"c:\photos\2024\"));

        var folder = new DirectoryNode(@"D:\Photos", null);
        DirectoryNode year = folder.AddChild("2024");
        TreeAggregator.ComputeTotals(folder);
        Assert.Same(folder, TreePath.Find(folder, @"D:\Photos"));
        Assert.Same(year, TreePath.Find(folder, @"D:\Photos\2024"));
    }

    [Fact]
    public void FindExact_does_not_ignore_case_below_the_root()
    {
        var root = new DirectoryNode(@"C:\Data", null);
        DirectoryNode lower = root.AddChild("foo");
        DirectoryNode sub = lower.AddChild("Sub");
        TreeAggregator.ComputeTotals(root);

        Assert.Same(lower, TreePath.Find(root, @"C:\Data\Foo"));
        Assert.Null(TreePath.FindExact(root, @"C:\Data\Foo"));
        Assert.Null(TreePath.FindExact(root, @"C:\Data\Foo\Sub"));
        Assert.Null(TreePath.FindExact(root, @"C:\Data\foo\sub"));
        Assert.Same(sub, TreePath.FindExact(root, @"C:\Data\foo\Sub"));
        Assert.Same(sub, TreePath.FindExact(root, @"c:\data\foo\Sub"));
        Assert.Same(root, TreePath.FindExact(root, root.GetFullPath()));
    }

    [Fact]
    public void Find_returns_null_outside_the_tree()
    {
        var folder = new DirectoryNode(@"C:\Photos", null);
        folder.AddChild("2024");
        TreeAggregator.ComputeTotals(folder);

        Assert.Null(TreePath.Find(folder, @"C:\PhotosOld"));
        Assert.Null(TreePath.Find(folder, @"C:\PhotosOld\2024"));
        Assert.Null(TreePath.Find(folder, @"C:\"));
        Assert.Null(TreePath.Find(folder, @"D:\Photos"));
        Assert.Null(TreePath.Find(folder, @"C:\Photos\2023"));
        Assert.Null(TreePath.Find(folder, @"C:\Photos\2024\deeper"));
    }

    [Fact]
    public void Locate_prefers_the_exact_case()
    {
        var root = new DirectoryNode(@"C:\", null);
        DirectoryNode upper = root.AddChild("Foo");
        DirectoryNode lower = root.AddChild("foo");
        TreeAggregator.ComputeTotals(root);

        Assert.Same(upper, TreePath.Locate(root, upper));
        Assert.Same(lower, TreePath.Locate(root, lower));
        Assert.Same(upper, TreePath.Find(root, @"C:\Foo"));
        Assert.Same(lower, TreePath.Find(root, @"C:\foo"));

        var only = new DirectoryNode(@"C:\", null);
        DirectoryNode bar = only.AddChild("bar");
        TreeAggregator.ComputeTotals(only);
        Assert.Same(bar, TreePath.Find(only, @"C:\BAR"));
    }

    [Fact]
    public void Locate_finds_a_folder_of_an_older_tree()
    {
        DirectoryNode oldRoot = Build();
        DirectoryNode newRoot = Build();

        DirectoryNode found = TreePath.Locate(newRoot, Child(Child(oldRoot, "a"), "a1"))!;

        Assert.NotSame(Child(Child(oldRoot, "a"), "a1"), found);
        Assert.Same(Child(Child(newRoot, "a"), "a1"), found);
    }

    [Fact]
    public void Nearest_goes_up_to_the_first_folder_that_exists()
    {
        DirectoryNode oldRoot = Build();
        DirectoryNode oldDeep = Child(Child(Child(oldRoot, "a"), "a1"), "deep");
        DirectoryNode newRoot = Build();
        DirectoryNode newA = Child(newRoot, "a");

        Assert.Same(Child(newA, "a1"), TreePath.Nearest(newRoot, Child(Child(oldRoot, "a"), "a1")));

        TreeEditor.Remove(Child(newA, "a1"));
        Assert.Same(newA, TreePath.Nearest(newRoot, oldDeep));

        TreeEditor.Remove(newA);
        Assert.Same(newRoot, TreePath.Nearest(newRoot, oldDeep));

        var elsewhere = new DirectoryNode(@"E:\", null);
        Assert.Same(newRoot, TreePath.Nearest(newRoot, elsewhere));
    }

    [Fact]
    public void LocateAll_drops_the_folders_that_are_gone()
    {
        DirectoryNode oldRoot = Build();
        DirectoryNode oldA = Child(oldRoot, "a");
        DirectoryNode oldA1 = Child(oldA, "a1");
        DirectoryNode oldB = Child(oldRoot, "b");
        DirectoryNode newRoot = Build();
        TreeEditor.Remove(Child(Child(newRoot, "a"), "a1"));

        HashSet<DirectoryNode> found = TreePath.LocateAll(newRoot, [oldRoot, oldA, oldA1, oldB]);

        Assert.Equal(3, found.Count);
        Assert.Contains(newRoot, found);
        Assert.Contains(Child(newRoot, "a"), found);
        Assert.Contains(Child(newRoot, "b"), found);
    }

    [Fact]
    public void LocateAll_handles_a_wide_tree()
    {
        var oldRoot = new DirectoryNode(@"C:\", null);
        var newRoot = new DirectoryNode(@"C:\", null);
        var olds = new List<DirectoryNode>();
        for (int i = 0; i < 20_000; i++)
        {
            olds.Add(oldRoot.AddChild("folder" + i));
            newRoot.AddChild("folder" + i);
        }

        TreeAggregator.ComputeTotals(oldRoot);
        TreeAggregator.ComputeTotals(newRoot);

        Assert.Equal(20_000, TreePath.LocateAll(newRoot, olds).Count);
    }

    // C:\ > a > a1 > deep; C:\ > b
    private static DirectoryNode Build()
    {
        var root = new DirectoryNode(@"C:\", null);
        DirectoryNode a = root.AddChild("a");
        a.AddChild("a1").AddChild("deep");
        root.AddChild("b");
        TreeAggregator.ComputeTotals(root);
        return root;
    }
}
