using Clearloft.Agent.Contracts;

namespace Clearloft.Tests;

public sealed class AgentStartupTests
{
    private const string AgentPath = @"C:\Apps\Clearloft\current\Clearloft.Agent.exe";

    private sealed class FakeRunKey : IRunKey
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? Get(string name) => Values.GetValueOrDefault(name);

        public void Set(string name, string value) => Values[name] = value;

        public void Delete(string name) => Values.Remove(name);
    }

    [Fact]
    public void Enable_writes_the_quoted_agent_path()
    {
        var key = new FakeRunKey();
        var startup = new AgentStartup(key, AgentPath);

        startup.Enable();

        Assert.Equal("\"" + AgentPath + "\"", key.Get("Clearloft"));
        Assert.True(startup.IsEnabled);
    }

    [Fact]
    public void Is_enabled_only_for_this_agent_path()
    {
        var key = new FakeRunKey();
        key.Set("Clearloft", "\"D:\\Other\\Clearloft.Agent.exe\"");

        Assert.False(new AgentStartup(key, AgentPath).IsEnabled);
    }

    [Fact]
    public void Disable_removes_the_value_and_tolerates_absence()
    {
        var key = new FakeRunKey();
        var startup = new AgentStartup(key, AgentPath);
        startup.Enable();

        startup.Disable();
        startup.Disable();

        Assert.Null(key.Get("Clearloft"));
    }

    [Fact]
    public void Disable_leaves_a_value_for_another_path()
    {
        var key = new FakeRunKey();
        var other = "\"D:\\Other\\Clearloft.Agent.exe\"";
        key.Set("Clearloft", other);

        new AgentStartup(key, AgentPath).Disable();

        Assert.Equal(other, key.Get("Clearloft"));
    }

    private static string NewMutexName() => @"Local\Clearloft.Tests." + Guid.NewGuid();

    [Fact]
    public async Task Wait_for_exit_returns_true_once_the_mutex_is_gone()
    {
        var name = NewMutexName();
        var created = new TaskCompletionSource();
        var owner = Task.Run(async () =>
        {
            using var mutex = new Mutex(false, name);
            created.SetResult();
            await Task.Delay(300, TestContext.Current.CancellationToken);
        }, TestContext.Current.CancellationToken);
        await created.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True(AgentInstance.IsRunning(name));

        var started = DateTime.UtcNow;
        var gone = await AgentInstance.WaitForExitAsync(name, TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        await owner;

        Assert.True(gone);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(2));
        Assert.False(AgentInstance.IsRunning(name));
    }

    [Fact]
    public async Task Wait_for_exit_returns_false_on_timeout()
    {
        var name = NewMutexName();
        var created = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var owner = Task.Run(async () =>
        {
            using var mutex = new Mutex(false, name);
            created.SetResult();
            await release.Task.WaitAsync(TestContext.Current.CancellationToken);
        }, TestContext.Current.CancellationToken);
        await created.Task.WaitAsync(TestContext.Current.CancellationToken);

        var gone = await AgentInstance.WaitForExitAsync(name, TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
        release.SetResult();
        await owner;

        Assert.False(gone);
    }

    [Fact]
    public void An_unquoted_path_value_counts_as_enabled_and_Disable_removes_it()
    {
        var key = new FakeRunKey();
        key.Set("Clearloft", AgentPath.ToUpperInvariant());
        var startup = new AgentStartup(key, AgentPath);

        Assert.True(startup.IsEnabled);
        startup.Disable();

        Assert.Null(key.Get("Clearloft"));
    }

    [Fact]
    public async Task Wait_for_exit_returns_true_at_once_when_no_mutex_exists()
    {
        var gone = await AgentInstance.WaitForExitAsync(NewMutexName(), TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.True(gone);
    }

    [Fact]
    public async Task Wait_for_exit_throws_when_cancelled()
    {
        var name = NewMutexName();
        var created = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var owner = Task.Run(async () =>
        {
            using var mutex = new Mutex(false, name);
            created.SetResult();
            await release.Task.WaitAsync(TestContext.Current.CancellationToken);
        }, TestContext.Current.CancellationToken);
        await created.Task.WaitAsync(TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => AgentInstance.WaitForExitAsync(name, TimeSpan.FromSeconds(5), cts.Token));

        release.SetResult();
        await owner;
    }
}
