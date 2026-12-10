using Clearloft.App.ViewModels;
using CommunityToolkit.Mvvm.Input;

namespace Clearloft.Tests;

public sealed class ScanRestartTests
{
    private readonly List<string?> _started = [];
    private readonly List<TaskCompletionSource> _scans = [];
    private readonly List<CancellationToken> _tokens = [];
    private readonly AsyncRelayCommand<string> _scan;
    private readonly ScanRestart<string> _restart;
    private string? _next = "refresh";

    public ScanRestartTests()
    {
        _scan = new AsyncRelayCommand<string>((path, ct) =>
        {
            // Like a real scan, it ends some time after the cancel, not at once.
            _started.Add(path);
            _tokens.Add(ct);
            _scans.Add(new TaskCompletionSource());
            return _scans[^1].Task;
        });
        _restart = new ScanRestart<string>(_scan, () => _next);
    }

    [Fact]
    public void Starts_at_once_when_no_scan_runs()
    {
        _ = _restart.RequestAsync();

        Assert.Equal(["refresh"], _started);
    }

    [Fact]
    public void Does_nothing_without_a_request()
    {
        _next = null;

        Assert.True(_restart.RequestAsync().IsCompletedSuccessfully);
        Assert.Empty(_started);
    }

    [Fact]
    public async Task Cancels_the_running_scan_and_starts_only_when_it_has_ended()
    {
        _scan.Execute("first");

        _ = _restart.RequestAsync();
        Assert.True(_tokens[0].IsCancellationRequested);
        Assert.Equal(["first"], _started);

        _scans[0].SetResult();
        await StartedAsync(2);
        Assert.Equal(["first", "refresh"], _started);
        Assert.False(_tokens[1].IsCancellationRequested);
    }

    [Fact]
    public async Task Several_requests_during_one_scan_start_one_scan()
    {
        _scan.Execute("first");
        Task restart = _restart.RequestAsync();
        Assert.True(_restart.RequestAsync().IsCompletedSuccessfully);
        Assert.True(_restart.RequestAsync().IsCompletedSuccessfully);

        _scans[0].SetResult();
        await StartedAsync(2);
        _scans[1].SetResult();
        await restart.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(["first", "refresh"], _started);
    }

    [Fact]
    public async Task A_request_during_the_new_scan_restarts_that_one_too()
    {
        _scan.Execute("first");
        _ = _restart.RequestAsync();
        _scans[0].SetResult();
        await StartedAsync(2);

        _ = _restart.RequestAsync();
        Assert.True(_tokens[1].IsCancellationRequested);
        _scans[1].SetResult();
        await StartedAsync(3);

        Assert.Equal(["first", "refresh", "refresh"], _started);
    }

    [Fact]
    public async Task The_request_is_made_when_the_old_scan_has_ended()
    {
        _scan.Execute("first");
        _ = _restart.RequestAsync();

        _next = "decided at the end";
        _scans[0].SetResult();
        await StartedAsync(2);

        Assert.Equal("decided at the end", _started[1]);
    }

    private async Task StartedAsync(int count)
    {
        for (int i = 0; i < 500 && _tokens.Count < count; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Equal(count, _tokens.Count);
    }
}
