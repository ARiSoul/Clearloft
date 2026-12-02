using System.Diagnostics;
using Clearloft.Memory.Startup;
using Microsoft.Win32;

namespace Clearloft.Memory.Windows;

/// <summary>
/// Reads the places that start apps with Windows, and reads and writes their <c>StartupApproved</c> values, the same
/// values that Task Manager uses. It writes nothing else.
/// </summary>
/// <param name="userRoot">The user hive; null means <c>HKCU</c>. Tests pass a test key.</param>
/// <param name="machineRoot">The machine hive; null means <c>HKLM</c>. Tests pass a test key.</param>
/// <param name="userFolder">The user Startup folder; null means <see cref="Environment.SpecialFolder.Startup"/>.</param>
/// <param name="commonFolder">The common Startup folder; null means <see cref="Environment.SpecialFolder.CommonStartup"/>.</param>
public sealed class WindowsStartupSources(
    RegistryKey? userRoot = null,
    RegistryKey? machineRoot = null,
    string? userFolder = null,
    string? commonFolder = null) : IStartupSources
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";
    private const string ApprovedRun = "Run";
    private const string ApprovedRun32 = "Run32";
    private const string ApprovedStartupFolder = "StartupFolder";
    private const string DesktopIni = "desktop.ini";
    private const string ShortcutExtension = ".lnk";
    private const string ProgramExtension = ".exe";

    private readonly RegistryKey _userRoot = userRoot ?? Registry.CurrentUser;
    private readonly RegistryKey _machineRoot = machineRoot ?? Registry.LocalMachine;
    private readonly bool _realMachine = machineRoot is null;
    private readonly string _userFolder = userFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.Startup);
    private readonly string _commonFolder = commonFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);

    /// <summary>The publisher by path, with the file's last write time: read again only when the file changed.</summary>
    private readonly Dictionary<string, (DateTime WrittenUtc, string? Publisher)> _publishers = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<(string Name, string Command)> RunValues(StartupScope scope, StartupSource source)
    {
        if (source is not (StartupSource.Run or StartupSource.Run32)
            || (source == StartupSource.Run32 && scope != StartupScope.Machine))
        {
            return [];
        }

        // Run32 is the same path in the 32-bit view (WOW6432Node) of HKLM. A test key has no 32-bit view, so with a
        // test root Run32 reads the same path under that root.
        using var view32 = source == StartupSource.Run32 && _realMachine
            ? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32)
            : null;
        var root = view32 ?? Root(scope);

        using var run = root.OpenSubKey(RunPath);
        if (run is null)
        {
            return [];
        }

        var values = new List<(string, string)>();
        foreach (var name in run.GetValueNames())
        {
            var kind = run.GetValueKind(name);
            if (kind is not (RegistryValueKind.String or RegistryValueKind.ExpandString))
            {
                continue;
            }

            // The command as stored: CommandLinePath expands the variables.
            if (run.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string command)
            {
                values.Add((name, command));
            }
        }

        return values;
    }

    public IReadOnlyList<(string FileName, string? TargetPath)> StartupFolder(StartupScope scope)
    {
        var folder = scope == StartupScope.User ? _userFolder : _commonFolder;
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            return [];
        }

        var files = new List<(string, string?)>();
        foreach (var path in Directory.EnumerateFiles(folder))
        {
            var fileName = Path.GetFileName(path);
            if (fileName.Equals(DesktopIni, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            files.Add((fileName, Target(path)));
        }

        return files;
    }

    public IReadOnlyList<(string Path, string Name, string? ExecutablePath, bool Enabled)> LogonTasks() =>
        Windows.LogonTasks.Read();

    public byte[]? ReadApproved(StartupLocation location)
    {
        using var key = Root(location.Scope).OpenSubKey(ApprovedKeyPath(location.Source));
        if (key?.GetValue(location.ValueName) is not byte[] value)
        {
            return null;
        }

        return key.GetValueKind(location.ValueName) == RegistryValueKind.Binary ? value : null;
    }

    public void WriteApproved(StartupLocation location, byte[] value)
    {
        using var key = Root(location.Scope).CreateSubKey(ApprovedKeyPath(location.Source), writable: true);
        key.SetValue(location.ValueName, value, RegistryValueKind.Binary);
    }

    /// <summary>
    /// The company name of the file's version resource. Kept for the life of these sources (one view session in the
    /// agent) while the file's last write time stays the same. Not thread-safe.
    /// </summary>
    public string? Publisher(string executablePath)
    {
        try
        {
            var written = File.GetLastWriteTimeUtc(executablePath);
            if (_publishers.TryGetValue(executablePath, out var known) && known.WrittenUtc == written)
            {
                return known.Publisher;
            }

            var company = FileVersionInfo.GetVersionInfo(executablePath).CompanyName?.Trim();
            var publisher = string.IsNullOrEmpty(company) ? null : company;
            _publishers[executablePath] = (written, publisher);
            return publisher;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The program a Startup-folder file starts: a shortcut's target, or an .exe file itself. A target that does not
    /// exist (a dangling shortcut) is null, so the entry is listed without a path.
    /// </summary>
    private static string? Target(string path)
    {
        var extension = Path.GetExtension(path);
        var target = extension.Equals(ShortcutExtension, StringComparison.OrdinalIgnoreCase) ? ShellLink.Target(path)
            : extension.Equals(ProgramExtension, StringComparison.OrdinalIgnoreCase) ? path
            : null;
        return target is not null && File.Exists(target) ? target : null;
    }

    private RegistryKey Root(StartupScope scope) => scope == StartupScope.User ? _userRoot : _machineRoot;

    /// <summary>The StartupApproved key lives in the same hive as the entry, in the 64-bit view.</summary>
    private static string ApprovedKeyPath(StartupSource source) => ApprovedPath + @"\" + source switch
    {
        StartupSource.Run => ApprovedRun,
        StartupSource.Run32 => ApprovedRun32,
        StartupSource.StartupFolder => ApprovedStartupFolder,
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "Scheduled tasks have no StartupApproved value."),
    };
}
