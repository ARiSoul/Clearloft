using Clearloft.Core;
using Clearloft.Scanning;

namespace Clearloft.Tests;

public sealed class Win32DiskScannerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly Win32DiskScanner _scanner = new();

    [Fact]
    public async Task Counts_files_sizes_and_folders()
    {
        using var tree = new TempTree();
        tree.File("root.bin", 10);
        tree.File(@"a\one.bin", 1_000);
        tree.File(@"a\b\two.bin", 5_000);
        tree.Folder("empty");

        ScanResult result = await _scanner.ScanAsync(tree.Root, cancellationToken: Token);

        DirectoryNode root = result.Root;
        Assert.Equal(6_010, root.TotalBytes);
        Assert.Equal(3, root.TotalFileCount);
        Assert.Equal(3, root.TotalDirectoryCount);
        Assert.Equal(10, root.OwnFileBytes);
        Assert.Equal(1, root.OwnFileCount);

        DirectoryNode a = Assert.Single(root.Children, c => c.Name == "a");
        Assert.Equal(6_000, a.TotalBytes);
        Assert.True(a.TotalAllocatedBytes >= 6_000, "Space on disk is at least the logical size on NTFS.");
        Assert.Equal(Path.Combine(tree.Root, "a", "b"), Assert.Single(a.Children).GetFullPath());

        Assert.Equal(3, result.Statistics.Files);
        Assert.Equal(4, result.Statistics.Directories);
        Assert.Equal(0, result.Statistics.AccessDeniedDirectories);
    }

    [Fact]
    public async Task Shares_one_string_for_repeated_folder_names()
    {
        using var tree = new TempTree();
        tree.File(@"one\bin\a.dll", 10);
        tree.File(@"two\bin\b.dll", 10);

        ScanResult result = await _scanner.ScanAsync(tree.Root, cancellationToken: Token);

        DirectoryNode first = Assert.Single(result.Root.Children.Single(c => c.Name == "one").Children);
        DirectoryNode second = Assert.Single(result.Root.Children.Single(c => c.Name == "two").Children);
        Assert.Same(first.Name, second.Name);
    }

    [Fact]
    public async Task Sorts_children_by_space_on_disk()
    {
        using var tree = new TempTree();
        tree.File(@"small\f.bin", 5_000);
        tree.File(@"large\f.bin", 500_000);
        tree.File(@"medium\f.bin", 50_000);

        ScanResult result = await _scanner.ScanAsync(tree.Root, cancellationToken: Token);

        Assert.Equal(["large", "medium", "small"], result.Root.Children.Select(c => c.Name));
    }

    [Fact]
    public async Task Does_not_follow_junctions()
    {
        using var tree = new TempTree();
        tree.File(@"real\data.bin", 20_000);
        tree.Junction("link", "real");

        ScanResult result = await _scanner.ScanAsync(tree.Root, cancellationToken: Token);

        Assert.Equal(20_000, result.Root.TotalBytes);
        Assert.Equal(1, result.Statistics.SkippedReparsePoints);
        Assert.DoesNotContain(result.Root.Children, c => c.Name == "link");
    }

    [Fact]
    public async Task Does_not_follow_directory_symbolic_links_either()
    {
        using var tree = new TempTree();
        tree.File(@"real\data.bin", 20_000);
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(tree.Root, "symlink"), Path.Combine(tree.Root, "real"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Symbolic links need Developer Mode or administrator rights.");
        }

        ScanResult result = await _scanner.ScanAsync(tree.Root, cancellationToken: Token);

        Assert.Equal(20_000, result.Root.TotalBytes);
        Assert.Equal(1, result.Statistics.SkippedReparsePoints);
    }

    [Fact]
    public async Task Reads_paths_longer_than_260_characters()
    {
        using var tree = new TempTree();
        string deep = string.Join('\\', Enumerable.Repeat(new string('d', 50), 7));
        tree.File(Path.Combine(deep, "deep.bin"), 3_000);
        Assert.True(Path.Combine(tree.Root, deep).Length > 260);

        ScanResult result = await _scanner.ScanAsync(tree.Root, cancellationToken: Token);

        Assert.Equal(3_000, result.Root.TotalBytes);
        Assert.Equal(0, result.Statistics.OtherErrorDirectories);
    }

    [Fact]
    public async Task Keeps_the_largest_files_in_order()
    {
        using var tree = new TempTree();
        tree.File("a.bin", 10_000);
        string big = tree.File(@"x\big.bin", 300_000);
        tree.File(@"y\medium.bin", 100_000);

        ScanResult result = await _scanner.ScanAsync(
            tree.Root,
            new ScanOptions { LargestFilesCount = 2 },
            cancellationToken: Token);

        Assert.Equal(["big.bin", "medium.bin"], result.LargestFiles.Select(f => f.Name));
        Assert.Equal(big, result.LargestFiles[0].FullPath);
        Assert.Equal(300_000, result.LargestFiles[0].Bytes);
    }

    [Fact]
    public async Task Reports_final_progress()
    {
        using var tree = new TempTree();
        tree.File(@"a\one.bin", 1_000);
        tree.File(@"b\two.bin", 2_000);
        var progress = new RecordingProgress();

        await _scanner.ScanAsync(tree.Root, progress: progress, cancellationToken: Token);

        ScanProgress last = progress.Reports[^1];
        Assert.Equal(2, last.Files);
        Assert.Equal(3, last.Directories);
    }

    [Fact]
    public async Task Stops_when_cancelled()
    {
        using var tree = new TempTree();
        tree.File(@"a\one.bin", 1_000);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _scanner.ScanAsync(tree.Root, cancellationToken: cts.Token));
    }

    [Fact]
    public async Task Throws_for_a_missing_folder()
    {
        string missing = Path.Combine(Path.GetTempPath(), "ClearloftTests", Guid.NewGuid().ToString("N"));

        await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => _scanner.ScanAsync(missing, cancellationToken: Token));
    }

    [Fact]
    public async Task Throws_when_the_folder_is_gone_at_the_end()
    {
        using var tree = new TempTree();
        tree.File(@"Gone\a\one.bin", 1_000);
        string path = tree.Folder("Gone");

        // With this interval only the last report comes: everything is read, and the scan has not ended.
        var options = new ScanOptions { ProgressInterval = TimeSpan.FromHours(1) };
        var progress = new DeletingProgress(path);

        await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => _scanner.ScanAsync(path, options, progress, Token));
        Assert.Equal(1, progress.FilesRead);
    }

    private sealed class RecordingProgress : IProgress<ScanProgress>
    {
        private readonly Lock _lock = new();
        private readonly List<ScanProgress> _reports = [];

        public IReadOnlyList<ScanProgress> Reports
        {
            get
            {
                lock (_lock)
                {
                    return [.. _reports];
                }
            }
        }

        public void Report(ScanProgress value)
        {
            lock (_lock)
            {
                _reports.Add(value);
            }
        }
    }
}
