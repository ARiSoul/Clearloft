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

    /// <summary>Ends the follow: cancels it, ends the reads that are still open, and checks that it ends with a cancel.</summary>
    private static void End(PumpContext pump, Task run, CancellationTokenSource cts, FakeRead read)
    {
        cts.Cancel();
        foreach (Call call in read.Calls)
        {
            call.Result.TrySetException(new OperationCanceledException());
        }

        pump.Settle();
        Assert.True(run.IsCanceled);
    }

    private static void AssertWaiting(ManualTimeProvider time) =>
        Assert.True(time.TimerCount > 0, "The follow did not start a wait.");

    [Theory]
    [InlineData(0, 2000)]
    [InlineData(400, 2000)]
    [InlineData(3000, 15000)]
    public void The_wait_is_two_seconds_or_five_times_the_read(int readMs, int expectedMs) =>
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), FolderFollow.NextDelay(TimeSpan.FromMilliseconds(readMs)));

    [Fact]
    public void It_reads_at_once_and_then_after_the_wait()
    {
        using var pump = new PumpContext();
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        using var cts = new CancellationTokenSource();
        Task run = new FolderFollow(time, read.ReadAsync).RunAsync(cts.Token);

        pump.Settle();
        Assert.Single(read.Calls);
        read.Calls[0].Result.SetResult(FolderReadOutcome.Updated);
        pump.Settle();
        AssertWaiting(time);
        time.Advance(Wait - TimeSpan.FromMilliseconds(1));
        pump.Settle();
        Assert.Single(read.Calls);

        time.Advance(TimeSpan.FromMilliseconds(1));
        pump.Settle();
        Assert.Equal(2, read.Calls.Count);

        End(pump, run, cts, read);
    }

    [Fact]
    public void A_slow_read_makes_the_wait_longer()
    {
        using var pump = new PumpContext();
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        using var cts = new CancellationTokenSource();
        Task run = new FolderFollow(time, read.ReadAsync).RunAsync(cts.Token);

        pump.Settle();
        Assert.Single(read.Calls);
        time.Advance(TimeSpan.FromSeconds(3));
        pump.Settle();
        read.Calls[0].Result.SetResult(FolderReadOutcome.Updated);
        pump.Settle();
        AssertWaiting(time);
        time.Advance(TimeSpan.FromSeconds(14));
        pump.Settle();
        Assert.Single(read.Calls);

        time.Advance(TimeSpan.FromSeconds(1));
        pump.Settle();
        Assert.Equal(2, read.Calls.Count);

        End(pump, run, cts, read);
    }

    [Fact]
    public void A_pause_cancels_the_read_and_a_resume_reads_at_once()
    {
        using var pump = new PumpContext();
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        using var cts = new CancellationTokenSource();
        var follow = new FolderFollow(time, read.ReadAsync);
        Task run = follow.RunAsync(cts.Token);
        pump.Settle();
        Assert.Single(read.Calls);

        follow.SetPaused(FollowPause.Hidden, true);

        Assert.True(read.Calls[0].Token.IsCancellationRequested);
        pump.Settle();
        time.Advance(TimeSpan.FromHours(1));
        pump.Settle();
        Assert.Single(read.Calls);

        follow.SetPaused(FollowPause.Hidden, false);
        pump.Settle();
        Assert.Equal(2, read.Calls.Count);

        End(pump, run, cts, read);
    }

    [Fact]
    public void A_resume_waits_until_the_cancelled_read_has_ended()
    {
        using var pump = new PumpContext();
        var time = new ManualTimeProvider();
        var read = new FakeRead { AutoCancel = false };
        using var cts = new CancellationTokenSource();
        var follow = new FolderFollow(time, read.ReadAsync);
        Task run = follow.RunAsync(cts.Token);
        pump.Settle();
        Assert.Single(read.Calls);

        follow.SetPaused(FollowPause.Busy, true);
        follow.SetPaused(FollowPause.Busy, false);
        pump.Settle();
        Assert.Single(read.Calls);

        read.Calls[0].Result.SetCanceled(read.Calls[0].Token);
        pump.Settle();
        Assert.Equal(2, read.Calls.Count);

        End(pump, run, cts, read);
    }

    [Fact]
    public void The_late_result_of_a_paused_read_does_not_break_the_state()
    {
        using var pump = new PumpContext();
        var time = new ManualTimeProvider();
        var read = new FakeRead { AutoCancel = false };
        using var cts = new CancellationTokenSource();
        var follow = new FolderFollow(time, read.ReadAsync);
        Task run = follow.RunAsync(cts.Token);
        pump.Settle();
        Assert.Single(read.Calls);

        follow.SetPaused(FollowPause.Hidden, true);
        read.Calls[0].Result.SetResult(FolderReadOutcome.Updated);
        pump.Settle();
        time.Advance(TimeSpan.FromHours(1));
        pump.Settle();
        Assert.Single(read.Calls);

        follow.SetPaused(FollowPause.Hidden, false);
        pump.Settle();
        Assert.Equal(2, read.Calls.Count);

        End(pump, run, cts, read);
    }

    [Fact]
    public void A_pause_before_the_start_holds_the_first_read()
    {
        using var pump = new PumpContext();
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        using var cts = new CancellationTokenSource();
        var follow = new FolderFollow(time, read.ReadAsync);
        follow.SetPaused(FollowPause.Busy, true);
        Task run = follow.RunAsync(cts.Token);
        pump.Settle();
        Assert.Empty(read.Calls);

        follow.SetPaused(FollowPause.Busy, false);
        pump.Settle();
        Assert.Single(read.Calls);

        End(pump, run, cts, read);
    }

    [Fact]
    public void A_pause_during_the_wait_holds_the_next_read()
    {
        using var pump = new PumpContext();
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        using var cts = new CancellationTokenSource();
        var follow = new FolderFollow(time, read.ReadAsync);
        Task run = follow.RunAsync(cts.Token);
        pump.Settle();
        Assert.Single(read.Calls);
        read.Calls[0].Result.SetResult(FolderReadOutcome.Updated);
        pump.Settle();
        AssertWaiting(time);

        follow.SetPaused(FollowPause.Hidden, true);
        pump.Settle();
        time.Advance(TimeSpan.FromHours(1));
        pump.Settle();
        Assert.Single(read.Calls);

        follow.SetPaused(FollowPause.Hidden, false);
        pump.Settle();
        Assert.Equal(2, read.Calls.Count);

        End(pump, run, cts, read);
    }

    [Fact]
    public void Two_pause_reasons_must_both_end()
    {
        using var pump = new PumpContext();
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        using var cts = new CancellationTokenSource();
        var follow = new FolderFollow(time, read.ReadAsync);
        Task run = follow.RunAsync(cts.Token);
        pump.Settle();
        Assert.Single(read.Calls);

        follow.SetPaused(FollowPause.Hidden, true);
        follow.SetPaused(FollowPause.Busy, true);
        follow.SetPaused(FollowPause.Hidden, false);
        pump.Settle();
        time.Advance(TimeSpan.FromHours(1));
        pump.Settle();
        Assert.Single(read.Calls);

        follow.SetPaused(FollowPause.Busy, false);
        pump.Settle();
        Assert.Equal(2, read.Calls.Count);

        End(pump, run, cts, read);
    }

    [Fact]
    public void A_read_that_the_caller_discarded_is_tried_again_after_the_wait()
    {
        using var pump = new PumpContext();
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        using var cts = new CancellationTokenSource();
        Task run = new FolderFollow(time, read.ReadAsync).RunAsync(cts.Token);
        pump.Settle();
        Assert.Single(read.Calls);

        read.Calls[0].Result.SetException(new OperationCanceledException());
        pump.Settle();
        AssertWaiting(time);
        Assert.False(run.IsCompleted);
        Assert.Single(read.Calls);

        time.Advance(Wait);
        pump.Settle();
        Assert.Equal(2, read.Calls.Count);

        End(pump, run, cts, read);
    }

    [Fact]
    public void A_slow_discarded_read_counts_as_the_last_read()
    {
        using var pump = new PumpContext();
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        using var cts = new CancellationTokenSource();
        Task run = new FolderFollow(time, read.ReadAsync).RunAsync(cts.Token);
        pump.Settle();
        Assert.Single(read.Calls);

        time.Advance(TimeSpan.FromSeconds(30));
        read.Calls[0].Result.SetException(new OperationCanceledException());
        pump.Settle();
        AssertWaiting(time);

        time.Advance(TimeSpan.FromSeconds(150) - TimeSpan.FromMilliseconds(1));
        pump.Settle();
        Assert.Single(read.Calls);

        time.Advance(TimeSpan.FromMilliseconds(1));
        pump.Settle();
        Assert.Equal(2, read.Calls.Count);

        End(pump, run, cts, read);
    }

    [Fact]
    public void It_ends_when_the_folder_is_removed()
    {
        using var pump = new PumpContext();
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        Task run = new FolderFollow(time, read.ReadAsync).RunAsync(CancellationToken.None);
        pump.Settle();
        Assert.Single(read.Calls);

        read.Calls[0].Result.SetResult(FolderReadOutcome.Removed);
        pump.Settle();

        Assert.True(run.IsCompletedSuccessfully);
        Assert.Single(read.Calls);
    }

    [Fact]
    public void It_keeps_trying_when_the_folder_is_unreadable()
    {
        using var pump = new PumpContext();
        var time = new ManualTimeProvider();
        var read = new FakeRead();
        using var cts = new CancellationTokenSource();
        Task run = new FolderFollow(time, read.ReadAsync).RunAsync(cts.Token);
        pump.Settle();
        Assert.Single(read.Calls);

        read.Calls[0].Result.SetResult(FolderReadOutcome.Unreadable);
        pump.Settle();
        AssertWaiting(time);
        time.Advance(Wait);
        pump.Settle();
        Assert.Equal(2, read.Calls.Count);
        Assert.False(run.IsCompleted);

        End(pump, run, cts, read);
    }
}
