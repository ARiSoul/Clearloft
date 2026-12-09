using Clearloft.Core;
using Clearloft.Scanning;

namespace Clearloft.Tests;

public sealed class FolderReaderTests
{
    /// <summary>A scanner that returns a fixed result or throws a fixed error, and keeps the options it got.</summary>
    private sealed class FakeScanner(Func<ScanResult> result) : IDiskScanner
    {
        public ScanOptions? Options { get; private set; }

        public Task<ScanResult> ScanAsync(
            string rootPath,
            ScanOptions? options = null,
            IProgress<ScanProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Options = options;
            return Task.FromResult(result());
        }
    }

    /// <summary>The real scanner, but a folder is deleted when everything is read.</summary>
    private sealed class DeletingScanner(string deleted) : IDiskScanner
    {
        public Task<ScanResult> ScanAsync(
            string rootPath,
            ScanOptions? options = null,
            IProgress<ScanProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            new Win32DiskScanner().ScanAsync(
                rootPath,
                options! with { ProgressInterval = TimeSpan.FromHours(1) },
                new DeletingProgress(deleted),
                cancellationToken);
    }

    private static ScanResult Result(DirectoryReadError error)
    {
        var root = new DirectoryNode(@"C:\Folder", null);
        root.MarkReadError(error);
        return new ScanResult(root, [], new ScanStatistics(0, 0, 0, 0, 0), TimeSpan.Zero);
    }

    [Fact]
    public async Task A_folder_is_read_with_its_totals()
    {
        using var tree = new TempTree();
        tree.File(@"Watched\a.bin", 5000);
        tree.File(@"Watched\Sub\b.bin", 7000);

        FolderRead read = await FolderReader.ReadAsync(new Win32DiskScanner(), tree.Folder("Watched"), CancellationToken.None);

        Assert.Equal(FolderReadOutcome.Updated, read.Outcome);
        Assert.NotNull(read.Fresh);
        Assert.Equal(12000, read.Fresh.TotalBytes);
        Assert.Equal(2, read.Fresh.TotalFileCount);
    }

    [Fact]
    public async Task The_scan_keeps_no_file_lists()
    {
        var scanner = new FakeScanner(() => Result(DirectoryReadError.None));

        await FolderReader.ReadAsync(scanner, @"C:\Folder", CancellationToken.None);

        Assert.Equal(0, scanner.Options!.LargestFilesCount);
        Assert.Equal(0, scanner.Options.LargeFilesCount);
    }

    [Fact]
    public async Task A_deleted_folder_is_removed()
    {
        using var tree = new TempTree();
        string path = tree.Folder("Gone");
        Directory.Delete(path);

        FolderRead read = await FolderReader.ReadAsync(new Win32DiskScanner(), path, CancellationToken.None);

        Assert.Equal(FolderReadOutcome.Removed, read.Outcome);
        Assert.Null(read.Fresh);
    }

    [Fact]
    public async Task A_folder_with_a_missing_parent_is_unreadable()
    {
        using var tree = new TempTree();
        string path = Path.Combine(tree.Root, "NoParent", "Gone");

        FolderRead read = await FolderReader.ReadAsync(new Win32DiskScanner(), path, CancellationToken.None);

        Assert.Equal(FolderReadOutcome.Unreadable, read.Outcome);
        Assert.Null(read.Fresh);
    }

    [Theory]
    [InlineData(@"Parent\Watched", FolderReadOutcome.Removed)]
    [InlineData("Parent", FolderReadOutcome.Unreadable)]
    public async Task A_folder_that_goes_away_during_the_read_gives_no_numbers(string deleted, FolderReadOutcome expected)
    {
        using var tree = new TempTree();
        tree.File(@"Parent\Watched\a.bin", 10);

        FolderRead read = await FolderReader.ReadAsync(
            new DeletingScanner(tree.Folder(deleted)), tree.Folder(@"Parent\Watched"), CancellationToken.None);

        Assert.Equal(expected, read.Outcome);
        Assert.Null(read.Fresh);
    }

    [Theory]
    [InlineData(DirectoryReadError.AccessDenied)]
    [InlineData(DirectoryReadError.Other)]
    public async Task A_read_error_on_the_folder_is_unreadable(DirectoryReadError error)
    {
        var scanner = new FakeScanner(() => Result(error));

        FolderRead read = await FolderReader.ReadAsync(scanner, @"C:\Folder", CancellationToken.None);

        Assert.Equal(FolderReadOutcome.Unreadable, read.Outcome);
        Assert.Null(read.Fresh);
    }

    [Fact]
    public async Task An_io_error_is_unreadable()
    {
        var scanner = new FakeScanner(() => throw new IOException("The network path was not found."));

        FolderRead read = await FolderReader.ReadAsync(scanner, @"C:\Folder", CancellationToken.None);

        Assert.Equal(FolderReadOutcome.Unreadable, read.Outcome);
    }

    [Fact]
    public async Task An_access_error_is_unreadable()
    {
        var scanner = new FakeScanner(() => throw new UnauthorizedAccessException());

        FolderRead read = await FolderReader.ReadAsync(scanner, @"C:\Folder", CancellationToken.None);

        Assert.Equal(FolderReadOutcome.Unreadable, read.Outcome);
    }

    [Fact]
    public async Task The_read_does_not_block_the_caller()
    {
        using var gate = new ManualResetEventSlim();
        var scanner = new FakeScanner(() =>
        {
            gate.Wait(TimeSpan.FromSeconds(10));
            return Result(DirectoryReadError.None);
        });

        // The scanner blocks until the gate opens. ReadAsync must still return at once, so the caller is not blocked.
        Task<FolderRead> read = FolderReader.ReadAsync(scanner, @"C:\Folder", CancellationToken.None);
        Assert.False(read.IsCompleted);

        gate.Set();
        FolderRead result = await read.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(FolderReadOutcome.Updated, result.Outcome);
    }

    [Fact]
    public async Task A_cancelled_read_throws()
    {
        using var tree = new TempTree();
        tree.File(@"Watched\a.bin", 10);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            FolderReader.ReadAsync(new Win32DiskScanner(), tree.Folder("Watched"), cts.Token));
    }
}
