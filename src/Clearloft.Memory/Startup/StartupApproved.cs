namespace Clearloft.Memory.Startup;

/// <summary>The 12-byte <c>StartupApproved</c> value that Task Manager uses to turn a startup entry on or off.</summary>
public static class StartupApproved
{
    public const int Length = 12;

    private const byte EnabledMarker = 0x02;
    private const byte DisabledMarker = 0x03;
    private const int TimeOffset = 4;

    /// <summary>An odd first byte means off. A missing or short value means on.</summary>
    public static bool IsEnabled(byte[]? value) => value is null || value.Length < Length || (value[0] & 1) == 0;

    public static byte[] Enabled()
    {
        var value = new byte[Length];
        value[0] = EnabledMarker;
        return value;
    }

    public static byte[] Disabled(DateTime utcNow)
    {
        var value = new byte[Length];
        value[0] = DisabledMarker;
        BitConverter.TryWriteBytes(value.AsSpan(TimeOffset), utcNow.ToFileTimeUtc());
        return value;
    }
}
