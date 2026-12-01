using Clearloft.Updates;

namespace Clearloft.Tests;

public class UpdateScheduleTests
{
    private static (UpdateCheckSchedule Schedule, FakeTimeProvider Time) Make()
    {
        var time = new FakeTimeProvider();
        return (new UpdateCheckSchedule(time), time);
    }

    [Fact]
    public void Is_due_when_never_checked()
    {
        var (schedule, _) = Make();
        Assert.True(schedule.IsDue());
        Assert.True(schedule.IsDueAfterResume());
    }

    [Fact]
    public void Is_not_due_within_six_hours()
    {
        var (schedule, time) = Make();
        schedule.MarkChecked();
        time.Advance(TimeSpan.FromHours(5) + TimeSpan.FromMinutes(59));
        Assert.False(schedule.IsDue());
        Assert.False(schedule.IsDueAfterResume());
    }

    [Fact]
    public void Is_due_after_six_hours()
    {
        var (schedule, time) = Make();
        schedule.MarkChecked();
        time.Advance(TimeSpan.FromHours(6));
        Assert.True(schedule.IsDue());
        Assert.True(schedule.IsDueAfterResume());
    }

    [Fact]
    public void Is_due_when_the_last_check_is_in_the_future()
    {
        var (schedule, time) = Make();
        schedule.LastCheckUtc = time.GetUtcNow().UtcDateTime.AddDays(1);
        Assert.True(schedule.IsDue());
    }

    [Fact]
    public void Notifies_once_per_version()
    {
        Assert.True(UpdateNotices.ShouldNotify("0.2.0", null));
        Assert.False(UpdateNotices.ShouldNotify("0.2.0", "0.2.0"));
        Assert.True(UpdateNotices.ShouldNotify("0.3.0", "0.2.0"));
        Assert.False(UpdateNotices.ShouldNotify(null, "0.2.0"));
    }
}
