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
