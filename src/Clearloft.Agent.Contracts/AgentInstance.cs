namespace Clearloft.Agent.Contracts;

/// <summary>Helpers for the single-instance mutex of the agent.</summary>
public static class AgentInstance
{
    /// <summary>The name of the mutex that the running agent owns.</summary>
    public const string MutexName = @"Local\Clearloft.Agent";

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// True when a window may start the agent: only an installed copy whose agent exe is there, and never from an
    /// elevated window, whose child would inherit the administrator token.
    /// </summary>
    public static bool ShouldStart(bool installed, bool exeExists, bool elevated) => installed && exeExists && !elevated;

    /// <summary>True when an agent is running.</summary>
    public static bool IsRunning() => IsRunning(MutexName);

    /// <summary>Waits until the agent has exited. Returns false when the timeout passes first.</summary>
    public static Task<bool> WaitForExitAsync(TimeSpan timeout, CancellationToken ct = default) =>
        WaitForExitAsync(MutexName, timeout, ct);

    internal static bool IsRunning(string mutexName)
    {
        try
        {
            if (!Mutex.TryOpenExisting(mutexName, out var mutex))
            {
                return false;
            }

            mutex.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // The mutex exists but its access list denies us (for example an elevated owner).
            return true;
        }
    }

    internal static async Task<bool> WaitForExitAsync(string mutexName, TimeSpan timeout, CancellationToken ct = default)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsRunning(mutexName))
            {
                return true;
            }

            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero)
            {
                return false;
            }

            await Task.Delay(left < PollInterval ? left : PollInterval, ct);
        }
    }
}
