using Clearloft.Core;

namespace Clearloft.Tests;

public sealed class FolderFollowTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(2);

    /// <summary>A read that the test completes by hand. A cancelled token ends the read, unless AutoCancel is off.</summary>
    private sealed class FakeRead
    {
        public List<Call> Calls { get; } = [];

        public bool AutoCancel { get; init; } = true;

        public Task<FolderReadOutcome> ReadAsync(CancellationToken ct)
        {
            var call = new Call(ct);
            Calls.Add(call);
            if (AutoCancel)
            {
                ct.Register(() => call.Result.TrySetCanceled(ct));
            }

            return call.Result.Task;
        }
    }

    private sealed class Call(CancellationToken token)
    {
        public CancellationToken Token { get; } = token;

        public TaskCompletionSource<FolderReadOutcome> Result { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Lets the loop run until it waits for something.</summary>
    private static async Task Settle()
    {
        for (int i = 0; i < 100; i++)
        {
            await Task.Yield();
        }
    }

    /// <summary>Cancels the follow, ends the reads that are still open, and checks that the follow ends with a cancel.</summary>
    private static async Task End(Task run, CancellationTokenSource cts, FakeRead read)
    {
        await cts.CancelAsync();
        foreach (Call call in read.Calls)
        {
            call.Result.TrySetException(new OperationCanceledException());
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
    }

    /// <summary>Lets the loop run until it has started its timer.</summary>
    private static async Task WaitForTimer(ManualTimeProvider time)
    {
        for (int i = 0; i < 100_000 && time.TimerCount == 0; i++)
        {
            await Task.Yield();
        }

        Assert.True(time.TimerCount > 0, "The follow did not start a wait.");
    }

    private static async Task WaitForCalls(FakeRead read, int count)
    {
        for (int i = 0; i < 100_000 && read.Calls.Count < count; i++)
        {
            await Task.Yield();
        }

        Assert.Equal(count, read.Calls.Count);
    }

    [Theory]
    [InlineData(0, 2000)]
    [InlineData(400, 2000)]
    [InlineData(3000, 15000)]
    public void The_wait_is_two_seconds_or_five_times_the_read(int readMs, int expectedMs) =>
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), FolderFollow.NextDelay(TimeSpan.FromMilliseconds(readMs)));

    [Fact]
    public async Task It_reads_at_once_and_then_after_the_wait()
    {
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        using var cts = new CancellationTokenSource();
        Task run = new FolderFollow(time, read.ReadAsync).RunAsync(cts.Token);

        await WaitForCalls(read, 1);
        read.Calls[0].Result.SetResult(FolderReadOutcome.Updated);
        await WaitForTimer(time);
        time.Advance(Wait - TimeSpan.FromMilliseconds(1));
        await Settle();
        Assert.Single(read.Calls);

        time.Advance(TimeSpan.FromMilliseconds(1));
        await WaitForCalls(read, 2);

        await End(run, cts, read);
    }

    [Fact]
    public async Task A_slow_read_makes_the_wait_longer()
    {
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        using var cts = new CancellationTokenSource();
        Task run = new FolderFollow(time, read.ReadAsync).RunAsync(cts.Token);

        await WaitForCalls(read, 1);
        time.Advance(TimeSpan.FromSeconds(3));
        read.Calls[0].Result.SetResult(FolderReadOutcome.Updated);
        await WaitForTimer(time);
        time.Advance(TimeSpan.FromSeconds(14));
        await Settle();
        Assert.Single(read.Calls);

        time.Advance(TimeSpan.FromSeconds(1));
        await WaitForCalls(read, 2);

        await End(run, cts, read);
    }

    [Fact]
    public async Task A_pause_cancels_the_read_and_a_resume_reads_at_once()
    {
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        using var cts = new CancellationTokenSource();
        var follow = new FolderFollow(time, read.ReadAsync);
        Task run = follow.RunAsync(cts.Token);
        await WaitForCalls(read, 1);

        follow.SetPaused(FollowPause.Hidden, true);

        Assert.True(read.Calls[0].Token.IsCancellationRequested);
        await Settle();
        time.Advance(TimeSpan.FromHours(1));
        await Settle();
        Assert.Single(read.Calls);

        follow.SetPaused(FollowPause.Hidden, false);
        await WaitForCalls(read, 2);

        await End(run, cts, read);
    }

    [Fact]
    public async Task A_resume_waits_until_the_cancelled_read_has_ended()
    {
        var time = new ManualTimeProvider();
        var read = new FakeRead { AutoCancel = false };
        using var cts = new CancellationTokenSource();
        var follow = new FolderFollow(time, read.ReadAsync);
        Task run = follow.RunAsync(cts.Token);
        await WaitForCalls(read, 1);

        follow.SetPaused(FollowPause.Busy, true);
        follow.SetPaused(FollowPause.Busy, false);
        await Settle();
        Assert.Single(read.Calls);

        read.Calls[0].Result.SetCanceled(read.Calls[0].Token);
        await WaitForCalls(read, 2);

        await End(run, cts, read);
    }

    [Fact]
    public async Task The_late_result_of_a_paused_read_does_not_break_the_state()
    {
        var time = new ManualTimeProvider();
        var read = new FakeRead { AutoCancel = false };
        using var cts = new CancellationTokenSource();
        var follow = new FolderFollow(time, read.ReadAsync);
        Task run = follow.RunAsync(cts.Token);
        await WaitForCalls(read, 1);

        follow.SetPaused(FollowPause.Hidden, true);
        read.Calls[0].Result.SetResult(FolderReadOutcome.Updated);
        await Settle();
        time.Advance(TimeSpan.FromHours(1));
        await Settle();
        Assert.Single(read.Calls);

        follow.SetPaused(FollowPause.Hidden, false);
        await WaitForCalls(read, 2);

        await End(run, cts, read);
    }

    [Fact]
    public async Task A_pause_before_the_start_holds_the_first_read()
    {
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        using var cts = new CancellationTokenSource();
        var follow = new FolderFollow(time, read.ReadAsync);
        follow.SetPaused(FollowPause.Busy, true);
        Task run = follow.RunAsync(cts.Token);
        await Settle();
        Assert.Empty(read.Calls);

        follow.SetPaused(FollowPause.Busy, false);
        await WaitForCalls(read, 1);

        await End(run, cts, read);
    }

    [Fact]
    public async Task A_pause_during_the_wait_holds_the_next_read()
    {
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        using var cts = new CancellationTokenSource();
        var follow = new FolderFollow(time, read.ReadAsync);
        Task run = follow.RunAsync(cts.Token);
        await WaitForCalls(read, 1);
        read.Calls[0].Result.SetResult(FolderReadOutcome.Updated);
        await WaitForTimer(time);

        follow.SetPaused(FollowPause.Hidden, true);
        await Settle();
        time.Advance(TimeSpan.FromHours(1));
        await Settle();
        Assert.Single(read.Calls);

        follow.SetPaused(FollowPause.Hidden, false);
        await WaitForCalls(read, 2);

        await End(run, cts, read);
    }

    [Fact]
    public async Task Two_pause_reasons_must_both_end()
    {
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        using var cts = new CancellationTokenSource();
        var follow = new FolderFollow(time, read.ReadAsync);
        Task run = follow.RunAsync(cts.Token);
        await WaitForCalls(read, 1);

        follow.SetPaused(FollowPause.Hidden, true);
        follow.SetPaused(FollowPause.Busy, true);
        follow.SetPaused(FollowPause.Hidden, false);
        await Settle();
        time.Advance(TimeSpan.FromHours(1));
        await Settle();
        Assert.Single(read.Calls);

        follow.SetPaused(FollowPause.Busy, false);
        await WaitForCalls(read, 2);

        await End(run, cts, read);
    }

    [Fact]
    public async Task A_read_that_the_caller_discarded_is_tried_again_after_the_wait()
    {
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        using var cts = new CancellationTokenSource();
        Task run = new FolderFollow(time, read.ReadAsync).RunAsync(cts.Token);
        await WaitForCalls(read, 1);

        read.Calls[0].Result.SetException(new OperationCanceledException());
        await WaitForTimer(time);
        Assert.False(run.IsCompleted);
        Assert.Single(read.Calls);

        time.Advance(Wait);
        await WaitForCalls(read, 2);

        await End(run, cts, read);
    }

    [Fact]
    public async Task It_ends_when_the_folder_is_removed()
    {
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        Task run = new FolderFollow(time, read.ReadAsync).RunAsync(CancellationToken.None);
        await WaitForCalls(read, 1);

        read.Calls[0].Result.SetResult(FolderReadOutcome.Removed);

        await run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Single(read.Calls);
    }

    [Fact]
    public async Task It_keeps_trying_when_the_folder_is_unreadable()
    {
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        using var cts = new CancellationTokenSource();
        Task run = new FolderFollow(time, read.ReadAsync).RunAsync(cts.Token);
        await WaitForCalls(read, 1);

        read.Calls[0].Result.SetResult(FolderReadOutcome.Unreadable);
        await WaitForTimer(time);
        time.Advance(Wait);
        await WaitForCalls(read, 2);
        Assert.False(run.IsCompleted);

        await End(run, cts, read);
    }
}
