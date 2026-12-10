using System.IO.Enumeration;
using System.Text;
using Clearloft.Cleanup;

namespace Clearloft.Tests;

/// <summary>A fixed machine: user "me" on drive C:, with files only where a test says so.</summary>
internal sealed class FakeEnvironment : ICleanupEnvironment
{
    public const string LocalAppData = @"C:\Users\me\AppData\Local";

    private readonly Dictionary<string, string> _variables = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SystemDrive"] = "C:",
        ["WINDIR"] = @"C:\Windows",
        ["ProgramFiles"] = @"C:\Program Files",
        ["ProgramFiles(x86)"] = @"C:\Program Files (x86)",
        ["ProgramData"] = @"C:\ProgramData",
        ["USERPROFILE"] = @"C:\Users\me",
        ["APPDATA"] = @"C:\Users\me\AppData\Roaming",
        ["LOCALAPPDATA"] = LocalAppData,
    };

    private readonly Dictionary<string, string[]> _files = new(StringComparer.OrdinalIgnoreCase);

    public DateTime UtcNow { get; set; } = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    public FakeEnvironment WithFiles(string directory, params string[] files)
    {
        _files[directory] = files;
        return this;
    }

    public string Expand(string path)
    {
        var result = new StringBuilder(path);
        foreach ((string name, string value) in _variables)
        {
            result.Replace($"%{name}%", value);
        }

        return result.ToString();
    }

    /// <summary>This computer is "MYPC" (also "mypc.home.lan"), plus the loopback names.</summary>
    public bool IsThisComputer(string host) =>
        host is "." || host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        host.StartsWith("127.", StringComparison.Ordinal) || host is "::1" ||
        host.Equals("MYPC", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("mypc.home.lan", StringComparison.OrdinalIgnoreCase);

    public bool AnyFile(string directory, string pattern) =>
        _files.TryGetValue(directory, out string[]? files) &&
        files.Any(f => FileSystemName.MatchesSimpleExpression(pattern, f));
}
