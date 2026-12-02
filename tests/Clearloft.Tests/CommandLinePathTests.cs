using Clearloft.Memory.Startup;

namespace Clearloft.Tests;

public sealed class CommandLinePathTests
{
    [Fact]
    public void A_quoted_path_with_arguments_gives_the_path()
    {
        var path = CommandLinePath.Executable("\"C:\\Program Files\\A\\a.exe\" --min", _ => false);

        Assert.Equal("C:\\Program Files\\A\\a.exe", path);
    }

    [Fact]
    public void An_unquoted_path_with_spaces_is_found_by_its_exe()
    {
        const string exe = "C:\\Program Files\\Vendor\\app.exe";

        var path = CommandLinePath.Executable(exe + " --min", p => p == exe);

        Assert.Equal(exe, path);
    }

    [Fact]
    public void Environment_variables_are_expanded()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var path = CommandLinePath.Executable("%LOCALAPPDATA%\\X\\x.exe", _ => true);

        Assert.Equal(local + "\\X\\x.exe", path);
    }

    [Fact]
    public void A_command_with_no_exe_gives_the_first_token()
    {
        var path = CommandLinePath.Executable("rundll32 shell32.dll,Control_RunDLL", _ => false);

        Assert.Equal("rundll32", path);
    }

    [Fact]
    public void An_empty_command_gives_null()
    {
        Assert.Null(CommandLinePath.Executable("  ", _ => true));
    }
}
