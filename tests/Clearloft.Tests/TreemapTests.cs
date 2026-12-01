using Clearloft.Core;
using Clearloft.Core.Treemap;

namespace Clearloft.Tests;

public sealed class SquarifyTests
{
    private const double Tolerance = 1e-6;

    [Fact]
    public void Areas_are_proportional_and_fill_the_bounds_without_overlap()
    {
        double[] weights = [6, 6, 4, 3, 2, 2, 1];
        var bounds = new LayoutRect(10, 20, 600, 400);

        LayoutRect[] rects = Squarify.Layout(weights, bounds);

        double total = weights.Sum();
        for (int i = 0; i < weights.Length; i++)
        {
            Assert.Equal(bounds.Area * weights[i] / total, rects[i].Area, 3);
            Assert.True(rects[i].X >= bounds.X - Tolerance && rects[i].Right <= bounds.Right + Tolerance);
            Assert.True(rects[i].Y >= bounds.Y - Tolerance && rects[i].Bottom <= bounds.Bottom + Tolerance);
        }

        Assert.Equal(bounds.Area, rects.Sum(r => r.Area), 3);
        for (int i = 0; i < rects.Length; i++)
        {
            for (int j = i + 1; j < rects.Length; j++)
            {
                Assert.False(Overlap(rects[i], rects[j]), $"Rectangles {i} and {j} overlap.");
            }
        }
    }

    [Fact]
    public void Keeps_rectangles_close_to_squares()
    {
        double[] weights = Enumerable.Range(1, 40).Select(i => 1000.0 / i).ToArray();

        LayoutRect[] rects = Squarify.Layout(weights, new LayoutRect(0, 0, 800, 500));

        double worst = rects.Max(r => Math.Max(r.Width / r.Height, r.Height / r.Width));
        Assert.True(worst < 4, $"The worst aspect ratio is {worst:0.0}.");
    }

    [Fact]
    public void Handles_empty_zero_and_single_inputs()
    {
        var bounds = new LayoutRect(0, 0, 100, 50);

        Assert.Empty(Squarify.Layout([], bounds));
        Assert.All(Squarify.Layout([0, 0], bounds), r => Assert.Equal(0, r.Area));
        Assert.Equal(bounds, Squarify.Layout([5], bounds)[0]);
        Assert.Throws<ArgumentOutOfRangeException>(() => Squarify.Layout([1, -1], bounds));
    }

    private static bool Overlap(LayoutRect a, LayoutRect b) =>
        a.X < b.Right - Tolerance && b.X < a.Right - Tolerance &&
        a.Y < b.Bottom - Tolerance && b.Y < a.Bottom - Tolerance;
}

public sealed class SizeScaleTests
{
    [Theory]
    [InlineData(1.0, 1.0)]
    [InlineData(0.01, 0.5)]
    [InlineData(0.0001, 0.0)]
    [InlineData(0.00001, 0.0)]
    [InlineData(0.0, 0.0)]
    [InlineData(2.0, 1.0)]
    [InlineData(double.NaN, 0.0)]
    public void Places_shares_on_a_logarithmic_scale(double share, double expected) =>
        Assert.Equal(expected, SizeScale.Position(share), 6);

    [Fact]
    public void Larger_shares_are_always_further_along()
    {
        double previous = -1;
        foreach (double share in new[] { 0.0002, 0.001, 0.005, 0.05, 0.2, 0.6 })
        {
            double position = SizeScale.Position(share);
            Assert.True(position > previous);
            previous = position;
        }

        Assert.Equal(0, SizeScale.Position(bytes: 10, totalBytes: 0));
    }
}

public sealed class TreemapBuilderTests
{
    [Fact]
    public void Lays_out_folders_and_file_blocks_nested_inside_their_parents()
    {
        DirectoryNode root = Tree();

        IReadOnlyList<TreemapItem> items = TreemapBuilder.Build(root, new LayoutRect(0, 0, 800, 600));

        TreemapItem users = items.Single(i => i.Node.Name == "Users" && !i.IsFiles);
        TreemapItem me = items.Single(i => i.Node.Name == "me" && !i.IsFiles);
        TreemapItem rootFiles = items.Single(i => i.IsFiles && ReferenceEquals(i.Node, root));

        Assert.Equal(0, users.Depth);
        Assert.Equal(1, me.Depth);
        Assert.Equal(users.Branch, me.Branch);
        Assert.True(Inside(me.Bounds, users.Bounds), "A child must be inside its parent.");
        Assert.True(items.ToList().IndexOf(users) < items.ToList().IndexOf(me), "Parents come before their children.");
        Assert.Equal(0, rootFiles.Depth);
        Assert.Equal(users.Bounds.Area * 100 / 700, items.Single(i => i.Node.Name == "Windows" && !i.IsFiles).Bounds.Area, 0);
    }

    [Fact]
    public void Skips_empty_folders_and_rectangles_too_small_to_see()
    {
        var root = new DirectoryNode(@"C:\", parent: null);
        root.AddChild("big").SetOwnFiles(1_000_000, 1_000_000, 1);
        root.AddChild("tiny").SetOwnFiles(1, 1, 1);
        root.AddChild("empty");
        TreemapAggregate(root);

        IReadOnlyList<TreemapItem> items = TreemapBuilder.Build(root, new LayoutRect(0, 0, 200, 100));

        Assert.Contains(items, i => i.Node.Name == "big");
        Assert.DoesNotContain(items, i => i.Node.Name is "tiny" or "empty");
    }

    [Fact]
    public void Stops_at_the_item_limit_with_the_shallow_levels_first()
    {
        DirectoryNode root = Tree();

        IReadOnlyList<TreemapItem> items = TreemapBuilder.Build(
            root,
            new LayoutRect(0, 0, 800, 600),
            new TreemapOptions { MaxItems = 3 });

        Assert.Equal(3, items.Count);
        Assert.All(items, i => Assert.Equal(0, i.Depth));
    }

    [Fact]
    public void Hit_test_finds_the_deepest_item()
    {
        DirectoryNode root = Tree();
        IReadOnlyList<TreemapItem> items = TreemapBuilder.Build(root, new LayoutRect(0, 0, 800, 600));
        TreemapItem me = items.Single(i => i.Node.Name == "me" && !i.IsFiles);

        TreemapItem? hit = TreemapBuilder.HitTest(items, me.Bounds.X + (me.Bounds.Width / 2), me.Bounds.Y + (me.Bounds.Height / 2));

        Assert.NotNull(hit);
        Assert.True(hit.Depth >= me.Depth);
        Assert.Null(TreemapBuilder.HitTest(items, -5, -5));
    }

    /// <summary>C:\ with Users (me: 500, other: 200) = 700, Windows = 100, and 50 of its own files.</summary>
    private static DirectoryNode Tree()
    {
        var root = new DirectoryNode(@"C:\", parent: null);
        root.SetOwnFiles(50, 50, 2);
        DirectoryNode users = root.AddChild("Users");
        users.AddChild("me").SetOwnFiles(500, 500, 10);
        users.AddChild("other").SetOwnFiles(200, 200, 4);
        root.AddChild("Windows").SetOwnFiles(100, 100, 3);
        TreemapAggregate(root);
        return root;
    }

    private static void TreemapAggregate(DirectoryNode root) => TreeAggregator.ComputeTotals(root);

    private static bool Inside(LayoutRect inner, LayoutRect outer) =>
        inner.X >= outer.X && inner.Y >= outer.Y && inner.Right <= outer.Right + 1e-6 && inner.Bottom <= outer.Bottom + 1e-6;
}
