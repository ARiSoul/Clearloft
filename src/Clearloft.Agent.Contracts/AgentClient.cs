using System.IO.Pipes;
using System.Text.Json;

namespace Clearloft.Agent.Contracts;

/// <summary>Sends one request to the agent over the named pipe.</summary>
public sealed class AgentClient(string pipeName)
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Sends the command and returns the answer. Returns null when no agent answers in time
    /// or the pipe breaks. Throws only when <paramref name="ct"/> is cancelled.
    /// </summary>
    public Task<AgentResponse?> SendAsync(string command, CancellationToken ct = default) =>
        SendAsync(new AgentRequest(command), ct);

    /// <summary>Sends the request. The answer and the failures are as for the command overload.</summary>
    public async Task<AgentResponse?> SendAsync(AgentRequest request, CancellationToken ct = default)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(
                ".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync((int)ConnectTimeout.TotalMilliseconds, ct).ConfigureAwait(false);

            using var reply = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reply.CancelAfter(ReplyTimeout);

            await AgentFraming.WriteAsync(pipe, request, AgentProtocol.RequestInfo, reply.Token)
                .ConfigureAwait(false);
            return await AgentFraming.ReadAsync(pipe, AgentProtocol.ResponseInfo, reply.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception e) when (e is TimeoutException or IOException or InvalidDataException
                                      or EndOfStreamException or JsonException or UnauthorizedAccessException
                                      or ObjectDisposedException)
        {
            return null;
        }
    }
}
