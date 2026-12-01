namespace Clearloft.Agent;

/// <summary>
/// Keeps the 2-second sampling while the Memory view asks for snapshots. Each request renews it; it ends
/// <see cref="Length"/> after the last renewal. Thread-safe: <see cref="Renew"/> runs on a pipe thread.
/// </summary>
internal sealed class ViewLease(TimeProvider time)
{
    /// <summary>How long one renewal keeps the lease active.</summary>
    public static readonly TimeSpan Length = TimeSpan.FromSeconds(6);

    /// <summary>The UTC ticks of the last renewal; 0 before the first one.</summary>
    private long _renewedTicks;

    /// <summary>True while less than <see cref="Length"/> has passed since the last renewal.</summary>
    public bool IsActive
    {
        get
        {
            long renewed = Volatile.Read(ref _renewedTicks);
            return renewed != 0 && time.GetUtcNow().UtcTicks - renewed < Length.Ticks;
        }
    }

    /// <summary>Starts the lease again from now.</summary>
    public void Renew() => Interlocked.Exchange(ref _renewedTicks, time.GetUtcNow().UtcTicks);
}
