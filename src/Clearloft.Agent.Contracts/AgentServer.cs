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

    /// <summary>Takes the bytes read while the server waits for a client to close; shared, as they are never used.</summary>
    private static readonly byte[] DrainBuffer = new byte[1];

    private readonly CancellationTokenSource _stop = new();
    private Task[] _loops = [];
    private int _instancesCreated;
    private int _connectionErrors;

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

    /// <summary>How many pipe instances the server has made: one per accept loop, plus one after each failed connection.</summary>
    internal int InstancesCreated => Volatile.Read(ref _instancesCreated);

    /// <summary>How many connections failed with a pipe error, so that their instance was made again.</summary>
    internal int ConnectionErrors => Volatile.Read(ref _connectionErrors);

    /// <summary>
    /// Serves one connection after another on the same pipe instance: <c>Disconnect</c> and wait again. Only an error
    /// makes a new instance, so a client every 2 seconds does not allocate a pipe (and its buffers) each time.
    /// </summary>
    private async Task AcceptLoopAsync(CancellationToken stop)
    {
        var retryDelay = FirstRetryDelay;
        NamedPipeServerStream? pipe = null;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    if (pipe is null)
                    {
                        pipe = new NamedPipeServerStream(
                            pipeName,
                            PipeDirection.InOut,
                            MaxConnections,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                        Interlocked.Increment(ref _instancesCreated);
                    }

                    await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                    retryDelay = FirstRetryDelay;
                    await ServeAsync(pipe, stop).ConfigureAwait(false);
                    pipe.Disconnect();
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception)
                {
                    // A client error or a pipe error must not stop the loop. Make the instance again, and pause, longer
                    // after each failure in a row (up to 5 s), so a persistent failure (for example no free pipe
                    // instance) does not spin.
                    Interlocked.Increment(ref _connectionErrors);
                    if (pipe is not null)
                    {
                        await pipe.DisposeAsync().ConfigureAwait(false);
                        pipe = null;
                    }

                    try { await Task.Delay(retryDelay, stop).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }

                    retryDelay = retryDelay * 2 < LastRetryDelay ? retryDelay * 2 : LastRetryDelay;
                }
            }
        }
        finally
        {
            if (pipe is not null)
                await pipe.DisposeAsync().ConfigureAwait(false);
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

            // Disconnect discards what the client has not read yet: wait until it has read the answer and closed its
            // end (a read then returns 0 or fails). The bytes read here are ignored; one request per connection.
            while (await pipe.ReadAsync(DrainBuffer, timeout.Token).ConfigureAwait(false) > 0)
            {
            }
        }
        catch (Exception e) when ((e is IOException or ObjectDisposedException or InvalidOperationException
                                       or OperationCanceledException) && !stop.IsCancellationRequested)
        {
            // The pipe is not writable any more, or the client closed or kept it open too long. Drop the connection.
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
