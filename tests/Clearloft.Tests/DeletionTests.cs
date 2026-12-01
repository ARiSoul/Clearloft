using Clearloft.Cleanup;
using Clearloft.Core;

namespace Clearloft.Tests;

public sealed class PermanentDeleterTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Deletes_a_tree_including_read_only_files()
    {
        using var tree = new TempTree();
        tree.File(@"victim\a.bin", 1_000);
        string readOnly = tree.File(@"victim\deep\b.bin", 2_000);
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        var counters = new DeleteCounters();

        bool gone = PermanentDeleter.Delete(Path.Combine(tree.Root, "victim"), counters, Token);

        Assert.True(gone);
        Assert.False(Directory.Exists(Path.Combine(tree.Root, "victim")));
        Assert.Equal(2, counters.FilesDeleted);
        Assert.Equal(3_000, counters.BytesFreed);
        Assert.Equal(0, counters.FilesFailed);
    }

    [Fact]
    public void Removes_junctions_without_touching_their_target()
    {
        using var tree = new TempTree();
        string keep = tree.File(@"elsewhere\keep.bin", 500);
        tree.File(@"victim\a.bin", 100);
        tree.Junction(@"victim\link", "elsewhere");
        var counters = new DeleteCounters();

        bool gone = PermanentDeleter.Delete(Path.Combine(tree.Root, "victim"), counters, Token);

        Assert.True(gone);
        Assert.True(File.Exists(keep), "The junction target must survive.");
        Assert.Equal(1, counters.FilesDeleted);
    }

    [Fact]
    public void Skips_files_in_use_and_deletes_the_rest()
    {
        using var tree = new TempTree();
        string locked = tree.File(@"victim\locked.bin", 100);
        tree.File(@"victim\free.bin", 100);
        var counters = new DeleteCounters();

        bool gone;
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            gone = PermanentDeleter.Delete(Path.Combine(tree.Root, "victim"), counters, Token);
        }

        Assert.False(gone);
        Assert.True(File.Exists(locked));
        Assert.False(File.Exists(Path.Combine(tree.Root, "victim", "free.bin")));
        Assert.Equal(1, counters.FilesDeleted);
        Assert.Equal(1, counters.FilesFailed);
    }

    [Fact]
    public void Stops_when_cancelled()
    {
        using var tree = new TempTree();
        tree.File(@"victim\a.bin", 100);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(
            () => PermanentDeleter.Delete(Path.Combine(tree.Root, "victim"), new DeleteCounters(), cts.Token));
    }
}

public sealed class CleanupExecutorTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Deletes_permanently_and_reports_the_result()
    {
        using var tree = new TempTree();
        tree.File(@"cache\one.tmp", 1_000);
        tree.File(@"cache\sub\two.tmp", 2_000);
        tree.File(@"proj\node_modules\pkg\index.js", 4_000);

        var root = new DirectoryNode(tree.Root, null);
        DirectoryNode cache = root.AddChild("cache");
        DirectoryNode modules = root.AddChild("proj").AddChild("node_modules");
        var contents = CleanupAnalyzerTests.Rule("cache", paths: ["x"], action: CleanupAction.RecycleContents);
        var folder = CleanupAnalyzerTests.Rule("node", paths: ["x"]);
        var executor = new CleanupExecutor(new CleanupPlanner(new SystemCleanupEnvironment()));
        var progress = new List<CleanupProgress>();

        CleanupResult result = await executor.RunAsync(
            [new CleanupFinding(contents, cache), new CleanupFinding(folder, modules)],
            CleanupMode.Permanent,
            ownerWindow: 0,
            new SyncProgress<CleanupProgress>(progress.Add),
            Token);

        Assert.False(result.Cancelled);
        Assert.Equal(3, result.ItemsTotal); // one.tmp, sub, node_modules
        Assert.Equal(3, result.ItemsDone);
        Assert.Equal(3, result.FilesDeleted);
        Assert.Equal(7_000, result.BytesFreed);
        Assert.True(Directory.Exists(Path.Combine(tree.Root, "cache")), "RecycleContents keeps the folder.");
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(tree.Root, "cache")));
        Assert.False(Directory.Exists(Path.Combine(tree.Root, "proj", "node_modules")));
        Assert.Equal(3, progress[^1].ItemsDone);
    }

    [Fact]
    public async Task Deletes_a_single_file_picked_by_the_user()
    {
        using var tree = new TempTree();
        string big = tree.File(@"game\Paks\big.pak", 8_000);
        string other = tree.File(@"game\Paks\other.pak", 100);
        var executor = new CleanupExecutor(new CleanupPlanner(new SystemCleanupEnvironment()));

        CleanupResult result = await executor.RunPathsAsync([big], CleanupMode.Permanent, ownerWindow: 0, progress: null, Token);

        Assert.Equal(1, result.ItemsDone);
        Assert.Equal(8_000, result.BytesFreed);
        Assert.False(File.Exists(big));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public async Task Never_touches_protected_findings()
    {
        using var tree = new TempTree();
        string keep = tree.File(@"programs\app.exe", 100);
        var root = new DirectoryNode(tree.Root, null);
        var protectedRule = CleanupAnalyzerTests.Rule("p", paths: ["x"], risk: CleanupRisk.Protected, action: CleanupAction.Manual);
        var executor = new CleanupExecutor(new CleanupPlanner(new SystemCleanupEnvironment()));

        CleanupResult result = await executor.RunAsync(
            [new CleanupFinding(protectedRule, root.AddChild("programs"))],
            CleanupMode.Permanent,
            ownerWindow: 0,
            progress: null,
            Token);

        Assert.Equal(0, result.ItemsTotal);
        Assert.True(File.Exists(keep));
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        private readonly Lock _lock = new();

        public void Report(T value)
        {
            lock (_lock)
            {
                report(value);
            }
        }
    }
}
