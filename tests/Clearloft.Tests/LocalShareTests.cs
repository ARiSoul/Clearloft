using Clearloft.Cleanup;
using Clearloft.Core;

namespace Clearloft.Tests;

/// <summary>
/// A share on this computer, such as \\localhost\C$\Windows, leads to a local folder that the checks by drive path
/// cannot see. Clearloft never removes through one.
/// </summary>
public sealed class LocalShareTests
{
    [Theory]
    [InlineData(@"\\localhost\C$\Windows\System32")]
    [InlineData(@"\\LOCALHOST\ADMIN$\Temp")]
    [InlineData(@"\\127.0.0.1\C$\Users\me")]
    [InlineData(@"\\MYPC\Users\me\Downloads\old.zip")]
    [InlineData(@"\\mypc.home.lan\share\x")]
    [InlineData(@"\\.\C:\x")]
    [InlineData(@"\\localhost$NOCSC$\C$\Windows\System32")]
    [InlineData(@"\\server$nocsc$\share\x")]
    [InlineData(@"\\server@SSL@443\DavWWWRoot\x")]
    [InlineData(@"\\localhost.\C$\Windows")]
    [InlineData(@"\\MYPC.\Users\me")]
    [InlineData(@"\\\localhost\C$\x")]
    public void Refuses_a_share_on_this_computer(string path)
    {
        var planner = new CleanupPlanner(new FakeEnvironment());

        Assert.False(planner.IsSafeTarget(path, TargetPolicy.UserChoice));
        Assert.False(planner.IsSafeTarget(path));
    }

    [Theory]
    [InlineData(@"\\server\share\cache")]
    [InlineData(@"\\10.0.0.9\data\old.zip")]
    public void Allows_a_share_on_another_computer(string path) =>
        Assert.True(new CleanupPlanner(new FakeEnvironment()).IsSafeTarget(path, TargetPolicy.UserChoice));

    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("127.1.2.3")]
    [InlineData("::1")]
    [InlineData("0--1.ipv6-literal.net")]
    [InlineData("0--1S10.ipv6-literal.net")]
    [InlineData("0--1s10.IPV6-LITERAL.NET")]
    [InlineData("2130706433")]
    [InlineData("0.0.0.0")]
    [InlineData(".")]
    public void The_system_knows_loopback_names(string host) =>
        Assert.True(new SystemCleanupEnvironment().IsThisComputer(host));

    [Fact]
    public void The_system_knows_its_own_name() =>
        Assert.True(new SystemCleanupEnvironment().IsThisComputer(Environment.MachineName.ToLowerInvariant()));

    [Theory]
    [InlineData("192.0.2.44")] // TEST-NET-1: never a local address.
    [InlineData("server-that-is-not-this-one")]
    public void The_system_does_not_take_other_computers_for_itself(string host) =>
        Assert.False(new SystemCleanupEnvironment().IsThisComputer(host));

    [Theory]
    [InlineData(@"C:\a\b.txt", @"C:\a\b.txt", true)]
    [InlineData(@"C:\a\twin.", @"C:\a", false)]
    [InlineData(@"C:\a\twin \b.txt", @"C:\a", false)]
    [InlineData(@"C:\a.\b\c", @"C:\", false)]
    [InlineData(@"\\server\share\x.", @"\\server\share", false)]
    public void Explorer_never_gets_a_name_it_would_trim(string path, string expected, bool select)
    {
        (string target, bool selectItem) = ExactPath.ForExplorer(path);

        Assert.Equal(expected, target);
        Assert.Equal(select, selectItem);
    }
}
