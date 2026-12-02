using Clearloft.Agent.Contracts;

namespace Clearloft.Tests;

public sealed class LaunchArgumentsTests
{
    [Fact]
    public void Round_trips_an_app_id_with_spaces_and_quotes()
    {
        const string id = "c:\\program files\\a \"b\"\\x.exe";
        IReadOnlyList<string> parts = LaunchArguments.Split(LaunchArguments.ForMemory(id));
        Assert.Equal(LaunchArguments.Memory, parts[0]);
        Assert.Equal(id, LaunchArguments.MemoryAppId(parts));
    }

    [Fact]
    public void Round_trips_an_app_id_that_ends_with_backslashes()
    {
        const string id = "c:\\dir with space\\\\";
        Assert.Equal(id, LaunchArguments.MemoryAppId(LaunchArguments.Split(LaunchArguments.ForMemory(id))));
    }

    [Fact]
    public void Splits_like_windows()
    {
        Assert.Equal(["a", "b c", "d\"e"], LaunchArguments.Split("a \"b c\" d\\\"e"));
        Assert.Equal(["a\\", "b"], LaunchArguments.Split("\"a\\\\\" b"));
        Assert.Equal(["a\\\\b", "c"], LaunchArguments.Split("a\\\\b  c"));
        Assert.Equal(["a\"b"], LaunchArguments.Split("\"a\"\"b\""));
        Assert.Empty(LaunchArguments.Split("   "));
    }

    [Fact]
    public void No_memory_argument_gives_null()
    {
        Assert.Null(LaunchArguments.MemoryAppId(["--scan", "C:\\"]));
        Assert.Null(LaunchArguments.MemoryAppId(["--memory"]));
    }

    [Fact]
    public void Drops_the_program_path_when_it_comes_first()
    {
        const string program = @"C:\Apps\Clearloft\Clearloft.exe";
        IReadOnlyList<string> redirected = LaunchArguments.Split(@"""c:\apps\clearloft\CLEARLOFT.exe"" --memory ""c:\a b.exe""");

        Assert.Equal(["--memory", @"c:\a b.exe"], LaunchArguments.WithoutProgram(redirected, program));
        Assert.Equal(["--memory", "x"], LaunchArguments.WithoutProgram(["--memory", "x"], program));
        Assert.Equal(["--memory", program], LaunchArguments.WithoutProgram(["--memory", program], program));
        Assert.Empty(LaunchArguments.WithoutProgram([], program));
        Assert.Equal([program], LaunchArguments.WithoutProgram([program], null));
    }
}
