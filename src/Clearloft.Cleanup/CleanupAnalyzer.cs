using Clearloft.Core;

namespace Clearloft.Cleanup;

/// <summary>Access to the machine, so the analyzer can be tested with fakes.</summary>
public interface ICleanupEnvironment
{
    /// <summary>Expands %VARIABLES%. Unknown variables stay as they are.</summary>
    string Expand(string path);

    /// <summary>True if at least one file in the folder matches the pattern (for example *.csproj).</summary>
    bool AnyFile(string directory, string pattern);
}

public sealed class SystemCleanupEnvironment : ICleanupEnvironment
{
    public string Expand(string path) => Environment.ExpandEnvironmentVariables(path);

    public bool AnyFile(string directory, string pattern)
    {
        try
        {
            return Directory.EnumerateFiles(directory, pattern).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

public sealed record CleanupFinding(CleanupRule Rule, DirectoryNode Node)
{
    public string FullPath => Node.GetFullPath();

    public long AllocatedBytes => Node.TotalAllocatedBytes;
}

public sealed record CleanupGroup(CleanupRule Rule, IReadOnlyList<CleanupFinding> Findings)
{
    public long TotalAllocatedBytes { get; } = Findings.Sum(static f => f.AllocatedBytes);
}

/// <summary>Applies the rule catalog to a scanned tree. Reads only the tree, plus a few file checks.</summary>
public sealed class CleanupAnalyzer(RuleCatalog catalog, ICleanupEnvironment environment)
{
    private const char Separator = '\\';
    private const string AnySegment = "*";

    public IReadOnlyList<CleanupGroup> Analyze(DirectoryNode root)
    {
        ArgumentNullException.ThrowIfNull(root);
        string rootPath = root.GetFullPath();

        Dictionary<CleanupRule, List<DirectoryNode>> byName = FindByFolderName(root, rootPath);

        var groups = new List<CleanupGroup>();
        foreach (CleanupRule rule in catalog.Rules)
        {
            var nodes = new HashSet<DirectoryNode>(ReferenceEqualityComparer.Instance);
            foreach (string pattern in rule.Paths)
            {
                nodes.UnionWith(Resolve(root, rootPath, pattern));
            }

            if (byName.TryGetValue(rule, out List<DirectoryNode>? named))
            {
                nodes.UnionWith(named);
            }

            List<CleanupFinding> findings = nodes
                .Where(static n => n.TotalAllocatedBytes > 0)
                .Select(n => new CleanupFinding(rule, n))
                .OrderByDescending(static f => f.AllocatedBytes)
                .ToList();

            if (findings.Count > 0)
            {
                groups.Add(new CleanupGroup(rule, findings));
            }
        }

        return groups
            .OrderBy(static g => g.Rule.Risk)
            .ThenByDescending(static g => g.TotalAllocatedBytes)
            .ToList();
    }

    /// <summary>Keeps only the folders that have no ancestor in the same list, so nothing is sent twice.</summary>
    public static IReadOnlyList<DirectoryNode> RemoveNested(IEnumerable<DirectoryNode> nodes)
    {
        var set = new HashSet<DirectoryNode>(nodes, ReferenceEqualityComparer.Instance);
        return set.Where(node =>
        {
            for (DirectoryNode? parent = node.Parent; parent is not null; parent = parent.Parent)
            {
                if (set.Contains(parent))
                {
                    return false;
                }
            }

            return true;
        }).ToList();
    }

    private IEnumerable<DirectoryNode> Resolve(DirectoryNode root, string rootPath, string pattern)
    {
        string expanded = environment.Expand(pattern);
        if (expanded.Contains('%', StringComparison.Ordinal))
        {
            return []; // A variable this machine does not define.
        }

        string target = Path.TrimEndingDirectorySeparator(expanded);
        string? relative = RelativeTo(rootPath, target);
        if (relative is null)
        {
            return [];
        }

        IEnumerable<DirectoryNode> current = [root];
        foreach (string segment in relative.Split(Separator, StringSplitOptions.RemoveEmptyEntries))
        {
            string name = segment;
            current = name == AnySegment
                ? current.SelectMany(static n => n.Children)
                : current.SelectMany(n => n.Children.Where(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
        }

        return current.ToList();
    }

    /// <returns>The path below the scan root, "" for the root itself, or null if the target is outside it.</returns>
    private static string? RelativeTo(string rootPath, string target)
    {
        if (target.Equals(rootPath, StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        if (!target.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (rootPath.EndsWith(Separator))
        {
            return target[rootPath.Length..];
        }

        return target[rootPath.Length] == Separator ? target[(rootPath.Length + 1)..] : null;
    }

    private Dictionary<CleanupRule, List<DirectoryNode>> FindByFolderName(DirectoryNode root, string rootPath)
    {
        var result = new Dictionary<CleanupRule, List<DirectoryNode>>();
        var rulesByName = new Dictionary<string, List<CleanupRule>>(StringComparer.OrdinalIgnoreCase);
        foreach (CleanupRule rule in catalog.Rules)
        {
            foreach (string name in rule.FolderNames)
            {
                if (!rulesByName.TryGetValue(name, out List<CleanupRule>? list))
                {
                    rulesByName[name] = list = [];
                }

                list.Add(rule);
            }
        }

        if (rulesByName.Count == 0)
        {
            return result;
        }

        var excluded = new HashSet<DirectoryNode>(
            catalog.FolderRulesExcludeUnder.SelectMany(p => Resolve(root, rootPath, p)),
            ReferenceEqualityComparer.Instance);

        var stack = new Stack<DirectoryNode>();
        stack.Push(root);
        while (stack.TryPop(out DirectoryNode? node))
        {
            if (excluded.Contains(node))
            {
                continue;
            }

            bool matched = false;
            if (node.Parent is not null && rulesByName.TryGetValue(node.Name, out List<CleanupRule>? candidates))
            {
                string parentPath = node.Parent.GetFullPath();
                foreach (CleanupRule rule in candidates)
                {
                    if (MeetsRequirements(rule, parentPath))
                    {
                        if (!result.TryGetValue(rule, out List<DirectoryNode>? list))
                        {
                            result[rule] = list = [];
                        }

                        list.Add(node);
                        matched = true;
                    }
                }
            }

            // A matched folder is taken whole: do not look for more matches inside it.
            if (!matched)
            {
                foreach (DirectoryNode child in node.Children)
                {
                    stack.Push(child);
                }
            }
        }

        return result;
    }

    private bool MeetsRequirements(CleanupRule rule, string parentPath) =>
        rule.RequiresAll.All(p => environment.AnyFile(parentPath, p)) &&
        (rule.RequiresAny.Count == 0 || rule.RequiresAny.Any(p => environment.AnyFile(parentPath, p)));
}
