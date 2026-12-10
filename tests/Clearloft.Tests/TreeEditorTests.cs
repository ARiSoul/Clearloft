using System.Runtime.CompilerServices;
using Clearloft.Core;
using Clearloft.Scanning;

namespace Clearloft.Tests;

public sealed class TreeEditorTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // C:\ > a (10) > a1 (100), a2 (50); C:\ > b (120)
    private static DirectoryNode BuildTree()
    {
        var root = new DirectoryNode(@"C:\", null);
        DirectoryNode a = root.AddChild("a");
        a.SetOwnFiles(10, 10, 1);
        a.AddChild("a1").SetOwnFiles(100, 100, 2);
        a.AddChild("a2").SetOwnFiles(50, 50, 3);
        root.AddChild("b").SetOwnFiles(120, 120, 4);
        TreeAggregator.ComputeTotals(root);
        return root;
    }

    private static DirectoryNode Child(DirectoryNode parent, string name) => parent.Children.Single(c => c.Name == name);

    [Fact]
    public void Replace_takes_the_new_content_and_corrects_every_ancestor()
    {
        DirectoryNode root = BuildTree();
        DirectoryNode a = Child(root, "a");
        Assert.Equal(["a", "b"], root.Children.Select(c => c.Name));

        var fresh = new DirectoryNode(@"C:\a", null);
        fresh.SetOwnFiles(5, 5, 7);
        fresh.AddChild("a2").SetOwnFiles(50, 50, 3);
        fresh.AddChild("a3").SetOwnFiles(1, 1, 1);
        TreeAggregator.ComputeTotals(fresh);

        TreeEditor.Replace(a, fresh);

        Assert.Equal(56, a.TotalAllocatedBytes);
        Assert.Equal(56, a.TotalBytes);
        Assert.Equal(176, root.TotalAllocatedBytes);
        Assert.Equal(176, root.TotalBytes);
        Assert.Equal(7 + 3 + 1, a.TotalFileCount);
        Assert.Equal(7 + 3 + 1 + 4, root.TotalFileCount);
        Assert.Equal(2, a.TotalDirectoryCount);
        Assert.Equal(1 + 2 + 1, root.TotalDirectoryCount);
        Assert.Equal(5, a.OwnAllocatedBytes);
        Assert.Equal(7, a.OwnFileCount);
        Assert.Equal("a", a.Name);
        Assert.Same(root, a.Parent);
        Assert.Same(a, Child(a, "a3").Parent);
        Assert.Same(a, Child(a, "a2").Parent);
        Assert.Equal(["b", "a"], root.Children.Select(c => c.Name));
        Assert.Equal(["a2", "a3"], a.Children.Select(c => c.Name));
    }

    [Fact]
    public void Replace_gives_the_ancestor_a_new_children_array()
    {
        DirectoryNode root = BuildTree();
        IReadOnlyList<DirectoryNode> before = root.Children;

        var fresh = new DirectoryNode(@"C:\a", null);
        fresh.SetOwnFiles(1, 1, 1);
        TreeAggregator.ComputeTotals(fresh);
        TreeEditor.Replace(Child(root, "a"), fresh);

        Assert.NotSame(before, root.Children);
        Assert.Equal(["a", "b"], before.Select(c => c.Name));
    }

    [Fact]
    public void Replace_of_the_root_keeps_the_root_object()
    {
        DirectoryNode root = BuildTree();
        var fresh = new DirectoryNode(@"C:\", null);
        fresh.SetOwnFiles(3, 3, 1);
        fresh.AddChild("z").SetOwnFiles(9, 9, 1);
        TreeAggregator.ComputeTotals(fresh);

        TreeEditor.Replace(root, fresh);

        Assert.Equal(@"C:\", root.Name);
        Assert.Null(root.Parent);
        Assert.Equal(12, root.TotalAllocatedBytes);
        Assert.Equal(1, root.TotalDirectoryCount);
        Assert.Same(root, Assert.Single(root.Children).Parent);
    }

    [Fact]
    public void Replace_clears_an_old_read_error()
    {
        DirectoryNode root = BuildTree();
        DirectoryNode a = Child(root, "a");
        a.MarkReadError(DirectoryReadError.AccessDenied);

        var fresh = new DirectoryNode(@"C:\a", null);
        TreeAggregator.ComputeTotals(fresh);
        TreeEditor.Replace(a, fresh);
        Assert.Equal(DirectoryReadError.None, a.ReadError);

        var denied = new DirectoryNode(@"C:\a", null);
        denied.MarkReadError(DirectoryReadError.Other);
        TreeAggregator.ComputeTotals(denied);
        TreeEditor.Replace(a, denied);
        Assert.Equal(DirectoryReadError.Other, a.ReadError);
    }

    [Fact]
    public void Remove_takes_the_folder_out_and_corrects_every_ancestor()
    {
        DirectoryNode root = BuildTree();
        DirectoryNode a = Child(root, "a");
        DirectoryNode a1 = Child(a, "a1");

        TreeEditor.Remove(a1);

        Assert.Equal(60, a.TotalAllocatedBytes);
        Assert.Equal(180, root.TotalAllocatedBytes);
        Assert.Equal(1, a.TotalDirectoryCount);
        Assert.Equal(3, root.TotalDirectoryCount);
        Assert.Equal(4, a.TotalFileCount);
        Assert.Equal(8, root.TotalFileCount);
        Assert.Equal(["a2"], a.Children.Select(c => c.Name));
        Assert.Equal(["b", "a"], root.Children.Select(c => c.Name));
    }

    [Fact]
    public void Remove_of_the_root_throws()
    {
        DirectoryNode root = BuildTree();
        Assert.Throws<InvalidOperationException>(() => TreeEditor.Remove(root));
    }

    [Fact]
    public void A_detached_folder_still_gives_its_path()
    {
        DirectoryNode root = BuildTree();
        DirectoryNode a = Child(root, "a");
        DirectoryNode a1 = Child(a, "a1");

        var fresh = new DirectoryNode(@"C:\a", null);
        TreeAggregator.ComputeTotals(fresh);
        TreeEditor.Replace(a, fresh);

        Assert.Equal(@"C:\a\a1", a1.GetFullPath());
    }

    [Fact]
    public async Task A_replaced_tree_equals_a_full_scan()
    {
        using var temp = new TempTree();
        temp.File("top.bin", 10);
        temp.File(@"a\one.bin", 5_000);
        temp.File(@"a\x\two.bin", 9_000);
        temp.File(@"a\y\three.bin", 1_000);
        temp.File(@"b\four.bin", 20_000);
        var scanner = new Win32DiskScanner();

        DirectoryNode root = (await scanner.ScanAsync(temp.Root, cancellationToken: Token)).Root;

        temp.File(@"a\x\new.bin", 30_000);
        temp.File(@"a\z\deep\five.bin", 2_000);
        Directory.Delete(Path.Combine(temp.Root, "a", "y"), recursive: true);
        File.Delete(Path.Combine(temp.Root, "a", "one.bin"));

        string changed = Path.Combine(temp.Root, "a");
        DirectoryNode partial = (await scanner.ScanAsync(changed, cancellationToken: Token)).Root;
        TreeEditor.Replace(TreePath.Find(root, changed)!, partial);

        DirectoryNode expected = (await scanner.ScanAsync(temp.Root, cancellationToken: Token)).Root;
        AssertSameTree(expected, root);
    }

    private static void AssertSameTree(DirectoryNode expected, DirectoryNode actual)
    {
        var pairs = new Stack<(DirectoryNode Expected, DirectoryNode Actual)>();
        pairs.Push((expected, actual));
        while (pairs.TryPop(out var pair))
        {
            Assert.Equal(pair.Expected.GetFullPath(), pair.Actual.GetFullPath());
            Assert.Equal(pair.Expected.OwnFileBytes, pair.Actual.OwnFileBytes);
            Assert.Equal(pair.Expected.OwnAllocatedBytes, pair.Actual.OwnAllocatedBytes);
            Assert.Equal(pair.Expected.OwnFileCount, pair.Actual.OwnFileCount);
            Assert.Equal(pair.Expected.TotalBytes, pair.Actual.TotalBytes);
            Assert.Equal(pair.Expected.TotalAllocatedBytes, pair.Actual.TotalAllocatedBytes);
            Assert.Equal(pair.Expected.TotalFileCount, pair.Actual.TotalFileCount);
            Assert.Equal(pair.Expected.TotalDirectoryCount, pair.Actual.TotalDirectoryCount);
            Assert.Equal(pair.Expected.ReadError, pair.Actual.ReadError);
            Assert.Equal(
                pair.Expected.Children.Select(c => c.Name).ToArray(),
                pair.Actual.Children.Select(c => c.Name).ToArray());
            for (int i = 0; i < pair.Expected.Children.Count; i++)
            {
                Assert.Same(pair.Actual, pair.Actual.Children[i].Parent);
                pairs.Push((pair.Expected.Children[i], pair.Actual.Children[i]));
            }
        }
    }

    private static FolderRead FreshRead(string path, long bytes)
    {
        var fresh = new DirectoryNode(path, null);
        fresh.SetOwnFiles(bytes, bytes, 1);
        TreeAggregator.ComputeTotals(fresh);
        return new FolderRead(FolderReadOutcome.Updated, fresh);
    }

    [Fact]
    public void Apply_updates_the_root()
    {
        DirectoryNode root = BuildTree();

        Assert.True(TreeEditor.Apply(root, FreshRead(@"C:\", 20)));

        Assert.Equal(20, root.TotalAllocatedBytes);
        Assert.Empty(root.Children);
    }

    [Fact]
    public void Apply_takes_a_removed_folder_out_but_keeps_the_root()
    {
        DirectoryNode root = BuildTree();
        var removed = new FolderRead(FolderReadOutcome.Removed, null);

        Assert.True(TreeEditor.Apply(Child(root, "a"), removed));
        Assert.Equal(120, root.TotalAllocatedBytes);

        Assert.False(TreeEditor.Apply(root, removed));
        Assert.Equal(120, root.TotalAllocatedBytes);
    }

    [Fact]
    public void Apply_keeps_the_numbers_of_an_unreadable_folder()
    {
        DirectoryNode root = BuildTree();

        Assert.False(TreeEditor.Apply(Child(root, "a"), new FolderRead(FolderReadOutcome.Unreadable, null)));

        Assert.Equal(280, root.TotalAllocatedBytes);
    }

    [Theory]
    [InlineData(FolderReadOutcome.Updated)]
    [InlineData(FolderReadOutcome.Removed)]
    public void A_held_folder_that_left_the_tree_does_not_keep_its_branch_alive(FolderReadOutcome outcome)
    {
        var root = new DirectoryNode(@"C:\", null);
        (DirectoryNode held, WeakReference[] others) = LeaveTree(root, outcome);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.All(others, static o => Assert.False(o.IsAlive));
        Assert.Equal(@"C:\a\b\held", held.GetFullPath());
        Assert.Equal(30, held.TotalAllocatedBytes);
        Assert.Equal(1, held.TotalDirectoryCount);
        GC.KeepAlive(root);
    }

    /// <summary>Not inlined, so no local of the test keeps the branch alive.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (DirectoryNode Held, WeakReference[] Others) LeaveTree(DirectoryNode root, FolderReadOutcome outcome)
    {
        DirectoryNode a = root.AddChild("a");
        DirectoryNode uncle = a.AddChild("uncle");
        DirectoryNode b = a.AddChild("b");
        DirectoryNode sibling = b.AddChild("sibling");
        DirectoryNode held = b.AddChild("held");
        DirectoryNode below = held.AddChild("below");
        below.SetOwnFiles(30, 30, 1);
        TreeAggregator.ComputeTotals(root);

        Assert.True(TreeEditor.Apply(
            a, outcome == FolderReadOutcome.Updated ? FreshRead(@"C:\a", 20) : new FolderRead(outcome, null)));
        return (held, [new WeakReference(uncle), new WeakReference(sibling), new WeakReference(below)]);
    }
}
