using Clearloft.Core;

namespace Clearloft.Cleanup;

public sealed record CleanupPlan(IReadOnlyList<string> Targets, IReadOnlyList<string> Rejected);

public enum TargetPolicy
{
    /// <summary>Paths that come from cleanup rules. Nothing inside Windows or Program Files.</summary>
    Rules,

    /// <summary>
    /// A file or folder the user picked by hand. Inside Program Files is allowed (with a warning in
    /// the UI); Windows, drive roots and the main user folders are still refused.
    /// </summary>
    UserChoice,
}

/// <summary>
/// Turns what the user selected into the exact paths to remove, and refuses any path that must
/// never be removed, whatever the rules say. This is the last safety check before deletion.
/// </summary>
public sealed class CleanupPlanner(ICleanupEnvironment environment)
{
    /// <summary>Folders that are never removed themselves.</summary>
    private static readonly string[] CriticalFolders =
    [
        @"%SystemDrive%\Users",
        "%USERPROFILE%",
        "%APPDATA%",
        "%LOCALAPPDATA%",
        "%ProgramData%",
        "%PUBLIC%",
        "%OneDrive%",
        @"%USERPROFILE%\Desktop",
        @"%USERPROFILE%\Documents",
        @"%USERPROFILE%\Downloads",
        @"%USERPROFILE%\Pictures",
        @"%USERPROFILE%\Music",
        @"%USERPROFILE%\Videos",
        "%ProgramFiles%",
        "%ProgramFiles(x86)%",
        @"%LOCALAPPDATA%\Programs",
    ];

    private static readonly string[] SystemTree = ["%WINDIR%"];

    private static readonly string[] InstalledProgramTrees =
    [
        "%ProgramFiles%",
        "%ProgramFiles(x86)%",
        @"%LOCALAPPDATA%\Programs",
    ];

    /// <summary>Folders inside Windows where removing the contents is fine.</summary>
    private static readonly string[] AllowedInsideSystem = [@"%WINDIR%\Temp"];

    public CleanupPlan BuildPlan(IEnumerable<CleanupFinding> findings)
    {
        List<CleanupFinding> recyclable = findings.Where(static f => f.Rule.CanRecycle).ToList();
        List<CleanupFinding> folders = recyclable.Where(static f => f.File is null).ToList();
        var kept = new HashSet<DirectoryNode>(
            CleanupAnalyzer.RemoveNested(folders.Select(static f => f.Node)),
            ReferenceEqualityComparer.Instance);
        var selectedFolders = new HashSet<DirectoryNode>(kept, ReferenceEqualityComparer.Instance);

        var builder = new PlanBuilder(this, TargetPolicy.Rules);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CleanupFinding finding in recyclable.Where(static f => f.File is not null))
        {
            // A file inside a selected folder goes with the folder.
            if (!IsInside(finding.Node, selectedFolders) && files.Add(finding.FullPath))
            {
                builder.Add(finding.FullPath);
            }
        }

        foreach (CleanupFinding finding in folders)
        {
            if (!kept.Remove(finding.Node))
            {
                continue; // Nested in another selected folder, or a duplicate.
            }

            string folder = finding.FullPath;
            if (finding.Rule.Action == CleanupAction.RecycleFolder)
            {
                builder.Add(folder);
                continue;
            }

            try
            {
                // The exact form, or a folder named "cache." would list the entries of "cache".
                foreach (string entry in Directory.EnumerateFileSystemEntries(ExactPath.ToExtended(folder)))
                {
                    builder.Add(Path.Join(folder, Path.GetFileName(entry)));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The folder is gone or locked: nothing to remove.
            }
        }

        return builder.Build();
    }

    /// <summary>Plans the removal of files or folders the user picked by hand.</summary>
    public CleanupPlan BuildPlanForPaths(IEnumerable<string> paths)
    {
        // Shortest first, so a folder comes before anything inside it. Only a separator at the end goes: Path.GetFullPath
        // would also drop a dot or a space at the end of a name, and "twin." would become "twin".
        List<string> ordered = paths
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .Select(static p => Path.TrimEndingDirectorySeparator(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static p => p.Length)
            .ToList();

        var builder = new PlanBuilder(this, TargetPolicy.UserChoice);
        var taken = new List<string>();
        foreach (string path in ordered)
        {
            if (taken.Any(t => IsStrictlyInside(path, t)))
            {
                continue;
            }

            if (builder.Add(path))
            {
                taken.Add(path);
            }
        }

        return builder.Build();
    }

    private static bool IsInside(DirectoryNode node, HashSet<DirectoryNode> folders)
    {
        for (DirectoryNode? current = node; current is not null; current = current.Parent)
        {
            if (folders.Contains(current))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when the path may be removed. The path must be in the plain form the scan gives, because it is removed by
    /// its exact name. The checks also use the form Windows would trim it to, so "C:\Windows.\x" is refused too.
    /// </summary>
    public bool IsSafeTarget(string path, TargetPolicy policy = TargetPolicy.Rules)
    {
        if (string.IsNullOrWhiteSpace(path) || !ExactPath.IsPlain(Path.TrimEndingDirectorySeparator(path)))
        {
            return false;
        }

        if (IsShareOnThisComputer(path))
        {
            return false; // \\localhost\C$\Windows is C:\Windows, out of sight of the checks below.
        }

        string full = Normalize(path);
        string? root = Path.GetPathRoot(full);
        if (root is null || full.Length <= Normalize(root).Length)
        {
            return false; // A drive root.
        }

        if (Expand(CriticalFolders).Any(c => Same(c, full)))
        {
            return false;
        }

        if (Expand(SystemTree).Any(s => IsSameOrInside(full, s)) &&
            !Expand(AllowedInsideSystem).Any(a => IsStrictlyInside(full, a)))
        {
            return false;
        }

        return policy == TargetPolicy.UserChoice || !IsInsideInstalledPrograms(full);
    }

    /// <summary>True for paths inside Program Files or the per-user programs folder.</summary>
    public bool IsInsideInstalledPrograms(string path) =>
        Path.IsPathFullyQualified(path) &&
        Expand(InstalledProgramTrees).Any(p => IsSameOrInside(Normalize(path), p));

    private IEnumerable<string> Expand(IEnumerable<string> patterns) =>
        patterns
            .Select(environment.Expand)
            .Where(static p => !p.Contains('%', StringComparison.Ordinal) && Path.IsPathFullyQualified(p))
            .Select(Normalize);

    private bool IsShareOnThisComputer(string path)
    {
        if (!path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }

        int end = path.IndexOf('\\', 2);
        string host = end < 0 ? path[2..] : path[2..end];

        // Windows also takes decorated hosts, such as "localhost$NOCSC$" or "server@SSL@443", and they can lead back
        // here. Refuse them all, and a host with no name. A dot at the end of a name changes nothing.
        if (host.Length == 0 || host.Contains('$') || host.Contains('@'))
        {
            return true;
        }

        return environment.IsThisComputer(host.TrimEnd('.') is { Length: > 0 } trimmed ? trimmed : host);
    }

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool IsSameOrInside(string path, string folder) => Same(path, folder) || IsStrictlyInside(path, folder);

    private static bool IsStrictlyInside(string path, string folder) =>
        path.Length > folder.Length + 1 &&
        path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) &&
        path[folder.Length] == Path.DirectorySeparatorChar;

    private sealed class PlanBuilder(CleanupPlanner planner, TargetPolicy policy)
    {
        private readonly List<string> _targets = [];
        private readonly List<string> _rejected = [];

        public bool Add(string path)
        {
            if (planner.IsSafeTarget(path, policy))
            {
                _targets.Add(path);
                return true;
            }

            _rejected.Add(path);
            return false;
        }

        public CleanupPlan Build() => new(_targets, _rejected);
    }
}
