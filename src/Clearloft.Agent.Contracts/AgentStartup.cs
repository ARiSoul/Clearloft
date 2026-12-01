using Microsoft.Win32;

namespace Clearloft.Agent.Contracts;

/// <summary>Reads and writes string values under the per-user Run key.</summary>
public interface IRunKey
{
    /// <summary>The value with the given name, or null when it does not exist.</summary>
    string? Get(string name);

    /// <summary>Writes the value with the given name.</summary>
    void Set(string name, string value);

    /// <summary>Deletes the value with the given name. Does nothing when it does not exist.</summary>
    void Delete(string name);
}

/// <summary>The <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c> key.</summary>
public sealed class CurrentUserRunKey : IRunKey
{
    private const string SubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <inheritdoc />
    public string? Get(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(SubKey);
        return key?.GetValue(name) as string;
    }

    /// <inheritdoc />
    public void Set(string name, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(SubKey);
        key.SetValue(name, value, RegistryValueKind.String);
    }

    /// <inheritdoc />
    public void Delete(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(SubKey, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }
}

/// <summary>Turns "start with Windows" on and off for one agent executable.</summary>
public sealed class AgentStartup(IRunKey runKey, string agentPath)
{
    /// <summary>The name of the Run value.</summary>
    public const string ValueName = "Clearloft";

    private string Quoted => "\"" + agentPath + "\"";

    /// <summary>True when the Run value points to this agent path.</summary>
    public bool IsEnabled => PointsToThisAgent(runKey.Get(ValueName));

    /// <summary>Writes the Run value with the quoted agent path.</summary>
    public void Enable() => runKey.Set(ValueName, Quoted);

    /// <summary>Deletes the Run value when it points to this agent path. Leaves other values alone.</summary>
    public void Disable()
    {
        if (PointsToThisAgent(runKey.Get(ValueName)))
        {
            runKey.Delete(ValueName);
        }
    }

    private bool PointsToThisAgent(string? value) =>
        value is not null
        && (string.Equals(value, Quoted, StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, agentPath, StringComparison.OrdinalIgnoreCase));
}
