using System.Reflection;
using Velopack;

namespace Clearloft.Updates;

public interface IUpdateChecker
{
    /// <summary>False when the app runs from a build folder instead of an installation.</summary>
    bool IsInstalled { get; }

    string CurrentVersion { get; }

    /// <returns>The newer version, or null when there is none (or the app is not installed).</returns>
    Task<string?> CheckAsync(CancellationToken ct);
}

public sealed class VelopackUpdateChecker : IUpdateChecker
{
    private readonly UpdateManager _manager = new(UpdateSources.Create());

    public bool IsInstalled => _manager.IsInstalled;

    public string CurrentVersion =>
        _manager.CurrentVersion?.ToString()
        ?? typeof(VelopackUpdateChecker).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";

    public async Task<string?> CheckAsync(CancellationToken ct)
    {
        if (!IsInstalled)
        {
            return null;
        }

        ct.ThrowIfCancellationRequested();
        UpdateInfo? info = await _manager.CheckForUpdatesAsync();
        ct.ThrowIfCancellationRequested();
        return info?.TargetFullRelease.Version.ToString();
    }
}
