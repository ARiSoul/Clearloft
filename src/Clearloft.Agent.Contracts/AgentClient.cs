using System.IO.Pipes;
using System.Security.Principal;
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
            // Not PipeOptions.CurrentUserOnly: it compares the pipe's owner with the token's owner, which is
            // BUILTIN\Administrators in an elevated window, so an elevated window could never reach the agent.
            // The check below compares the owner with the token's user instead.
            await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync((int)ConnectTimeout.TotalMilliseconds, ct).ConfigureAwait(false);
            if (!IsOwnedByCurrentUser(pipe))
            {
                return null;
            }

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

    /// <summary>
    /// True when the pipe was created by this user (the agent creates it with only this user's access).
    /// The owner is the creator's token owner: the user for a normal agent, BUILTIN\Administrators for an
    /// elevated creator. Both of this token's identities are accepted; another user's pipe is refused.
    /// </summary>
    internal static bool IsOwnedByCurrentUser(PipeStream pipe)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
        return owner is not null && (owner.Equals(identity.User) || owner.Equals(identity.Owner));
    }
}
