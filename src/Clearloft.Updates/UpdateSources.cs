using Velopack;
using Velopack.Sources;

namespace Clearloft.Updates;

/// <summary>The one place that decides where updates come from, shared by the app and the agent.</summary>
public static class UpdateSources
{
    public const string RepositoryUrl = "https://github.com/ARiSoul/Clearloft";

    /// <summary>
    /// For testing updates without publishing: a local folder with releases built by
    /// build-installer.ps1 (artifacts\releases) is used instead of GitHub.
    /// </summary>
    public const string OverrideVariable = "CLEARLOFT_UPDATE_SOURCE";

    public static IUpdateSource Create()
    {
        string? local = Environment.GetEnvironmentVariable(OverrideVariable);
        return !string.IsNullOrWhiteSpace(local) && Directory.Exists(local)
            ? new SimpleFileSource(new DirectoryInfo(local))
            : new GithubSource(RepositoryUrl, accessToken: null, prerelease: false);
    }
}
