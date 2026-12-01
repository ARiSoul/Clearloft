namespace Clearloft.Updates;

/// <summary>Decides when the next update check is due: every 6 hours, and after a resume from sleep.</summary>
public sealed class UpdateCheckSchedule(TimeProvider time)
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    public DateTime? LastCheckUtc { get; set; }

    /// <summary>True when never checked, when the last check is 6 hours old or more, or when it lies in the future.</summary>
    public bool IsDue()
    {
        if (LastCheckUtc is not { } last)
        {
            return true;
        }

        TimeSpan age = time.GetUtcNow().UtcDateTime - last;
        return age >= Interval || age < TimeSpan.Zero;
    }

    /// <summary>The same rule as <see cref="IsDue"/>, named for the resume call site.</summary>
    public bool IsDueAfterResume() => IsDue();

    public void MarkChecked() => LastCheckUtc = time.GetUtcNow().UtcDateTime;
}

public static class UpdateNotices
{
    /// <summary>True when a version is available and it is not the one already notified.</summary>
    public static bool ShouldNotify(string? availableVersion, string? lastNotifiedVersion) =>
        availableVersion is not null
        && !string.Equals(availableVersion, lastNotifiedVersion, StringComparison.OrdinalIgnoreCase);
}
