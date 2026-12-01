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
}
