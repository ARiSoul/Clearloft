namespace Clearloft.Memory.Focus;

/// <summary>What focus mode needs to know to skip a process.</summary>
/// <param name="SessionId">The session of the current user. Processes of other sessions are skipped.</param>
/// <param name="WindowsDirectory">The Windows folder (%SystemRoot%). Processes under it are skipped.</param>
/// <param name="ExtraNames">More image names to skip (agent.json focusExclusions).</param>
/// <param name="OnlyImageName">When set, every other image name counts as excluded (the diagnostic scope).</param>
public sealed record FocusExclusionContext(
    int SessionId,
    string WindowsDirectory,
    IReadOnlySet<string> ExtraNames,
    string? OnlyImageName = null);

/// <summary>Decides which processes focus mode and restarts never change.</summary>
public static class FocusExclusions
{
    /// <summary>Image names of the shell, input, audio and Clearloft itself (ignoring case).</summary>
    public static readonly IReadOnlySet<string> ImageNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "dwm.exe", "sihost.exe", "ctfmon.exe", "textinputhost.exe", "searchhost.exe",
        "startmenuexperiencehost.exe", "shellexperiencehost.exe", "runtimebroker.exe", "audiodg.exe",
        "fontdrvhost.exe", "taskhostw.exe", "clearloft.exe", "clearloft.agent.exe",
    };

    /// <summary>
    /// True for a process of another session, a process with no readable path, a process under the Windows
    /// folder, and a process whose image name is in <see cref="ImageNames"/> or in <paramref name="extraNames"/>.
    /// </summary>
    public static bool IsExcluded(ProcessMemory p, int currentSessionId, string windowsDirectory, IReadOnlySet<string> extraNames)
    {
        if (p.SessionId != currentSessionId || string.IsNullOrEmpty(p.ExecutablePath))
        {
            return true;
        }

        if (IsUnder(p.ExecutablePath, windowsDirectory))
        {
            return true;
        }

        string image = Path.GetFileName(p.ExecutablePath);
        return ImageNames.Contains(image) || extraNames.Any(n => string.Equals(n, image, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The same check with a context. With <see cref="FocusExclusionContext.OnlyImageName"/> set, every other image name is excluded too.</summary>
    public static bool IsExcluded(ProcessMemory p, FocusExclusionContext context)
    {
        if (IsExcluded(p, context.SessionId, context.WindowsDirectory, context.ExtraNames))
        {
            return true;
        }

        return context.OnlyImageName is { } only
            && !string.Equals(Path.GetFileName(p.ExecutablePath), only, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUnder(string path, string directory)
    {
        if (string.IsNullOrEmpty(directory))
        {
            return false;
        }

        string prefix = Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
