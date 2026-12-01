using System.Reflection;
using Clearloft.Agent.Contracts;
using Clearloft.Updates;
using Velopack;

namespace Clearloft.App.Services;

public interface IUpdateService
{
    /// <summary>False when the app runs from a build folder instead of an installation.</summary>
    bool IsInstalled { get; }

    string CurrentVersion { get; }

    /// <returns>The newer version, or null when there is none (or the app is not installed).</returns>
    Task<string?> CheckAsync();

    /// <summary>Downloads the update found by <see cref="CheckAsync"/>, then restarts into it.</summary>
    /// <param name="progress">
    /// Download progress in percent. Velopack reports it from a background thread, so pass an
    /// <see cref="IProgress{T}"/> made on the UI thread (such as <see cref="Progress{T}"/>).
    /// </param>
    Task DownloadAndRestartAsync(IProgress<int>? progress = null);
}

/// <summary>
/// Updates from the GitHub Releases of the repository, with Velopack. This is the only network
/// access Clearloft makes, and only for an installed copy.
/// </summary>
public sealed class VelopackUpdateService : IUpdateService
{
    private readonly UpdateManager _manager = new(UpdateSources.Create());
    private readonly IAgentLauncher _launcher;
    private readonly AgentClient _agent = new(AgentProtocol.PipeName());
    private UpdateInfo? _pending;

    public VelopackUpdateService(IAgentLauncher launcher) => _launcher = launcher;

    public bool IsInstalled => _manager.IsInstalled;

    public string CurrentVersion =>
        _manager.CurrentVersion?.ToString()
        ?? typeof(VelopackUpdateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";

    public async Task<string?> CheckAsync()
    {
        if (!IsInstalled)
        {
            return null;
        }

        // The agent checks in the background: use its answer when it has already checked.
        AgentResponse? status = await _agent.SendAsync(AgentCommands.UpdateStatus);
        if (status is { Ok: true, LastUpdateCheckUtc: { } checkedAt }
            && DateTime.UtcNow - checkedAt is var age
            && age < UpdateCheckSchedule.Interval
            && age > TimeSpan.FromMinutes(-1))
        {
            return status.AvailableVersion;
        }

        return await CheckForUpdatesAsync();
    }

    private async Task<string?> CheckForUpdatesAsync()
    {
        _pending = await _manager.CheckForUpdatesAsync();
        return _pending?.TargetFullRelease.Version.ToString();
    }

    public async Task DownloadAndRestartAsync(IProgress<int>? progress = null)
    {
        // The version may come from the agent: then this service has no update to download yet.
        if (_pending is null && await CheckForUpdatesAsync() is null)
        {
            return;
        }

        await _manager.DownloadUpdatesAsync(_pending!, progress is null ? null : progress.Report);

        // The agent holds files of the installation: stop it before the update replaces them.
        if (!await _launcher.StopAsync())
        {
            CrashLog.Write(new InvalidOperationException("The agent did not stop before the update."));
        }

        _manager.ApplyUpdatesAndRestart(_pending!);
    }
}
