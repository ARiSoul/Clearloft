using Clearloft.Memory.Startup;

namespace Clearloft.Tests;

public sealed class StartupApprovedTests
{
    [Fact]
    public void A_missing_or_short_value_is_enabled()
    {
        Assert.True(StartupApproved.IsEnabled(null));
        Assert.True(StartupApproved.IsEnabled([]));
        Assert.True(StartupApproved.IsEnabled([0x03]));
    }

    [Fact]
    public void An_odd_first_byte_is_disabled()
    {
        Assert.False(StartupApproved.IsEnabled(Twelve(0x03)));
        Assert.False(StartupApproved.IsEnabled(Twelve(0x07)));
        Assert.True(StartupApproved.IsEnabled(Twelve(0x02)));
        Assert.True(StartupApproved.IsEnabled(Twelve(0x06)));
    }

    [Fact]
    public void Disabled_writes_03_and_the_time()
    {
        var time = new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Utc);

        var value = StartupApproved.Disabled(time);

        Assert.Equal(12, value.Length);
        Assert.Equal(new byte[] { 0x03, 0, 0, 0 }, value[..4]);
        Assert.Equal(BitConverter.GetBytes(time.ToFileTimeUtc()), value[4..]);
        Assert.False(StartupApproved.IsEnabled(value));
    }

    [Fact]
    public void Enabled_writes_02_and_zeros()
    {
        var value = StartupApproved.Enabled();

        Assert.Equal(Twelve(0x02), value);
        Assert.True(StartupApproved.IsEnabled(value));
    }

    private static byte[] Twelve(byte first)
    {
        var value = new byte[12];
        value[0] = first;
        return value;
    }
}
