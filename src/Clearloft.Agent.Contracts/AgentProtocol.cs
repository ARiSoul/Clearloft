using System.Buffers.Binary;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Clearloft.Agent.Contracts;

/// <summary>Constants and helpers for the pipe protocol between the window and the tray agent.</summary>
public static class AgentProtocol
{
    /// <summary>The protocol version.</summary>
    public const int Version = 1;

    /// <summary>The largest frame body in bytes. Larger frames are rejected.</summary>
    public const int MaxFrameBytes = 1 << 20;

    /// <summary>JSON type info for <see cref="AgentRequest"/>.</summary>
    public static JsonTypeInfo<AgentRequest> RequestInfo => AgentJsonContext.Default.AgentRequest;

    /// <summary>JSON type info for <see cref="AgentResponse"/>.</summary>
    public static JsonTypeInfo<AgentResponse> ResponseInfo => AgentJsonContext.Default.AgentResponse;

    /// <summary>The pipe name for the current user.</summary>
    public static string PipeName() => PipeName(WindowsIdentity.GetCurrent().User!.Value);

    /// <summary>The pipe name for the user with the given SID.</summary>
    public static string PipeName(string userSid) => "Clearloft.Agent." + userSid;
}

/// <summary>The commands a request can carry.</summary>
public static class AgentCommands
{
    public const string Hello = "hello";
    public const string UpdateStatus = "updateStatus";
    public const string Exit = "exit";
}

/// <summary>A request from the window to the agent.</summary>
public sealed record AgentRequest(string Command, int ProtocolVersion = AgentProtocol.Version);

/// <summary>The answer of the agent to a request.</summary>
public sealed record AgentResponse(
    bool Ok,
    int ProtocolVersion,
    string AgentVersion,
    string? AvailableVersion = null,
    DateTime? LastUpdateCheckUtc = null,
    string? Error = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AgentRequest))]
[JsonSerializable(typeof(AgentResponse))]
internal sealed partial class AgentJsonContext : JsonSerializerContext;

/// <summary>Reads and writes frames: a 4-byte little-endian length, then UTF-8 JSON.</summary>
public static class AgentFraming
{
    public static async Task WriteAsync<T>(Stream s, T value, JsonTypeInfo<T> info, CancellationToken ct)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(value, info);
        if (body.Length > AgentProtocol.MaxFrameBytes)
            throw new InvalidDataException("The frame is larger than the limit.");

        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        await s.WriteAsync(frame, ct).ConfigureAwait(false);
        await s.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<T?> ReadAsync<T>(Stream s, JsonTypeInfo<T> info, CancellationToken ct)
    {
        var prefix = new byte[4];
        await s.ReadExactlyAsync(prefix, ct).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (length < 0 || length > AgentProtocol.MaxFrameBytes)
            throw new InvalidDataException("The frame length is not valid.");

        var body = new byte[length];
        await s.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize(body, info);
    }
}
