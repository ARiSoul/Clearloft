using Clearloft.Agent.Contracts;

namespace Clearloft.Tests;

public sealed class MemoryActionsTests
{
    private sealed class FakeHandler(Func<AgentRequest, AgentResponse> handle) : IAgentRequestHandler
    {
        public AgentResponse Handle(AgentRequest request) => handle(request);
    }

    private static string NewPipeName() => "Clearloft.Tests." + Guid.NewGuid();

    [Fact]
    public async Task Set_focus_sends_the_value_and_returns_the_status()
    {
        var pipe = NewPipeName();
        AgentRequest? seen = null;
        var status = new FocusStatus(FocusPhase.On, 3, 1, ["Admin app"], null);
        await using var server = new AgentServer(pipe, "9.9.9", new FakeHandler(request =>
        {
            seen = request;
            return new AgentResponse(true, AgentProtocol.Version, "9.9.9", Focus: status);
        }));
        server.Start();

        var result = await new MemoryActions(new AgentClient(pipe)).SetFocusAsync(true, TestContext.Current.CancellationToken);

        Assert.NotNull(seen);
        Assert.Equal(AgentCommands.SetFocus, seen.Command);
        Assert.True(seen.Enable);
        Assert.NotNull(result);
        Assert.Equal(FocusPhase.On, result.Phase);
        Assert.Equal(3, result.Changed);
        Assert.Equal(["Admin app"], result.NotChangedApps);
    }

    [Fact]
    public async Task Restart_sends_the_app_id()
    {
        var pipe = NewPipeName();
        AgentRequest? seen = null;
        await using var server = new AgentServer(pipe, "9.9.9", new FakeHandler(request =>
        {
            seen = request;
            return new AgentResponse(true, AgentProtocol.Version, "9.9.9");
        }));
        server.Start();

        var ok = await new MemoryActions(new AgentClient(pipe)).RestartAsync("c:\\a\\b.exe", TestContext.Current.CancellationToken);

        Assert.True(ok);
        Assert.NotNull(seen);
        Assert.Equal(AgentCommands.RestartApp, seen.Command);
        Assert.Equal("c:\\a\\b.exe", seen.AppId);
    }

    [Fact]
    public async Task Set_startup_app_sends_the_id_and_the_value()
    {
        var pipe = NewPipeName();
        var seen = new List<AgentRequest>();
        await using var server = new AgentServer(pipe, "9.9.9", new FakeHandler(request =>
        {
            seen.Add(request);
            return new AgentResponse(true, AgentProtocol.Version, "9.9.9");
        }));
        server.Start();
        var actions = new MemoryActions(new AgentClient(pipe));

        var ok = await actions.SetStartupAppAsync("run:user:discord", false, TestContext.Current.CancellationToken);
        var refreshed = await actions.RefreshStartupAsync(TestContext.Current.CancellationToken);

        Assert.True(ok);
        Assert.True(refreshed);
        Assert.Equal(2, seen.Count);
        Assert.Equal(AgentCommands.SetStartupApp, seen[0].Command);
        Assert.Equal("run:user:discord", seen[0].AppId);
        Assert.False(seen[0].Enable);
        Assert.Equal(AgentCommands.RefreshStartup, seen[1].Command);
    }

    [Fact]
    public async Task A_missing_agent_gives_false_and_null()
    {
        var actions = new MemoryActions(new AgentClient(NewPipeName()));

        Assert.False(await actions.RestartAsync("c:\\a\\b.exe", TestContext.Current.CancellationToken));
        Assert.Null(await actions.SetFocusAsync(true, TestContext.Current.CancellationToken));
    }
}
