using Clearloft.Core;

namespace Clearloft.Tests;

public sealed class TreeChangeTests
{
    // C:\ > a (> x > deep, y), b
    private static DirectoryNode Tree()
    {
        var root = new DirectoryNode(@"C:\", parent: null);
        Fill(root.AddChild("a"));
        root.AddChild("b").SetOwnFiles(5, 5, 1);
        TreeAggregator.ComputeTotals(root);
        return root;
    }

    private static void Fill(DirectoryNode a)
    {
        a.AddChild("x").AddChild("deep").SetOwnFiles(7, 7, 1);
        a.AddChild("y").SetOwnFiles(1, 1, 1);
    }

    private static DirectoryNode Fresh(Action<DirectoryNode> content)
    {
        var fresh = new DirectoryNode(@"C:\a", parent: null);
        content(fresh);
        TreeAggregator.ComputeTotals(fresh);
        return fresh;
    }

    private static DirectoryNode Find(DirectoryNode root, string path) => TreePath.Find(root, path)!;

    [Fact]
    public void Folders_below_the_change_are_found_by_name_and_the_others_stay()
    {
        DirectoryNode root = Tree();
        DirectoryNode a = Find(root, @"C:\a");
        DirectoryNode b = Find(root, @"C:\b");
        DirectoryNode deep = Find(root, @"C:\a\x\deep");
        DirectoryNode y = Find(root, @"C:\a\y");
        TreeEditor.Replace(a, Fresh(static f =>
        {
            f.AddChild("x").AddChild("deep");
            f.AddChild("Y");
        }));

        var change = new TreeChange(a, isRemoved: false);

        Assert.Same(root, change.Locate(root));
        Assert.Same(b, change.Locate(b));
        Assert.Same(a, change.Locate(a));
        Assert.NotSame(deep, change.Locate(deep));
        Assert.Same(Find(root, @"C:\a\x\deep"), change.Locate(deep));
        Assert.Null(change.Locate(y)); // "Y" is another name.
        Assert.Null(change.Locate(y)); // The same answer again.
        Assert.True(change.IsIn(root));
        Assert.True(change.IsIn(a));
        Assert.False(change.IsIn(b));
    }

    [Fact]
    public void After_a_removal_the_whole_branch_is_gone()
    {
        DirectoryNode root = Tree();
        DirectoryNode a = Find(root, @"C:\a");
        DirectoryNode b = Find(root, @"C:\b");
        DirectoryNode deep = Find(root, @"C:\a\x\deep");
        TreeEditor.Remove(a);

        var change = new TreeChange(a, isRemoved: true);

        Assert.Null(change.Locate(deep));
        Assert.Null(change.Locate(a));
        Assert.Same(b, change.Locate(b));
        Assert.True(change.IsIn(root));
        Assert.False(change.IsIn(b));
    }

    [Fact]
    public void The_same_content_is_the_same()
    {
        Assert.True(TreeEditor.HasSameContent(Find(Tree(), @"C:\a"), Fresh(Fill)));
    }

    [Fact]
    public void Any_difference_is_found()
    {
        DirectoryNode a = Find(Tree(), @"C:\a");
        Action<DirectoryNode>[] differences =
        [
            static f =>
            {
                Fill(f);
                f.SetOwnFiles(0, 0, 1);
            },
            static f =>
            {
                Fill(f);
                f.AddChild("empty");
            },
            static f =>
            {
                f.AddChild("x").AddChild("renamed").SetOwnFiles(7, 7, 1);
                f.AddChild("y").SetOwnFiles(1, 1, 1);
            },
            static f =>
            {
                Fill(f);
                f.Children.Single(static n => n.Name == "y").MarkReadError(DirectoryReadError.AccessDenied);
            },

            // The files moved one level up: every total of "x" is the same.
            static f =>
            {
                DirectoryNode x = f.AddChild("x");
                x.SetOwnFiles(7, 7, 1);
                x.AddChild("deep");
                f.AddChild("y").SetOwnFiles(1, 1, 1);
            },
        ];

        Assert.All(differences, d => Assert.False(TreeEditor.HasSameContent(a, Fresh(d))));
    }
}
