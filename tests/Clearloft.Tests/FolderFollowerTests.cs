using Clearloft.App.ViewModels;
using Clearloft.Core;
using Clearloft.Localization;

namespace Clearloft.Tests;

public sealed class FolderFollowerTests
{
    /// <summary>A follower with reads that the test ends by hand, on one thread.</summary>
    private sealed class Fixture : IDisposable
    {
        private readonly PumpContext _pump = new();
        private readonly ManualTimeProvider _time = new();
        private long _space;

        public Fixture()
        {
            Follower = new FolderFollower(Bar, _time, ReadAsync, _ => _space);
            Follower.Ended += () => Ended++;
        }

        public FollowViewModel Bar { get; } = new();

        public FolderFollower Follower { get; }

        public List<(string Path, TaskCompletionSource<FolderReadOutcome> Result, CancellationToken Token)> Reads { get; } = [];

        public int Ended { get; private set; }

        public Task Start(string path)
        {
            Task follow = Follower.FollowAsync(path);
            _pump.Settle();
            return follow;
        }

        /// <summary>Ends the last read.</summary>
        public void EndRead(FolderReadOutcome outcome, long space = 0)
        {
            _space = space;
            Reads[^1].Result.TrySetResult(outcome);
            _pump.Settle();
        }

        /// <summary>Lets the time of a short wait pass.</summary>
        public void PassWait()
        {
            _time.Advance(TimeSpan.FromSeconds(2));
            _pump.Settle();
        }

        public void SetPaused(FollowPause reason, bool paused)
        {
            Follower.SetPaused(reason, paused);
            _pump.Settle();
        }

        public void Settle() => _pump.Settle();

        public void Dispose() => _pump.Dispose();

        private Task<FolderReadOutcome> ReadAsync(string path, CancellationToken ct)
        {
            var result = new TaskCompletionSource<FolderReadOutcome>();
            ct.Register(() => result.TrySetCanceled(ct));
            Reads.Add((path, result, ct));
            return result.Task;
        }
    }

    /// <summary>The start of the bar text, up to the time.</summary>
    private static void AssertText(Fixture fixture, string key, params object[] sizes) =>
        Assert.StartsWith(Loc.Format(key, [.. sizes, "|"]).Split('|')[0], fixture.Bar.Text, StringComparison.Ordinal);

    [Fact]
    public void Each_read_shows_in_the_bar_and_compares_with_the_first()
    {
        using var fixture = new Fixture();
        fixture.Start(@"C:\a");
        Assert.Equal(Loc.Get("Follow_Reading"), fixture.Bar.Text);

        fixture.EndRead(FolderReadOutcome.Updated, 3_000);
        fixture.PassWait();
        fixture.EndRead(FolderReadOutcome.Unreadable);
        AssertText(fixture, "Follow_Unreadable");
        Assert.True(fixture.Bar.IsRunning);
        fixture.PassWait();
        fixture.EndRead(FolderReadOutcome.Updated, 1_000);

        AssertText(fixture, "Follow_Less", ByteSize.Format(1_000), ByteSize.Format(2_000));
        Assert.Equal(0, fixture.Ended);
    }

    [Fact]
    public void Stop_ends_the_follow_and_discards_its_read()
    {
        using var fixture = new Fixture();
        Task follow = fixture.Start(@"C:\a");

        fixture.Bar.StopCommand.Execute(null);
        fixture.Settle();

        Assert.True(follow.IsCompletedSuccessfully);
        Assert.True(fixture.Reads[0].Token.IsCancellationRequested);
        Assert.False(fixture.Bar.IsVisible);
        Assert.Equal(1, fixture.Ended);
        fixture.PassWait();
        Assert.Single(fixture.Reads);
    }

    [Fact]
    public void Another_folder_replaces_the_follow_with_a_new_starting_point()
    {
        using var fixture = new Fixture();
        Task first = fixture.Start(@"C:\a");
        fixture.EndRead(FolderReadOutcome.Updated, 9_000);

        Task second = fixture.Start(@"C:\b");
        fixture.EndRead(FolderReadOutcome.Updated, 5_000);

        Assert.True(first.IsCompletedSuccessfully);
        Assert.False(second.IsCompleted);
        Assert.Equal(1, fixture.Ended);
        Assert.Equal(@"C:\b", fixture.Bar.Path);
        AssertText(fixture, "Follow_Same", ByteSize.Format(5_000));
        fixture.PassWait();
        Assert.Equal([@"C:\a", @"C:\b", @"C:\b"], fixture.Reads.Select(static r => r.Path));
    }

    [Fact]
    public void The_same_folder_again_changes_nothing()
    {
        using var fixture = new Fixture();
        Task first = fixture.Start(@"C:\a");
        fixture.EndRead(FolderReadOutcome.Updated, 9_000);
        string text = fixture.Bar.Text;

        Task again = fixture.Start(@"C:\a");

        Assert.True(again.IsCompletedSuccessfully);
        Assert.False(first.IsCompleted);
        Assert.Equal(text, fixture.Bar.Text);
        Assert.Single(fixture.Reads);
        Assert.Equal(0, fixture.Ended);
    }

    [Fact]
    public void A_removed_folder_ends_the_follow_and_the_bar_says_so_until_it_is_closed()
    {
        using var fixture = new Fixture();
        Task follow = fixture.Start(@"C:\a");

        fixture.EndRead(FolderReadOutcome.Removed);

        Assert.True(follow.IsCompletedSuccessfully);
        Assert.Equal(1, fixture.Ended);
        Assert.True(fixture.Bar.IsVisible);
        Assert.False(fixture.Bar.IsRunning);
        Assert.Equal(Loc.Get("Follow_Removed"), fixture.Bar.Text);

        // The same folder can be followed again when it is back.
        fixture.Start(@"C:\a");
        Assert.True(fixture.Bar.IsRunning);
        Assert.Equal(2, fixture.Reads.Count);
        fixture.EndRead(FolderReadOutcome.Removed);

        fixture.Follower.Stop();
        Assert.False(fixture.Bar.IsVisible);
        Assert.Equal(2, fixture.Ended); // Nothing ran any more.
    }

    [Fact]
    public void Two_reasons_to_pause_must_both_end_and_the_starting_point_stays()
    {
        using var fixture = new Fixture();
        fixture.Start(@"C:\a");
        fixture.EndRead(FolderReadOutcome.Updated, 3_000);

        fixture.SetPaused(FollowPause.Busy, true);
        fixture.SetPaused(FollowPause.Hidden, true);
        fixture.SetPaused(FollowPause.Busy, false);
        fixture.PassWait();
        Assert.Single(fixture.Reads);

        fixture.SetPaused(FollowPause.Hidden, false);
        Assert.Equal(2, fixture.Reads.Count);
        fixture.EndRead(FolderReadOutcome.Updated, 1_000);
        AssertText(fixture, "Follow_Less", ByteSize.Format(1_000), ByteSize.Format(2_000));
    }

    [Fact]
    public void A_follow_that_starts_during_a_pause_waits_for_its_end()
    {
        using var fixture = new Fixture();
        fixture.SetPaused(FollowPause.Busy, true);
        fixture.SetPaused(FollowPause.Hidden, true);
        fixture.Start(@"C:\a");
        fixture.SetPaused(FollowPause.Hidden, false);
        Assert.Empty(fixture.Reads);

        fixture.SetPaused(FollowPause.Busy, false);
        Assert.Single(fixture.Reads);
    }

    [Fact]
    public async Task After_an_unexpected_error_the_same_folder_can_be_followed_again()
    {
        using var fixture = new Fixture();
        Task follow = fixture.Start(@"C:\a");

        fixture.Reads[0].Result.SetException(new InvalidOperationException("Unexpected."));
        fixture.Settle();

        Assert.True(follow.IsFaulted);
        await Assert.ThrowsAsync<InvalidOperationException>(() => follow);
        Assert.False(fixture.Bar.IsVisible);
        Assert.Equal(1, fixture.Ended);

        Task again = fixture.Start(@"C:\a");
        Assert.False(again.IsCompleted);
        Assert.Equal(2, fixture.Reads.Count);
        Assert.True(fixture.Bar.IsRunning);
        fixture.Follower.Stop();
        fixture.Settle();
        Assert.True(again.IsCompletedSuccessfully);
    }

    [Fact]
    public void A_window_that_closes_ends_the_follow_without_a_change_of_the_bar()
    {
        using var fixture = new Fixture();
        Task follow = fixture.Start(@"C:\a");
        var changes = new List<string?>();
        fixture.Bar.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        fixture.Follower.Abandon();
        fixture.Settle();

        Assert.True(follow.IsCompletedSuccessfully);
        Assert.Empty(changes);
        Assert.Equal(0, fixture.Ended);
    }
}
