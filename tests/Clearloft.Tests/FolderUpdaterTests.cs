using Clearloft.App.ViewModels;
using Clearloft.Core;

namespace Clearloft.Tests;

public sealed class FolderUpdaterTests
{
    private const string FolderPath = @"C:\a";

    /// <summary>The state that the updater asks for, and reads that the test ends by hand.</summary>
    private sealed class Fixture : IDisposable
    {
        private readonly PumpContext _pump = new();

        public Fixture()
        {
            Root = Tree();
            Updater = new FolderUpdater(
                (_, _, ct) =>
                {
                    var read = new TaskCompletionSource<FolderRead>();
                    Reads.Add(read);
                    Tokens.Add(ct);
                    return read.Task;
                },
                () => Root,
                () => IsBusy,
                () => Readers.Find(static r => !r.Task.IsCompleted)?.Task);
        }

        public FolderUpdater Updater { get; }

        public DirectoryNode? Root { get; set; }

        public bool IsBusy { get; set; }

        public List<TaskCompletionSource> Readers { get; } = [];

        public List<TaskCompletionSource<FolderRead>> Reads { get; } = [];

        public List<CancellationToken> Tokens { get; } = [];

        public CancellationToken CallerToken { get; init; }

        /// <summary>How often the view was told to show a changed tree.</summary>
        public int Changes { get; private set; }

        /// <summary>The last change, or null when the folder was the same as before.</summary>
        public TreeChange? LastChange { get; private set; }

        public Task<FolderReadOutcome> Start()
        {
            Task<FolderReadOutcome> update = Updater.UpdateAsync(FolderPath, OnChanged, CallerToken);
            _pump.Settle();
            return update;
        }

        public void EndRead(int index, FolderRead read)
        {
            Reads[index].SetResult(read);
            _pump.Settle();
        }

        public void EndReader(int index)
        {
            Readers[index].SetResult();
            _pump.Settle();
        }

        public void Settle() => _pump.Settle();

        private void OnChanged(TreeChange? change)
        {
            Changes++;
            LastChange = change;
        }

        public void Dispose() => _pump.Dispose();
    }

    // C:\ > a (100), b (50)
    private static DirectoryNode Tree()
    {
        var root = new DirectoryNode(@"C:\", null);
        root.AddChild("a").SetOwnFiles(100, 100, 1);
        root.AddChild("b").SetOwnFiles(50, 50, 1);
        TreeAggregator.ComputeTotals(root);
        return root;
    }

    private static FolderRead Updated(long bytes)
    {
        var fresh = new DirectoryNode(FolderPath, null);
        fresh.SetOwnFiles(bytes, bytes, 1);
        TreeAggregator.ComputeTotals(fresh);
        return new FolderRead(FolderReadOutcome.Updated, fresh);
    }

    private static async Task AssertOutcome(FolderReadOutcome expected, Task<FolderReadOutcome> update)
    {
        Assert.True(update.IsCompleted, "The update did not end.");
        Assert.Equal(expected, await update);
    }

    private static void AssertDiscarded(Fixture fixture, Task update)
    {
        Assert.True(update.IsCanceled);
        Assert.Equal(0, fixture.Changes);
        Assert.Equal(150, fixture.Root?.TotalAllocatedBytes ?? 150);
    }

    [Fact]
    public async Task A_read_changes_the_tree_and_then_the_view()
    {
        using var fixture = new Fixture();
        Task<FolderReadOutcome> update = fixture.Start();
        Assert.Equal(0, fixture.Changes);

        fixture.EndRead(0, Updated(30));

        await AssertOutcome(FolderReadOutcome.Updated, update);
        Assert.Equal(1, fixture.Changes);
        Assert.NotNull(fixture.LastChange);
        Assert.Equal(80, fixture.Root!.TotalAllocatedBytes);
    }

    [Fact]
    public async Task A_read_without_a_difference_keeps_every_folder_of_the_tree()
    {
        using var fixture = new Fixture();
        DirectoryNode child = fixture.Root!.Children.Single(static c => c.Name == "a").AddChild("sub");
        TreeAggregator.ComputeTotals(fixture.Root);
        var fresh = new DirectoryNode(FolderPath, null);
        fresh.SetOwnFiles(100, 100, 1);
        fresh.AddChild("sub");
        TreeAggregator.ComputeTotals(fresh);

        Task<FolderReadOutcome> update = fixture.Start();
        fixture.EndRead(0, new FolderRead(FolderReadOutcome.Updated, fresh));

        await AssertOutcome(FolderReadOutcome.Updated, update);
        Assert.Equal(1, fixture.Changes);
        Assert.Null(fixture.LastChange);
        Assert.Same(child, TreePath.Find(fixture.Root, FolderPath + @"\sub"));
    }

    [Fact]
    public async Task A_missing_folder_leaves_the_tree()
    {
        using var fixture = new Fixture();
        Task<FolderReadOutcome> update = fixture.Start();

        fixture.EndRead(0, new FolderRead(FolderReadOutcome.Removed, null));

        await AssertOutcome(FolderReadOutcome.Removed, update);
        Assert.Equal(1, fixture.Changes);
        Assert.Equal("b", Assert.Single(fixture.Root!.Children).Name);
    }

    [Fact]
    public async Task An_unreadable_folder_changes_nothing()
    {
        using var fixture = new Fixture();
        Task<FolderReadOutcome> update = fixture.Start();

        fixture.EndRead(0, new FolderRead(FolderReadOutcome.Unreadable, null));

        await AssertOutcome(FolderReadOutcome.Unreadable, update);
        Assert.Equal(0, fixture.Changes);
        Assert.Equal(150, fixture.Root!.TotalAllocatedBytes);
    }

    [Fact]
    public async Task The_change_waits_for_every_reader_also_one_that_starts_during_the_wait()
    {
        using var fixture = new Fixture();
        fixture.Readers.Add(new TaskCompletionSource());
        Task<FolderReadOutcome> update = fixture.Start();
        fixture.EndRead(0, Updated(30));
        Assert.Equal(150, fixture.Root!.TotalAllocatedBytes);

        fixture.Readers.Add(new TaskCompletionSource());
        fixture.EndReader(0);
        Assert.Equal(150, fixture.Root.TotalAllocatedBytes);
        Assert.False(update.IsCompleted);

        fixture.EndReader(1);
        await AssertOutcome(FolderReadOutcome.Updated, update);
        Assert.Equal(80, fixture.Root.TotalAllocatedBytes);
    }

    [Fact]
    public async Task A_new_read_cancels_the_old_one()
    {
        using var fixture = new Fixture();
        Task<FolderReadOutcome> first = fixture.Start();
        Task<FolderReadOutcome> second = fixture.Start();
        Assert.True(fixture.Tokens[0].IsCancellationRequested);
        Assert.False(fixture.Tokens[1].IsCancellationRequested);

        // The old read can still end with a result.
        fixture.EndRead(0, Updated(1));
        AssertDiscarded(fixture, first);

        fixture.EndRead(1, Updated(30));
        await AssertOutcome(FolderReadOutcome.Updated, second);
        Assert.Equal(80, fixture.Root!.TotalAllocatedBytes);
    }

    [Fact]
    public void Cancel_stops_the_newest_read_after_an_older_one_ended()
    {
        using var fixture = new Fixture();
        fixture.Start();
        Task<FolderReadOutcome> second = fixture.Start();
        fixture.EndRead(0, Updated(1));

        fixture.Updater.Cancel();
        fixture.EndRead(1, Updated(30));

        AssertDiscarded(fixture, second);
    }

    [Fact]
    public void Cancel_ends_the_wait_for_a_reader()
    {
        using var fixture = new Fixture();
        fixture.Readers.Add(new TaskCompletionSource());
        Task<FolderReadOutcome> update = fixture.Start();
        fixture.EndRead(0, Updated(30));

        fixture.Updater.Cancel();
        fixture.Settle();

        AssertDiscarded(fixture, update);
    }

    [Fact]
    public void A_token_of_the_caller_discards_the_read()
    {
        using var cts = new CancellationTokenSource();
        using var fixture = new Fixture { CallerToken = cts.Token };
        Task<FolderReadOutcome> update = fixture.Start();

        cts.Cancel();
        fixture.EndRead(0, Updated(30));

        AssertDiscarded(fixture, update);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_scan_or_operation_discards_the_read(bool duringReaderWait)
    {
        using var fixture = new Fixture();
        fixture.Readers.Add(new TaskCompletionSource());
        Task<FolderReadOutcome> update = fixture.Start();
        if (duringReaderWait)
        {
            fixture.EndRead(0, Updated(30));
            fixture.IsBusy = true;
            fixture.EndReader(0);
        }
        else
        {
            fixture.IsBusy = true;
            fixture.EndReader(0);
            fixture.EndRead(0, Updated(30));
        }

        AssertDiscarded(fixture, update);
    }

    [Theory]
    [InlineData(FolderReadOutcome.Updated)]
    [InlineData(FolderReadOutcome.Removed)]
    [InlineData(FolderReadOutcome.Unreadable)]
    public void A_replaced_tree_discards_every_outcome(FolderReadOutcome outcome)
    {
        using var fixture = new Fixture();
        Task<FolderReadOutcome> update = fixture.Start();

        fixture.Root = Tree();
        fixture.EndRead(0, outcome == FolderReadOutcome.Updated ? Updated(30) : new FolderRead(outcome, null));

        AssertDiscarded(fixture, update);
    }

    [Fact]
    public async Task A_folder_that_left_the_tree_during_the_read_is_removed()
    {
        using var fixture = new Fixture();
        Task<FolderReadOutcome> update = fixture.Start();

        TreeEditor.Remove(fixture.Root!.Children.Single(c => c.Name == "a"));
        fixture.EndRead(0, Updated(30));

        await AssertOutcome(FolderReadOutcome.Removed, update);
        Assert.Equal(0, fixture.Changes);
        Assert.Equal(50, fixture.Root.TotalAllocatedBytes);
    }

    [Fact]
    public async Task A_folder_that_is_not_in_the_tree_is_removed_without_a_read()
    {
        using var fixture = new Fixture();
        TreeEditor.Remove(fixture.Root!.Children.Single(c => c.Name == "a"));

        Task<FolderReadOutcome> update = fixture.Start();

        await AssertOutcome(FolderReadOutcome.Removed, update);
        Assert.Empty(fixture.Reads);
        Assert.Equal(0, fixture.Changes);
    }

    /// <summary>In a case-sensitive directory, "A" and "a" are two folders. The path is of "a".</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_folder_whose_name_differs_only_in_case_is_not_changed(bool leavesDuringRead)
    {
        using var fixture = new Fixture();
        DirectoryNode other = fixture.Root!.AddChild("A");
        other.SetOwnFiles(7, 7, 1);
        TreeAggregator.ComputeTotals(fixture.Root);
        DirectoryNode folder = fixture.Root.Children.Single(static c => c.Name == "a");

        if (!leavesDuringRead)
        {
            TreeEditor.Remove(folder);
        }

        Task<FolderReadOutcome> update = fixture.Start();
        if (leavesDuringRead)
        {
            TreeEditor.Remove(folder);
            fixture.EndRead(0, new FolderRead(FolderReadOutcome.Removed, null));
        }

        await AssertOutcome(FolderReadOutcome.Removed, update);
        Assert.Equal(leavesDuringRead ? 1 : 0, fixture.Reads.Count);
        Assert.Equal(0, fixture.Changes);
        Assert.Contains(other, fixture.Root.Children);
        Assert.Equal(57, fixture.Root.TotalAllocatedBytes);
    }

    [Fact]
    public void A_caller_that_reads_again_inside_the_cancel_leaves_one_active_read()
    {
        using var fixture = new Fixture();
        Task<FolderReadOutcome>? again = null;
        async Task ReadTwice()
        {
            try
            {
                await fixture.Start();
            }
            catch (OperationCanceledException)
            {
                again = fixture.Start();
            }
        }

        _ = ReadTwice();
        Task<FolderReadOutcome> second = fixture.Start();

        Assert.NotNull(again);
        Assert.Single(fixture.Tokens, static t => !t.IsCancellationRequested);
        Assert.True(second.IsCanceled);

        // The one that is left can still be cancelled.
        fixture.Updater.Cancel();
        fixture.Settle();
        Assert.True(again.IsCanceled);
    }

    [Fact]
    public void Cancel_does_not_wait_for_a_read_that_hangs()
    {
        using var fixture = new Fixture();
        Task<FolderReadOutcome> update = fixture.Start();

        fixture.Updater.Cancel();
        fixture.Settle();
        AssertDiscarded(fixture, update);

        // The read fails when nobody waits for it: nothing happens.
        fixture.Reads[0].SetException(new IOException("The network path was not found."));
        fixture.Settle();
        AssertDiscarded(fixture, update);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Nothing_is_read_without_a_tree_or_while_busy(bool busy)
    {
        using var fixture = new Fixture();
        fixture.IsBusy = busy;
        fixture.Root = busy ? fixture.Root : null;

        Task<FolderReadOutcome> update = fixture.Start();

        AssertDiscarded(fixture, update);
        Assert.Empty(fixture.Reads);
    }
}
