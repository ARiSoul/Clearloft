using System.Buffers.Binary;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Clearloft.Memory;
using Clearloft.Memory.Startup;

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
    public const string MemorySnapshot = "memorySnapshot";
    public const string SetFocus = "setFocus";
    public const string RestartApp = "restartApp";
    public const string EndAndRestartApp = "endAndRestartApp";
    public const string SetStartupApp = "setStartupApp";
    public const string RefreshStartup = "refreshStartup";
}

/// <summary>A request from the window to the agent.</summary>
/// <param name="AppId">The app group id from the last snapshot, for the app commands; the startup entry id for <see cref="AgentCommands.SetStartupApp"/>.</param>
/// <param name="Enable">True or false for <see cref="AgentCommands.SetFocus"/> and <see cref="AgentCommands.SetStartupApp"/>.</param>
public sealed record AgentRequest(
    string Command,
    int ProtocolVersion = AgentProtocol.Version,
    string? AppId = null,
    bool? Enable = null);

/// <summary>The answer of the agent to a request.</summary>
public sealed record AgentResponse(
    bool Ok,
    int ProtocolVersion,
    string AgentVersion,
    string? AvailableVersion = null,
    DateTime? LastUpdateCheckUtc = null,
    string? Error = null,
    MemoryView? Memory = null,
    FocusStatus? Focus = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
    Converters = [typeof(CamelCaseEnumConverter<MemoryWarningKind>), typeof(CamelCaseEnumConverter<FocusPhase>), typeof(CamelCaseEnumConverter<AppActionPhase>),
        typeof(CamelCaseEnumConverter<StartupScope>), typeof(CamelCaseEnumConverter<StartupSource>)])]
[JsonSerializable(typeof(FocusStatus))]
[JsonSerializable(typeof(FocusEffect))]
[JsonSerializable(typeof(AppActionStatus))]
[JsonSerializable(typeof(FocusPhase))]
[JsonSerializable(typeof(AppActionPhase))]
[JsonSerializable(typeof(AgentRequest))]
[JsonSerializable(typeof(AgentResponse))]
[JsonSerializable(typeof(MemoryView))]
[JsonSerializable(typeof(AppMemoryView))]
[JsonSerializable(typeof(SystemMemory))]
[JsonSerializable(typeof(MemoryWarning))]
[JsonSerializable(typeof(MemoryWarningKind))]
[JsonSerializable(typeof(LeakTrend))]
[JsonSerializable(typeof(long[]))]
[JsonSerializable(typeof(StartupAppView))]
[JsonSerializable(typeof(StartupScope))]
[JsonSerializable(typeof(StartupSource))]
[JsonSerializable(typeof(IReadOnlyList<StartupAppView>))]
internal sealed partial class AgentJsonContext : JsonSerializerContext;

/// <summary>Writes an enum as a camelCase string (the built-in string converter keeps the member names as they are).</summary>
internal sealed class CamelCaseEnumConverter<TEnum>() : JsonStringEnumConverter<TEnum>(JsonNamingPolicy.CamelCase)
    where TEnum : struct, Enum;

/// <summary>Reads and writes frames: a 4-byte little-endian length, then UTF-8 JSON.</summary>
public static class AgentFraming
{
    public static async Task WriteAsync<T>(Stream s, T value, JsonTypeInfo<T> info, CancellationToken ct)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(value, info);
        if (body.Length > AgentProtocol.MaxFrameBytes)
            throw new InvalidDataException("The frame is larger than the limit.");

        // The length prefix, then the body: two writes, so the body is not copied into a frame (the pipe is in byte mode).
        var prefix = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, body.Length);
        await s.WriteAsync(prefix, ct).ConfigureAwait(false);
        await s.WriteAsync(body, ct).ConfigureAwait(false);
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
