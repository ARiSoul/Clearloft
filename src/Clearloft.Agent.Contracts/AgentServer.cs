using System.IO.Pipes;
using System.Text.Json;

namespace Clearloft.Agent.Contracts;

/// <summary>Answers the requests the server receives. Called on a pipe thread, so it must not block.</summary>
public interface IAgentRequestHandler
{
    AgentResponse Handle(AgentRequest request);
}

/// <summary>
/// The named pipe server of the agent. It serves up to four connections at once,
/// one request then one response per connection.
/// </summary>
public sealed class AgentServer(string pipeName, string agentVersion, IAgentRequestHandler handler) : IAsyncDisposable
{
    private const int MaxConnections = 4;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan LastRetryDelay = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource _stop = new();
    private Task[] _loops = [];

    /// <summary>Starts the accept loops. Call it once.</summary>
    public void Start()
    {
        if (_loops.Length != 0)
            throw new InvalidOperationException("The server is already started.");

        var loops = new Task[MaxConnections];
        for (var i = 0; i < loops.Length; i++)
            loops[i] = Task.Run(() => AcceptLoopAsync(_stop.Token));
        _loops = loops;
    }

    private async Task AcceptLoopAsync(CancellationToken stop)
    {
        var retryDelay = FirstRetryDelay;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(
                    pipeName,
                    PipeDirection.InOut,
                    MaxConnections,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                retryDelay = FirstRetryDelay;
                await ServeAsync(pipe, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                // A client error or a pipe error must not stop the loop. Pause, longer after each failure in a
                // row (up to 5 s), so a persistent failure (for example no free pipe instance) does not spin.
                try { await Task.Delay(retryDelay, stop).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }

                retryDelay = retryDelay * 2 < LastRetryDelay ? retryDelay * 2 : LastRetryDelay;
            }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(RequestTimeout);

        AgentResponse response;
        try
        {
            var request = await AgentFraming.ReadAsync(pipe, AgentProtocol.RequestInfo, timeout.Token).ConfigureAwait(false);
            response = request is null
                ? Failure("The request is empty.")
                : IsServed(request)
                    ? Run(request)
                    : Failure($"The protocol version {request.ProtocolVersion} is not supported.");
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or IOException or JsonException)
        {
            response = Failure("The request is not valid.");
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            return; // The client sent nothing in time. Drop the connection.
        }

        try
        {
            await AgentFraming.WriteAsync(pipe, response, AgentProtocol.ResponseInfo, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException
                                      or OperationCanceledException)
        {
            // The pipe is not writable any more. Drop the connection.
        }
    }

    /// <summary>
    /// <c>hello</c> and <c>exit</c> are served whatever the version, so a window of any version can find and stop
    /// this agent. Other commands need at least this version; unknown commands go to the handler, which refuses them.
    /// </summary>
    private static bool IsServed(AgentRequest request) =>
        request.Command is AgentCommands.Hello or AgentCommands.Exit
        || request.ProtocolVersion >= AgentProtocol.Version;

    private AgentResponse Run(AgentRequest request)
    {
        try
        {
            return handler.Handle(request);
        }
        catch (Exception e)
        {
            return Failure(e.Message);
        }
    }

    private AgentResponse Failure(string error) =>
        new(false, AgentProtocol.Version, agentVersion, Error: error);

    /// <summary>Stops the accept loops. A handler that blocks does not delay the stop for long.</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        var all = Task.WhenAll(_loops);
        await Task.WhenAny(all, Task.Delay(StopTimeout)).ConfigureAwait(false);
        _stop.Dispose();
    }
}
