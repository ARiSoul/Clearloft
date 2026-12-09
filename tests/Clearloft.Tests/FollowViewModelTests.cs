using System.Globalization;
using Clearloft.App.ViewModels;
using Clearloft.Core;
using Clearloft.Localization;

namespace Clearloft.Tests;

public sealed class FollowViewModelTests : IDisposable
{
    private const long Gigabyte = 1024L * 1024 * 1024;
    private static readonly DateTimeOffset Noon = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly CultureInfo _uiCulture = CultureInfo.CurrentUICulture;

    public FollowViewModelTests()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        CultureInfo.CurrentUICulture = _uiCulture;
    }

    private static string Time(DateTimeOffset at) => at.ToString("t", CultureInfo.CurrentCulture);

    private static FollowViewModel Started()
    {
        var vm = new FollowViewModel();
        vm.Start(@"C:\Users\Me\OneDrive");
        return vm;
    }

    [Fact]
    public void Start_shows_the_bar_while_it_reads()
    {
        FollowViewModel vm = Started();

        Assert.True(vm.IsVisible);
        Assert.True(vm.IsRunning);
        Assert.Equal(@"C:\Users\Me\OneDrive", vm.Path);
        Assert.Equal(Loc.Format("Follow_Title", @"C:\Users\Me\OneDrive"), vm.Title);
        Assert.Equal(Loc.Get("Follow_Reading"), vm.Text);
        Assert.Equal(Loc.Get("Follow_Stop"), vm.ButtonText);
    }

    [Fact]
    public void The_first_report_is_the_baseline()
    {
        FollowViewModel vm = Started();

        vm.Report(10 * Gigabyte, Noon);

        Assert.Equal(Loc.Format("Follow_Same", ByteSize.Format(10 * Gigabyte), Time(Noon)), vm.Text);
    }

    [Fact]
    public void Less_more_and_no_change_show_the_difference()
    {
        FollowViewModel vm = Started();
        vm.Report(10 * Gigabyte, Noon);

        vm.Report(8 * Gigabyte, Noon.AddMinutes(1));
        Assert.Equal(Loc.Format("Follow_Less", ByteSize.Format(8 * Gigabyte), ByteSize.Format(2 * Gigabyte), Time(Noon)), vm.Text);

        vm.Report(11 * Gigabyte, Noon.AddMinutes(2));
        Assert.Equal(Loc.Format("Follow_More", ByteSize.Format(11 * Gigabyte), ByteSize.Format(Gigabyte), Time(Noon)), vm.Text);

        vm.Report(10 * Gigabyte, Noon.AddMinutes(3));
        Assert.Equal(Loc.Format("Follow_Same", ByteSize.Format(10 * Gigabyte), Time(Noon)), vm.Text);
    }

    [Fact]
    public void An_unreadable_read_keeps_the_baseline()
    {
        FollowViewModel vm = Started();
        vm.Report(10 * Gigabyte, Noon);

        vm.ReportUnreadable(Noon.AddMinutes(1));

        Assert.Equal(Loc.Format("Follow_Unreadable", Time(Noon.AddMinutes(1))), vm.Text);
        Assert.True(vm.IsRunning);

        vm.Report(9 * Gigabyte, Noon.AddMinutes(2));
        Assert.Equal(Loc.Format("Follow_Less", ByteSize.Format(9 * Gigabyte), ByteSize.Format(Gigabyte), Time(Noon)), vm.Text);
    }

    [Fact]
    public void A_removed_folder_stays_visible_until_closed()
    {
        FollowViewModel vm = Started();
        int stopped = 0;
        vm.Stopped += () => stopped++;

        vm.ReportRemoved();

        Assert.True(vm.IsVisible);
        Assert.False(vm.IsRunning);
        Assert.Equal(Loc.Get("Follow_Removed"), vm.Text);
        Assert.Equal(Loc.Get("Follow_Close"), vm.ButtonText);

        vm.StopCommand.Execute(null);

        Assert.False(vm.IsVisible);
        Assert.Equal(1, stopped);
    }

    [Fact]
    public void Stop_hides_the_bar_and_tells_the_owner()
    {
        FollowViewModel vm = Started();
        int stopped = 0;
        vm.Stopped += () => stopped++;

        vm.StopCommand.Execute(null);

        Assert.False(vm.IsVisible);
        Assert.False(vm.IsRunning);
        Assert.Null(vm.Path);
        Assert.Equal(1, stopped);
    }

    [Fact]
    public void A_new_start_forgets_the_old_baseline()
    {
        FollowViewModel vm = Started();
        vm.Report(10 * Gigabyte, Noon);

        vm.Start(@"C:\Other");
        vm.Report(5 * Gigabyte, Noon.AddMinutes(5));

        Assert.Equal(Loc.Format("Follow_Same", ByteSize.Format(5 * Gigabyte), Time(Noon.AddMinutes(5))), vm.Text);
        Assert.Equal(Loc.Get("Follow_Stop"), vm.ButtonText);
    }

    [Theory]
    [InlineData(@"C:\Users\me\OneDrive\Photos", @"C:\Users\me\OneDrive", @"\Photos")]
    [InlineData(@"C:\Photos", "C:", @"\Photos")]
    [InlineData(@"C:\Photos\", "C:", @"\Photos\")]
    [InlineData(@"C:\", @"C:\", "")]
    [InlineData(@"\\server\share", @"\\server\share", "")]
    [InlineData(@"\\server\share\Photos", @"\\server\share", @"\Photos")]
    public void The_title_has_the_name_apart_and_the_full_path_too(string path, string start, string name)
    {
        var follow = new FollowViewModel();

        follow.Start(path);

        Assert.Equal(Loc.Format("Follow_Title", start), follow.TitleStart);
        Assert.Equal(name, follow.TitleName);
        Assert.Equal(Loc.Format("Follow_Title", path), follow.Title);
        Assert.Equal(follow.Title, follow.TitleStart + follow.TitleName);
    }
}
