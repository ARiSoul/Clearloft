using System.Globalization;
using Clearloft.Core;
using Clearloft.Core.Lists;
using Clearloft.Scanning;

namespace Clearloft.Tests;

public sealed class FolderSearchTests
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-US");

    private static DirectoryNode Root() => new(@"C:\", parent: null);

    [Fact]
    public void It_finds_folders_at_any_depth_with_their_parent_path()
    {
        DirectoryNode root = Root();
        DirectoryNode users = root.AddChild("Users");
        DirectoryNode me = users.AddChild("me");
        DirectoryNode drive = me.AddChild("OneDrive");
        drive.SetOwnFiles(5, 5, 1);
        TreeAggregator.ComputeTotals(root);

        IReadOnlyList<FolderMatch> found = FolderSearch.Run(root, "drive", CancellationToken.None, Culture);

        FolderMatch match = Assert.Single(found);
        Assert.Same(drive, match.Node);
        Assert.Equal(me.GetFullPath(), match.ParentPath);
        Assert.Equal(new MatchRange(3, 5), match.Range);
    }

    [Fact]
    public void It_skips_the_root()
    {
        var root = new DirectoryNode(@"C:\Windows", parent: null);
        root.AddChild("system").SetOwnFiles(1, 1, 1);
        TreeAggregator.ComputeTotals(root);

        Assert.Empty(FolderSearch.Run(root, "windows", CancellationToken.None, Culture));
    }

    [Fact]
    public void It_keeps_the_500_largest_largest_first()
    {
        DirectoryNode root = Root();
        for (int i = 1; i <= 600; i++)
        {
            root.AddChild($"match{i}").SetOwnFiles(i, i, 1);
        }

        TreeAggregator.ComputeTotals(root);

        IReadOnlyList<FolderMatch> found = FolderSearch.Run(root, "match", CancellationToken.None, Culture);

        Assert.Equal(FolderSearch.MaxResults, found.Count);
        Assert.Equal("match600", found[0].Node.Name);
        Assert.Equal("match101", found[^1].Node.Name);
        Assert.Equal(found.OrderByDescending(m => m.Node.TotalAllocatedBytes).Select(m => m.Node), found.Select(m => m.Node));
    }

    [Fact]
    public void A_cancelled_search_throws()
    {
        DirectoryNode root = Root();
        for (int i = 0; i < 10_000; i++)
        {
            root.AddChild($"folder{i}");
        }

        TreeAggregator.ComputeTotals(root);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => FolderSearch.Run(root, "folder", cts.Token, Culture));
    }

    [Fact]
    public void It_matches_without_accents()
    {
        DirectoryNode root = Root();
        root.AddChild("M\u00FAsica").SetOwnFiles(1, 1, 1);
        TreeAggregator.ComputeTotals(root);

        IReadOnlyList<FolderMatch> found = FolderSearch.Run(root, "musica", CancellationToken.None, Culture);

        Assert.Single(found);
    }

    [Fact]
    public void A_short_query_finds_nothing()
    {
        DirectoryNode root = Root();
        root.AddChild("abc");
        TreeAggregator.ComputeTotals(root);

        Assert.Empty(FolderSearch.Run(root, "ab", CancellationToken.None, Culture));
    }
}
