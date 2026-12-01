using System.Reflection;
using Velopack;
using Velopack.Sources;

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
    private const string RepositoryUrl = "https://github.com/ARiSoul/Clearloft";

    /// <summary>
    /// For testing updates without publishing: a local folder with releases built by
    /// build-installer.ps1 (artifacts\releases) is used instead of GitHub.
    /// </summary>
    private const string SourceOverrideVariable = "CLEARLOFT_UPDATE_SOURCE";

    private readonly UpdateManager _manager = new(CreateSource());
    private UpdateInfo? _pending;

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

        _pending = await _manager.CheckForUpdatesAsync();
        return _pending?.TargetFullRelease.Version.ToString();
    }

    public async Task DownloadAndRestartAsync(IProgress<int>? progress = null)
    {
        if (_pending is null)
        {
            return;
        }

        await _manager.DownloadUpdatesAsync(_pending, progress is null ? null : progress.Report);
        _manager.ApplyUpdatesAndRestart(_pending);
    }

    private static IUpdateSource CreateSource()
    {
        string? local = Environment.GetEnvironmentVariable(SourceOverrideVariable);
        return !string.IsNullOrWhiteSpace(local) && Directory.Exists(local)
            ? new SimpleFileSource(new DirectoryInfo(local))
            : new GithubSource(RepositoryUrl, accessToken: null, prerelease: false);
    }
}
