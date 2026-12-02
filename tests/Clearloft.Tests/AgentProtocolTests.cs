using System.Buffers.Binary;
using Clearloft.Agent.Contracts;

namespace Clearloft.Tests;

public sealed class AgentProtocolTests
{
    [Fact]
    public async Task A_request_round_trips_through_a_frame()
    {
        var stream = new MemoryStream();
        var request = new AgentRequest(AgentCommands.Hello);
        await AgentFraming.WriteAsync(stream, request, AgentProtocol.RequestInfo, CancellationToken.None);
        stream.Position = 0;
        var read = await AgentFraming.ReadAsync(stream, AgentProtocol.RequestInfo, CancellationToken.None);
        Assert.Equal(request, read);
    }

    [Fact]
    public async Task A_request_with_an_app_id_round_trips()
    {
        var stream = new MemoryStream();
        var request = new AgentRequest(AgentCommands.RestartApp, AppId: "c:\\x\\é.exe");
        await AgentFraming.WriteAsync(stream, request, AgentProtocol.RequestInfo, CancellationToken.None);
        stream.Position = 0;
        var read = await AgentFraming.ReadAsync(stream, AgentProtocol.RequestInfo, CancellationToken.None);
        Assert.Equal(request, read);
        Assert.Equal("restartApp", read!.Command);
        Assert.Equal("c:\\x\\é.exe", read.AppId);
    }

    [Fact]
    public async Task A_startup_request_round_trips()
    {
        var stream = new MemoryStream();
        var request = new AgentRequest(AgentCommands.SetStartupApp, AppId: "run:user:discord", Enable: false);
        await AgentFraming.WriteAsync(stream, request, AgentProtocol.RequestInfo, CancellationToken.None);
        stream.Position = 0;
        var read = await AgentFraming.ReadAsync(stream, AgentProtocol.RequestInfo, CancellationToken.None);
        Assert.Equal(request, read);
        Assert.Equal("setStartupApp", read!.Command);
        Assert.Equal("run:user:discord", read.AppId);
        Assert.False(read.Enable);
        Assert.Equal("refreshStartup", AgentCommands.RefreshStartup);
    }

    [Fact]
    public async Task A_response_round_trips_with_nulls()
    {
        var stream = new MemoryStream();
        var response = new AgentResponse(true, 1, "0.2.0");
        await AgentFraming.WriteAsync(stream, response, AgentProtocol.ResponseInfo, CancellationToken.None);
        stream.Position = 0;
        var read = await AgentFraming.ReadAsync(stream, AgentProtocol.ResponseInfo, CancellationToken.None);
        Assert.Equal(response, read);
        Assert.Null(read!.AvailableVersion);
    }

    [Fact]
    public async Task Rejects_a_frame_larger_than_the_limit()
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, AgentProtocol.MaxFrameBytes + 1);
        var stream = new MemoryStream(bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            AgentFraming.ReadAsync(stream, AgentProtocol.RequestInfo, CancellationToken.None));
    }

    [Fact]
    public async Task Rejects_a_truncated_frame()
    {
        var bytes = new byte[14];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, 100);
        var stream = new MemoryStream(bytes);
        await Assert.ThrowsAsync<EndOfStreamException>(() =>
            AgentFraming.ReadAsync(stream, AgentProtocol.RequestInfo, CancellationToken.None));
    }

    [Fact]
    public void The_pipe_name_carries_the_user_sid()
    {
        Assert.Equal("Clearloft.Agent.S-1-5-21-1", AgentProtocol.PipeName("S-1-5-21-1"));
    }

    [Fact]
    public void The_json_uses_camel_case()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new AgentRequest("hello"), AgentProtocol.RequestInfo);
        Assert.Contains("\"command\":\"hello\"", json);
    }

    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, true, false)]
    public void Only_a_window_that_is_not_elevated_starts_an_installed_agent(
        bool installed, bool exeExists, bool elevated, bool expected)
    {
        Assert.Equal(expected, AgentInstance.ShouldStart(installed, exeExists, elevated));
    }
}
