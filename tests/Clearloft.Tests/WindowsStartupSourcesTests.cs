using Clearloft.Memory.Startup;
using Clearloft.Memory.Windows;
using Microsoft.Win32;

namespace Clearloft.Tests;

/// <summary>
/// The Windows sources on a test key (<c>HKCU\Software\Clearloft.Tests\&lt;guid&gt;</c>, passed as both roots) and temp
/// folders. Nothing here writes a real Run value, StartupApproved value, shortcut or task.
/// </summary>
public sealed class WindowsStartupSourcesTests : IDisposable
{
    private const string TestsKey = @"Software\Clearloft.Tests";
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRunPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private readonly string _keyPath = TestsKey + @"\" + Guid.NewGuid().ToString("N");
    private readonly RegistryKey _root;
    private readonly TempTree _userFolder = new();
    private readonly TempTree _commonFolder = new();
    private readonly WindowsStartupSources _sources;

    public WindowsStartupSourcesTests()
    {
        _root = Registry.CurrentUser.CreateSubKey(_keyPath, writable: true);
        _sources = new WindowsStartupSources(_root, _root, _userFolder.Root, _commonFolder.Root);
    }

    public void Dispose()
    {
        _root.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);
        using (var tests = Registry.CurrentUser.OpenSubKey(TestsKey, writable: true))
        {
            if (tests is not null && tests.SubKeyCount == 0 && tests.ValueCount == 0)
            {
                Registry.CurrentUser.DeleteSubKey(TestsKey, throwOnMissingSubKey: false);
            }
        }

        _userFolder.Dispose();
        _commonFolder.Dispose();
    }

    [Fact]
    public void Run_values_are_read_with_their_commands()
    {
        using (var run = _root.CreateSubKey(RunPath, writable: true))
        {
            run.SetValue("Plain", "\"C:\\Apps\\plain.exe\" --tray", RegistryValueKind.String);
            run.SetValue("Expand", @"%ProgramFiles%\Tool\tool.exe", RegistryValueKind.ExpandString);
            run.SetValue("Number", 1, RegistryValueKind.DWord);
        }

        var values = _sources.RunValues(StartupScope.User, StartupSource.Run).OrderBy(v => v.Name).ToList();

        Assert.Equal(
            [("Expand", @"%ProgramFiles%\Tool\tool.exe"), ("Plain", "\"C:\\Apps\\plain.exe\" --tray")],
            values);
        // A test root has no 32-bit view, so Run32 reads the same path under it.
        Assert.Equal(2, _sources.RunValues(StartupScope.Machine, StartupSource.Run32).Count);
    }

    [Fact]
    public void Approved_values_are_written_and_read_back()
    {
        var location = new StartupLocation(StartupScope.User, StartupSource.Run, "A");
        var value = StartupApproved.Disabled(new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc));

        Assert.Null(_sources.ReadApproved(location));
        _sources.WriteApproved(location, value);

        Assert.Equal(value, _sources.ReadApproved(location));
        using var approved = _root.OpenSubKey(ApprovedRunPath);
        Assert.NotNull(approved);
        Assert.Equal(RegistryValueKind.Binary, approved.GetValueKind("A"));
        Assert.Equal(value, (byte[]?)approved.GetValue("A"));
    }

    [Fact]
    public void A_shortcut_gives_its_target()
    {
        var target = _userFolder.File(@"bin\app.exe", 16);
        var link = Path.Combine(_userFolder.Root, "App.lnk");
        Assert.True(ShellLink.TryCreate(link, target));

        var files = _sources.StartupFolder(StartupScope.User);

        var (fileName, targetPath) = Assert.Single(files);
        Assert.Equal("App.lnk", fileName);
        Assert.Equal(target, targetPath, ignoreCase: true);
    }

    [Fact]
    public void A_shortcut_whose_target_is_gone_has_no_target()
    {
        var target = _userFolder.File(@"bin\gone.exe", 16);
        Assert.True(ShellLink.TryCreate(Path.Combine(_userFolder.Root, "Gone.lnk"), target));
        File.Delete(target);

        var files = _sources.StartupFolder(StartupScope.User);

        Assert.Equal([("Gone.lnk", (string?)null)], files);
    }

    [Fact]
    public void A_program_in_the_folder_is_its_own_target()
    {
        var program = _commonFolder.File("tool.exe", 16);

        var files = _sources.StartupFolder(StartupScope.Machine);

        var (fileName, targetPath) = Assert.Single(files);
        Assert.Equal("tool.exe", fileName);
        Assert.Equal(program, targetPath, ignoreCase: true);
    }

    [Theory]
    [InlineData(@"\PowerToys\Autorun for me", @"C:\Apps\PowerToys.exe", true)]
    [InlineData(@"\OneDrive Startup Task", @"C:\Apps\OneDrive.exe", true)]
    [InlineData(@"\Microsoft\Windows\TextServicesFramework\MsCtfMonitor", @"C:\Windows\ctfmon.exe", false)]
    [InlineData(@"\microsoft\Office\Office Actions Server", @"C:\Apps\ActionsServer.exe", false)]
    [InlineData(@"\MicrosoftEdgeUpdateTaskMachineUA", @"C:\Apps\MicrosoftEdgeUpdate.exe", true)]
    [InlineData(@"\Vendor\Handler only", null, false)]
    [InlineData(@"\Vendor\Blank", "  ", false)]
    public void Only_logon_tasks_outside_Microsoft_with_a_program_are_listed(string path, string? executable, bool listed)
    {
        Assert.Equal(listed, LogonTasks.IsListed(path, executable));
    }

    [Theory]
    [InlineData(@"\Microsoft", true)]
    [InlineData(@"\microsoft\", true)]
    [InlineData(@"\Microsoft\Windows\Defrag", true)]
    [InlineData(@"\MicrosoftEdge", false)]
    [InlineData(@"\PowerToys", false)]
    [InlineData(@"\", false)]
    [InlineData(null, false)]
    public void The_walk_skips_the_Microsoft_folder_and_its_subfolders(string? folderPath, bool skipped)
    {
        Assert.Equal(skipped, LogonTasks.IsSkippedFolder(folderPath));
    }

    [Fact]
    public void A_file_that_is_not_a_shortcut_has_no_target()
    {
        _commonFolder.File("a.txt", 4);
        _commonFolder.File("desktop.ini", 4);

        var files = _sources.StartupFolder(StartupScope.Machine);

        Assert.Equal([("a.txt", (string?)null)], files);
    }

    [Fact]
    public void The_publisher_of_a_system_file_is_read()
    {
        var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "notepad.exe");

        Assert.Equal("Microsoft Corporation", _sources.Publisher(notepad));
        Assert.Null(_sources.Publisher(Path.Combine(_userFolder.Root, "missing.exe")));
    }

    [Fact]
    public void The_publisher_is_read_again_when_the_file_changes()
    {
        var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "notepad.exe");
        var copy = Path.Combine(_userFolder.Root, "tool.exe");
        File.Copy(notepad, copy);
        Assert.Equal("Microsoft Corporation", _sources.Publisher(copy));

        // The same file again comes from the cache; a new write time reads the file again.
        File.WriteAllBytes(copy, [0x4D, 0x5A]);
        File.SetLastWriteTimeUtc(copy, DateTime.UtcNow.AddMinutes(1));

        Assert.Null(_sources.Publisher(copy));
    }

    [Fact]
    public void Logon_tasks_can_be_read()
    {
        // Read only: nothing here depends on which tasks this machine has.
        var tasks = _sources.LogonTasks();

        Assert.All(tasks, task =>
        {
            Assert.False(string.IsNullOrWhiteSpace(task.Path));
            Assert.False(string.IsNullOrWhiteSpace(task.Name));
        });
    }
}
