using System.Globalization;
using Clearloft.Core;
using Clearloft.Scanning;

namespace Clearloft.Tests;

public sealed class TreeAggregatorTests
{
    [Fact]
    public void Sums_totals_from_the_leaves_up()
    {
        var root = new DirectoryNode(@"C:\", parent: null);
        root.SetOwnFiles(bytes: 1, allocatedBytes: 4, fileCount: 1);
        DirectoryNode a = root.AddChild("a");
        a.SetOwnFiles(10, 40, 2);
        DirectoryNode b = a.AddChild("b");
        b.SetOwnFiles(100, 400, 3);

        TreeAggregator.ComputeTotals(root);

        Assert.Equal(111, root.TotalBytes);
        Assert.Equal(444, root.TotalAllocatedBytes);
        Assert.Equal(6, root.TotalFileCount);
        Assert.Equal(2, root.TotalDirectoryCount);
        Assert.Equal(110, a.TotalBytes);
        Assert.Equal(1, a.TotalDirectoryCount);
    }

    [Fact]
    public void Handles_very_deep_trees_without_stack_overflow()
    {
        var root = new DirectoryNode(@"C:\", parent: null);
        DirectoryNode node = root;
        for (int i = 0; i < 100_000; i++)
        {
            node = node.AddChild("d");
        }

        node.SetOwnFiles(7, 8, 1);

        TreeAggregator.ComputeTotals(root);

        Assert.Equal(7, root.TotalBytes);
        Assert.Equal(100_000, root.TotalDirectoryCount);
    }

    [Fact]
    public void Children_can_still_be_added_after_the_totals_are_computed()
    {
        var root = new DirectoryNode(@"C:\", parent: null);
        root.AddChild("small").SetOwnFiles(1, 1, 1);
        TreeAggregator.ComputeTotals(root);

        root.AddChild("big").SetOwnFiles(100, 100, 1);
        TreeAggregator.ComputeTotals(root);

        Assert.Equal(["big", "small"], root.Children.Select(c => c.Name));
        Assert.Equal(101, root.TotalAllocatedBytes);
    }

    [Fact]
    public void Builds_full_paths_from_the_parent_chain()
    {
        var root = new DirectoryNode(@"C:\", parent: null);
        DirectoryNode users = root.AddChild("Users");
        DirectoryNode me = users.AddChild("me");

        Assert.Equal(@"C:\Users\me", me.GetFullPath());
        Assert.Equal(@"C:\", root.GetFullPath());
    }
}

public sealed class ByteSizeTests
{
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1.0 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(5L * 1024 * 1024 * 1024, "5.0 GB")]
    [InlineData(3L * 1024 * 1024 * 1024 * 1024, "3.0 TB")]
    public void Formats_with_1024_based_units(long bytes, string expected) =>
        Assert.Equal(expected, ByteSize.Format(bytes, CultureInfo.InvariantCulture));

    [Fact]
    public void Uses_the_culture_decimal_separator() =>
        Assert.Equal("1,5 KB", ByteSize.Format(1536, CultureInfo.GetCultureInfo("pt-PT")));
}

public sealed class PathUtilTests
{
    [Theory]
    [InlineData(@"C:\", @"\\?\C:\")]
    [InlineData(@"C:\Users", @"\\?\C:\Users")]
    [InlineData(@"\\server\share\x", @"\\?\UNC\server\share\x")]
    [InlineData(@"\\?\C:\x", @"\\?\C:\x")]
    public void Adds_the_long_path_prefix(string path, string expected) =>
        Assert.Equal(expected, PathUtil.ToLongPath(path));

    [Theory]
    [InlineData(@"C:\", "a", @"C:\a")]
    [InlineData(@"C:\x", "a", @"C:\x\a")]
    public void Combines_without_double_separators(string parent, string name, string expected) =>
        Assert.Equal(expected, PathUtil.Combine(parent, name));

    [Theory]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"C:\Users\", @"C:\Users")]
    public void Normalizes_roots(string path, string expected) =>
        Assert.Equal(expected, PathUtil.NormalizeRoot(path));
}
