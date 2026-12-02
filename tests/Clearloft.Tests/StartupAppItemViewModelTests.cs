using Clearloft.Agent.Contracts;
using Clearloft.App.ViewModels;
using System.Globalization;
using Clearloft.Core;
using Clearloft.Core.Lists;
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
    public void Raw_values_follow_the_view()
    {
        var item = new StartupAppItemViewModel(View(bytes: null), isElevated: false);
        Assert.Null(item.PrivateBytes);
        Assert.Equal("Publisher", item.Publisher);

        item.Update(new StartupAppView("run:user:app", "App", StartupScope.User, StartupSource.Run, null, true, FourHundredTwentyMegabytes));

        Assert.Equal(FourHundredTwentyMegabytes, item.PrivateBytes);
        Assert.Null(item.Publisher);
        Assert.Equal(string.Empty, item.PublisherText);
    }

    private static StartupAppItemViewModel Entry(string name, long? bytes, string? publisher = "Publisher", bool enabled = true) =>
        new(new StartupAppView("run:user:" + name, name, StartupScope.User, StartupSource.Run, publisher, enabled, bytes), isElevated: false);

    private static string[] Sorted(SortState sort, params StartupAppItemViewModel[] items) =>
        [.. items.Order(StartupColumn.For(sort, CultureInfo.InvariantCulture)).Select(i => i.Name)];

    [Theory]
    [InlineData(SortDirection.Descending, new[] { "Big", "Small", "Off" })]
    [InlineData(SortDirection.Ascending, new[] { "Small", "Big", "Off" })]
    public void An_app_that_does_not_run_sorts_last_by_memory_in_both_directions(SortDirection direction, string[] expected)
    {
        string[] names = Sorted(
            new SortState(StartupColumn.MemoryNow, direction),
            Entry("Off", bytes: null),
            Entry("Small", bytes: 10),
            Entry("Big", bytes: FourHundredTwentyMegabytes));

        Assert.Equal(expected, names);
    }

    [Theory]
    [InlineData(SortDirection.Ascending, new[] { "B", "C", "A" })]
    [InlineData(SortDirection.Descending, new[] { "C", "B", "A" })]
    public void An_entry_without_publisher_sorts_last_by_publisher(SortDirection direction, string[] expected)
    {
        string[] names = Sorted(
            new SortState(StartupColumn.Publisher, direction),
            Entry("A", null, publisher: null),
            Entry("B", null, publisher: "adobe"),
            Entry("C", null, publisher: "Microsoft"));

        Assert.Equal(expected, names);
    }

    [Fact]
    public void Starts_descending_puts_the_entries_that_are_on_first_and_equal_values_sort_by_name()
    {
        string[] names = Sorted(
            new SortState(StartupColumn.Starts, StartupColumn.FirstDirection(StartupColumn.Starts)),
            Entry("b", null, enabled: false),
            Entry("Z", null, enabled: true),
            Entry("a", null, enabled: false),
            Entry("M", null, enabled: true));

        Assert.Equal(["M", "Z", "a", "b"], names);
    }

    [Fact]
    public void Text_columns_start_ascending_and_the_rest_descending()
    {
        Assert.Equal(SortDirection.Ascending, StartupColumn.FirstDirection(StartupColumn.Name));
        Assert.Equal(SortDirection.Ascending, StartupColumn.FirstDirection(StartupColumn.Publisher));
        Assert.Equal(SortDirection.Descending, StartupColumn.FirstDirection(StartupColumn.MemoryNow));
        Assert.Equal(SortDirection.Descending, StartupColumn.FirstDirection(StartupColumn.Starts));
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
    public void A_change_is_pending_while_it_is_busy_and_during_the_hold()
    {
        var clock = new FakeTimeProvider();
        var item = new StartupAppItemViewModel(View(enabled: true), isElevated: false, clock);
        Assert.False(item.IsChangePending);

        item.BeginChange(on: false);
        Assert.True(item.IsChangePending);

        item.EndChange(sent: true);
        Assert.True(item.IsChangePending);

        clock.Advance(StartupAppItemViewModel.RequestHold - TimeSpan.FromSeconds(1));
        item.Update(View(enabled: true));
        Assert.True(item.IsChangePending);

        // The list shows the new value: the change is confirmed.
        item.Update(View(enabled: false));
        Assert.False(item.IsChangePending);
    }

    [Fact]
    public void A_change_is_no_longer_pending_when_the_hold_ends()
    {
        (StartupAppItemViewModel item, FakeTimeProvider clock) = SentChange();

        clock.Advance(StartupAppItemViewModel.RequestHold + TimeSpan.FromSeconds(1));

        Assert.False(item.IsChangePending);
    }

    [Fact]
    public void A_change_that_was_not_sent_is_not_pending()
    {
        var item = new StartupAppItemViewModel(View(enabled: true), isElevated: false);
        item.BeginChange(on: false);

        item.EndChange(sent: false);

        Assert.False(item.IsChangePending);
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
