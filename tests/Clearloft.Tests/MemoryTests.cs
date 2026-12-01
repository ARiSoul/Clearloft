using Clearloft.Memory;

namespace Clearloft.Tests;

public class AppGrouperTests
{
    private static ProcessMemory P(int id, string name, string? path, long privateBytes) =>
        new(id, 0, name, path, 1, privateBytes, privateBytes, TimeSpan.Zero, false);

    [Fact]
    public void Groups_processes_by_executable_path_ignoring_case()
    {
        var groups = AppGrouper.Group(
        [
            P(1, "chrome.exe", @"C:\Apps\Chrome\chrome.exe", privateBytes: 300),
            P(2, "chrome.exe", @"c:\apps\chrome\CHROME.EXE", privateBytes: 200),
            P(3, "Teams.exe", @"C:\Apps\Teams\Teams.exe", privateBytes: 400),
        ]);

        Assert.Equal(2, groups.Count);
        Assert.Equal("chrome", groups[0].DisplayName);       // largest first: 500 > 400
        Assert.Equal(500, groups[0].PrivateBytes);
        Assert.Equal(2, groups[0].Processes.Count);
        Assert.Equal(@"c:\apps\chrome\chrome.exe", groups[0].Id);
    }

    [Fact]
    public void Processes_without_a_path_are_grouped_by_name()
    {
        var groups = AppGrouper.Group([P(1, "svchost.exe", null, 10), P(2, "svchost.exe", null, 20)]);

        AppGroup group = Assert.Single(groups);
        Assert.Equal("name:svchost.exe", group.Id);
        Assert.Equal("svchost", group.DisplayName);
    }
}
