using Clearloft.Agent.Contracts;
using Clearloft.App.ViewModels;
using Clearloft.Core;
using Clearloft.Localization;
using Clearloft.Memory.Startup;

namespace Clearloft.Tests;

public sealed class StartupAppItemViewModelTests
{
    private const long FourHundredTwentyMegabytes = 420L * 1024 * 1024;

    private static StartupAppView View(
        StartupScope scope = StartupScope.User,
        StartupSource source = StartupSource.Run,
        bool enabled = true,
        long? bytes = null) =>
        new("run:user:app", "App", scope, source, "Publisher", enabled, bytes);

    [Fact]
    public void A_running_app_shows_its_memory()
    {
        var item = new StartupAppItemViewModel(View(bytes: FourHundredTwentyMegabytes), isElevated: false);

        Assert.Equal(ByteSize.Format(FourHundredTwentyMegabytes), item.MemoryText);
        Assert.Equal("Publisher", item.PublisherText);
    }

    [Fact]
    public void An_app_that_does_not_run_says_so()
    {
        var item = new StartupAppItemViewModel(View(bytes: null), isElevated: false);

        Assert.Equal(Loc.Get("Memory_StartupNotRunning"), item.MemoryText);
    }

    [Fact]
    public void A_task_has_no_switch()
    {
        // A task is listed with the machine scope, but it is not an all-users entry.
        var item = new StartupAppItemViewModel(View(StartupScope.Machine, StartupSource.ScheduledTask), isElevated: false);

        Assert.False(item.CanToggle);
        Assert.True(item.ShowsTask);
        Assert.False(item.IsAllUsers);
        Assert.False(item.ShowsNeedsAdmin);
    }

    [Fact]
    public void An_all_users_entry_needs_an_elevated_window()
    {
        StartupAppView view = View(StartupScope.Machine);

        var normal = new StartupAppItemViewModel(view, isElevated: false);
        Assert.False(normal.CanToggle);
        Assert.True(normal.ShowsNeedsAdmin);
        Assert.True(normal.IsAllUsers);

        var elevated = new StartupAppItemViewModel(view, isElevated: true);
        Assert.True(elevated.CanToggle);
        Assert.False(elevated.ShowsNeedsAdmin);
    }

    [Fact]
    public void A_busy_item_cannot_toggle_and_keeps_its_value_while_the_list_refreshes()
    {
        var item = new StartupAppItemViewModel(View(enabled: true), isElevated: false);

        item.IsBusy = true;
        item.IsOn = false;
        item.Update(View(enabled: true));

        Assert.False(item.CanToggle);
        Assert.False(item.IsOn);

        item.IsBusy = false;
        Assert.True(item.CanToggle);
    }

    [Fact]
    public void Update_keeps_the_item_and_changes_its_state()
    {
        var item = new StartupAppItemViewModel(View(enabled: true, bytes: null), isElevated: false);
        Assert.True(item.IsOn);

        item.Update(View(enabled: false, bytes: FourHundredTwentyMegabytes));

        Assert.False(item.IsOn);
        Assert.Equal(ByteSize.Format(FourHundredTwentyMegabytes), item.MemoryText);
    }

    private static (StartupAppItemViewModel Item, FakeTimeProvider Clock) SentChange()
    {
        var clock = new FakeTimeProvider();
        var item = new StartupAppItemViewModel(View(enabled: true), isElevated: false, clock);
        item.BeginChange(on: false);
        item.EndChange(sent: true);
        return (item, clock);
    }

    [Fact]
    public void A_poll_with_the_old_value_during_the_hold_keeps_the_requested_value()
    {
        (StartupAppItemViewModel item, FakeTimeProvider clock) = SentChange();
        clock.Advance(StartupAppItemViewModel.RequestHold - TimeSpan.FromSeconds(1));

        bool failed = item.Update(View(enabled: true));

        Assert.False(failed);
        Assert.False(item.IsOn);
    }

    [Fact]
    public void A_matching_poll_ends_the_hold()
    {
        (StartupAppItemViewModel item, FakeTimeProvider clock) = SentChange();

        Assert.False(item.Update(View(enabled: false)));
        clock.Advance(StartupAppItemViewModel.RequestHold + TimeSpan.FromSeconds(1));

        // The hold is over: a later change by someone else shows, and it is not a failure.
        Assert.False(item.Update(View(enabled: true)));
        Assert.True(item.IsOn);
    }

    [Fact]
    public void An_expired_hold_with_the_old_value_reports_failure_and_sets_the_switch_back()
    {
        (StartupAppItemViewModel item, FakeTimeProvider clock) = SentChange();
        clock.Advance(StartupAppItemViewModel.RequestHold + TimeSpan.FromSeconds(1));

        bool failed = item.Update(View(enabled: true));

        Assert.True(failed);
        Assert.True(item.IsOn);
        Assert.False(item.Update(View(enabled: true)));
    }

    [Fact]
    public void A_change_that_was_not_sent_sets_the_switch_back()
    {
        var item = new StartupAppItemViewModel(View(enabled: true), isElevated: false);
        item.BeginChange(on: false);
        Assert.False(item.CanToggle);

        item.EndChange(sent: false);

        Assert.True(item.IsOn);
        Assert.True(item.CanToggle);
    }
}
