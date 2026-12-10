using System.Runtime.CompilerServices;
using Clearloft.App.ViewModels;
using Clearloft.Core;
using Clearloft.Core.Lists;

namespace Clearloft.Tests;

public sealed class FolderResultViewModelTests
{
    [Fact]
    public void A_released_result_keeps_its_texts_but_not_the_tree()
    {
        (FolderResultViewModel result, WeakReference root) = ReleasedResult();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(root.IsAlive);
        Assert.Null(result.Node);
        Assert.Equal("Photos", result.Name);
        Assert.Equal("Photos", result.ToString());
        Assert.Equal(@"C:\Data", result.ParentPath);
        Assert.Equal("pho", result.MatchQuery);
        Assert.NotEmpty(result.AllocatedText);
        Assert.NotEmpty(result.PercentText);
    }

    [Fact]
    public void An_update_raises_events_only_for_the_numbers_that_changed()
    {
        static DirectoryNode Photos(long allocated)
        {
            var root = new DirectoryNode(@"C:\Data", parent: null);
            DirectoryNode photos = root.AddChild("Photos");
            photos.SetOwnFiles(5_000, allocated, 1);
            TreeAggregator.ComputeTotals(root);
            return photos;
        }

        var result = new FolderResultViewModel(new FolderMatch(Photos(4_096), @"C:\Data", new MatchRange(0, 3)), "pho");
        var events = new List<string?>();
        result.PropertyChanged += (_, e) => events.Add(e.PropertyName);

        result.Update(Photos(4_096));
        Assert.Empty(events);

        DirectoryNode now = Photos(8_192);
        result.Update(now);
        Assert.Equal([nameof(FolderResultViewModel.AllocatedText)], events);
        Assert.Same(now, result.Node);
    }

    /// <summary>Not inlined, so no local of the test keeps the tree alive.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (FolderResultViewModel Result, WeakReference Root) ReleasedResult()
    {
        var root = new DirectoryNode(@"C:\Data", parent: null);
        var result = new FolderResultViewModel(
            new FolderMatch(new DirectoryNode("Photos", root), @"C:\Data", new MatchRange(0, 3)), "pho");
        Assert.NotNull(result.Node);
        result.Release();
        return (result, new WeakReference(root));
    }
}
