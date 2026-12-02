using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using Clearloft.Agent.Contracts;

namespace Clearloft.Tests;

public sealed class AgentPipeTests
{
    private sealed class FakeHandler(Func<AgentRequest, AgentResponse> handle) : IAgentRequestHandler
    {
        public AgentResponse Handle(AgentRequest request) => handle(request);
    }

    private static string NewPipeName() => "Clearloft.Tests." + Guid.NewGuid();

    private static readonly AgentResponse Answer = new(true, 1, "9.9.9", "1.0.0");

    [Fact]
    public async Task The_client_gets_the_handlers_answer()
    {
        var pipe = NewPipeName();
        await using var server = new AgentServer(pipe, "9.9.9", new FakeHandler(_ => Answer));
        server.Start();

        var response = await new AgentClient(pipe).SendAsync(AgentCommands.UpdateStatus, TestContext.Current.CancellationToken);

        Assert.Equal(Answer, response);
    }

    [Fact]
    public async Task The_agents_pipe_is_owned_by_this_user()
    {
        // The client checks the owner against the token's user, so an elevated window (whose token owner is
        // BUILTIN\Administrators) still reaches the agent of the same user.
        var name = NewPipeName();
        await using var server = new AgentServer(name, "9.9.9", new FakeHandler(_ => Answer));
        server.Start();

        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(2000, TestContext.Current.CancellationToken);

        Assert.True(AgentClient.IsOwnedByCurrentUser(pipe));
    }

    [Fact]
    public async Task The_client_reports_an_older_protocol_version()
    {
        var pipe = NewPipeName();
        await using var server = new AgentServer(pipe, "0.1.0", new FakeHandler(_ => new AgentResponse(true, 0, "0.1.0")));
        server.Start();

        var response = await new AgentClient(pipe).SendAsync(AgentCommands.Hello, TestContext.Current.CancellationToken);

        Assert.NotNull(response);
        Assert.Equal(0, response.ProtocolVersion);
    }

    [Fact]
    public async Task The_client_returns_null_when_no_agent_runs()
    {
        var watch = Stopwatch.StartNew();
        var response = await new AgentClient(NewPipeName()).SendAsync(AgentCommands.Hello, TestContext.Current.CancellationToken);
        watch.Stop();

        Assert.Null(response);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1.5), $"Took {watch.Elapsed}.");
    }

    [Fact]
    public async Task The_client_returns_null_when_the_agent_hangs()
    {
        var pipe = NewPipeName();
        await using var server = new AgentServer(pipe, "9.9.9", new FakeHandler(_ =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(10));
            return Answer;
        }));
        server.Start();

        var watch = Stopwatch.StartNew();
        var response = await new AgentClient(pipe).SendAsync(AgentCommands.Hello, TestContext.Current.CancellationToken);
        watch.Stop();

        Assert.Null(response);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"Took {watch.Elapsed}.");
    }

    [Fact]
    public async Task The_server_survives_a_malformed_frame()
    {
        var pipe = NewPipeName();
        await using var server = new AgentServer(pipe, "9.9.9", new FakeHandler(_ => Answer));
        server.Start();

        await using (var raw = new NamedPipeClientStream(".", pipe, PipeDirection.InOut,
                         PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await raw.ConnectAsync(2000, TestContext.Current.CancellationToken);
            var prefix = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(prefix, 0x7FFFFFFF);
            await raw.WriteAsync(prefix, TestContext.Current.CancellationToken);
            await raw.FlushAsync(TestContext.Current.CancellationToken);
        }

        var response = await new AgentClient(pipe).SendAsync(AgentCommands.Hello, TestContext.Current.CancellationToken);

        Assert.Equal(Answer, response);
    }

    [Fact]
    public async Task The_server_answers_several_clients_in_turn()
    {
        var pipe = NewPipeName();
        await using var server = new AgentServer(pipe, "9.9.9", new FakeHandler(_ => Answer));
        server.Start();
        var client = new AgentClient(pipe);

        for (var i = 0; i < 20; i++)
            Assert.Equal(Answer, await client.SendAsync(AgentCommands.Hello, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_server_reuses_its_pipe_instances()
    {
        var pipe = NewPipeName();
        await using var server = new AgentServer(pipe, "9.9.9", new FakeHandler(_ => Answer));
        server.Start();
        var client = new AgentClient(pipe);

        for (var i = 0; i < 20; i++)
            Assert.Equal(Answer, await client.SendAsync(AgentCommands.Hello, TestContext.Current.CancellationToken));

        // One instance per accept loop, plus one for each failed connection (none here).
        Assert.InRange(server.InstancesCreated, 1, 4 + server.ConnectionErrors);
    }

    /// <summary>Sends one request with the given protocol version, as a window of another version would.</summary>
    private static async Task<AgentResponse?> SendRawAsync(string pipe, AgentRequest request)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var raw = new NamedPipeClientStream(".", pipe, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await raw.ConnectAsync(2000, ct);
        await AgentFraming.WriteAsync(raw, request, AgentProtocol.RequestInfo, ct);
        return await AgentFraming.ReadAsync(raw, AgentProtocol.ResponseInfo, ct);
    }

    [Fact]
    public async Task Exit_is_honoured_from_a_newer_protocol_version()
    {
        var pipe = NewPipeName();
        var commands = new List<string>();
        await using var server = new AgentServer(pipe, "9.9.9", new FakeHandler(request =>
        {
            lock (commands)
                commands.Add(request.Command);
            return new AgentResponse(true, AgentProtocol.Version, "9.9.9");
        }));
        server.Start();

        var response = await SendRawAsync(pipe, new AgentRequest(AgentCommands.Exit, ProtocolVersion: 2));

        Assert.NotNull(response);
        Assert.True(response.Ok);
        Assert.Equal([AgentCommands.Exit], commands);
    }

    [Fact]
    public async Task Hello_answers_any_protocol_version()
    {
        var pipe = NewPipeName();
        await using var server = new AgentServer(pipe, "9.9.9", new FakeHandler(_ => Answer));
        server.Start();

        foreach (var version in new[] { 0, 2, 99 })
        {
            var response = await SendRawAsync(pipe, new AgentRequest(AgentCommands.Hello, version));

            Assert.NotNull(response);
            Assert.True(response.Ok);
            Assert.Equal(AgentProtocol.Version, response.ProtocolVersion);
        }
    }

    [Fact]
    public async Task Another_command_from_an_older_protocol_version_is_refused()
    {
        var pipe = NewPipeName();
        var calls = 0;
        await using var server = new AgentServer(pipe, "9.9.9", new FakeHandler(_ =>
        {
            Interlocked.Increment(ref calls);
            return Answer;
        }));
        server.Start();

        var response = await SendRawAsync(pipe, new AgentRequest(AgentCommands.UpdateStatus, ProtocolVersion: 0));

        Assert.NotNull(response);
        Assert.False(response.Ok);
        Assert.Equal(AgentProtocol.Version, response.ProtocolVersion);
        Assert.Equal("9.9.9", response.AgentVersion);
        Assert.NotNull(response.Error);
        Assert.Equal(0, calls);
    }
}
