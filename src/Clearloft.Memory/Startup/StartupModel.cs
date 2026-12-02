namespace Clearloft.Memory.Startup;

public enum StartupScope
{
    User,
    Machine,
}

public enum StartupSource
{
    Run,
    Run32,
    StartupFolder,
    ScheduledTask,
}

/// <summary>One app that starts with Windows.</summary>
/// <param name="Id">Stable lower-case id, such as <c>run:user:discord</c>.</param>
/// <param name="Name">The <c>Run</c> value name, the file name without extension, or the task name.</param>
public sealed record StartupEntry(
    string Id,
    string Name,
    StartupScope Scope,
    StartupSource Source,
    string? ExecutablePath,
    string? Publisher,
    bool Enabled);

/// <summary>Where the <c>StartupApproved</c> value of an entry lives.</summary>
/// <param name="ValueName">The <c>Run</c> value name, or the file name with extension.</param>
public sealed record StartupLocation(StartupScope Scope, StartupSource Source, string ValueName);

/// <summary>Reads the places that start apps, and the <c>StartupApproved</c> values. Windows code implements it.</summary>
public interface IStartupSources
{
    IReadOnlyList<(string Name, string Command)> RunValues(StartupScope scope, StartupSource source);

    IReadOnlyList<(string FileName, string? TargetPath)> StartupFolder(StartupScope scope);

    IReadOnlyList<(string Path, string Name, string? ExecutablePath, bool Enabled)> LogonTasks();

    byte[]? ReadApproved(StartupLocation location);

    void WriteApproved(StartupLocation location, byte[] value);

    string? Publisher(string executablePath);
}
