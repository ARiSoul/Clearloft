using CommunityToolkit.Mvvm.Input;

namespace Clearloft.App.ViewModels;

/// <summary>
/// Runs a scan after files were removed. A scan that runs can have read them already, so it is cancelled, and one new
/// scan starts when it has ended. Use it on one thread only. This type has no UI dependency: the tests compile it directly.
/// </summary>
/// <param name="scan">The command that scans.</param>
/// <param name="request">Gives the parameter of the new scan when it starts, or null when there is nothing to scan.</param>
public sealed class ScanRestart<T>(IAsyncRelayCommand<T> scan, Func<T?> request)
    where T : class
{
    private bool _waiting;

    /// <summary>Starts the scan. Requests that come while the old scan still ends give one new scan together.</summary>
    public async Task RequestAsync()
    {
        if (_waiting)
        {
            return;
        }

        _waiting = true;
        try
        {
            // A loop: the user can start another scan before this method continues.
            while (scan.ExecutionTask is { IsCompleted: false } running)
            {
                scan.Cancel();

                // WhenAny does not throw when the scan failed or was cancelled.
                await Task.WhenAny(running);
            }
        }
        finally
        {
            _waiting = false;
        }

        if (request() is { } next && scan.CanExecute(next))
        {
            await scan.ExecuteAsync(next);
        }
    }
}
