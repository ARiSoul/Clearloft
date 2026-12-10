using System.Net;
using System.Net.NetworkInformation;
using Clearloft.Core;

namespace Clearloft.Cleanup;

/// <summary>Access to the machine, so the analyzer can be tested with fakes.</summary>
public interface ICleanupEnvironment
{
    /// <summary>Expands %VARIABLES%. Unknown variables stay as they are.</summary>
    string Expand(string path);

    /// <summary>True if at least one file in the folder matches the pattern (for example *.csproj).</summary>
    bool AnyFile(string directory, string pattern);

    /// <summary>The current time, to measure how old a file is.</summary>
    DateTime UtcNow => DateTime.UtcNow;

    /// <summary>
    /// True when the host of a UNC path is this computer: a loopback name or address, the computer name, or one of its
    /// own addresses. A share there leads to a local folder, such as \\localhost\C$\Windows.
    /// </summary>
    bool IsThisComputer(string host);
}

public sealed class SystemCleanupEnvironment : ICleanupEnvironment
{
    private const string Ipv6LiteralSuffix = ".ipv6-literal.net";

    public string Expand(string path) => Environment.ExpandEnvironmentVariables(path);

    public bool IsThisComputer(string host)
    {
        if (string.IsNullOrEmpty(host))
        {
            return false;
        }

        if (host is "." || Same(host, "localhost"))
        {
            return true;
        }

        // Windows writes an IPv6 address in a UNC path as "fe80--1s4.ipv6-literal.net".
        string name = host.EndsWith(Ipv6LiteralSuffix, StringComparison.OrdinalIgnoreCase)
            ? host[..^Ipv6LiteralSuffix.Length].ToLowerInvariant().Replace('-', ':').Replace('s', '%')
            : host;
        if (IPAddress.TryParse(name, out IPAddress? address))
        {
            return IsOwnAddress(address);
        }

        if (Same(host, Environment.MachineName))
        {
            return true;
        }

        try
        {
            if (Same(host, Dns.GetHostName()))
            {
                return true;
            }

            IPGlobalProperties properties = IPGlobalProperties.GetIPGlobalProperties();
            return properties.DomainName.Length > 0 && Same(host, $"{properties.HostName}.{properties.DomainName}");
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or NetworkInformationException)
        {
            return true; // Unknown: treat it as this computer, so nothing is removed through it.
        }
    }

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

    private static bool IsOwnAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        byte[] bytes = address.GetAddressBytes();
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(static n => n.GetIPProperties().UnicastAddresses)
                .Any(u => u.Address.GetAddressBytes().AsSpan().SequenceEqual(bytes));
        }
        catch (NetworkInformationException)
        {
            return true; // Unknown: treat it as this computer, so nothing is removed through it.
        }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A folder, or for an old-files rule a file (then <see cref="Node"/> is the folder that holds it).</summary>
public sealed record CleanupFinding(CleanupRule Rule, DirectoryNode Node, LargestFile? File = null)
{
    public string FullPath => File?.FullPath ?? Node.GetFullPath();

    public long AllocatedBytes => File?.AllocatedBytes ?? Node.TotalAllocatedBytes;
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

    /// <param name="largeFiles">The large files the scan collected (<see cref="ScanResult.LargeFiles"/>), for old-files rules.</param>
    public IReadOnlyList<CleanupGroup> Analyze(DirectoryNode root, IReadOnlyList<LargestFile>? largeFiles = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        string rootPath = root.GetFullPath();

        // Rules that search anywhere never look inside these folders.
        var excluded = new HashSet<DirectoryNode>(
            catalog.FolderRulesExcludeUnder.SelectMany(p => Resolve(root, rootPath, p)),
            ReferenceEqualityComparer.Instance);

        Dictionary<CleanupRule, List<DirectoryNode>> byName = FindByFolderName(root, excluded);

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
                .Concat(FindOldFiles(rule, largeFiles, excluded, root, rootPath))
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

    /// <summary>
    /// Adds the given sizes. What is inside another folder of the list counts with that folder, and what is in the list
    /// twice counts once, as in <see cref="CleanupPlanner.BuildPlan"/>.
    /// </summary>
    public static long SumWithoutNested(IEnumerable<(CleanupFinding Finding, long Bytes)> findings)
    {
        ArgumentNullException.ThrowIfNull(findings);
        List<(CleanupFinding Finding, long Bytes)> all = findings.ToList();
        var folders = new HashSet<DirectoryNode>(
            RemoveNested(all.Where(static f => f.Finding.File is null).Select(static f => f.Finding.Node)),
            ReferenceEqualityComparer.Instance);
        var countedFolders = new HashSet<DirectoryNode>(ReferenceEqualityComparer.Instance);
        var countedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        long total = 0;
        foreach ((CleanupFinding finding, long bytes) in all)
        {
            bool counts = finding.File is null
                ? folders.Contains(finding.Node) && countedFolders.Add(finding.Node)
                : !IsUnder(finding.Node, folders) && countedFiles.Add(finding.FullPath);
            if (counts)
            {
                total += bytes;
            }
        }

        return total;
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

    private IEnumerable<CleanupFinding> FindOldFiles(
        CleanupRule rule,
        IReadOnlyList<LargestFile>? files,
        HashSet<DirectoryNode> catalogExcluded,
        DirectoryNode root,
        string rootPath)
    {
        if (rule.OldFiles is not { } criteria || files is null)
        {
            yield break;
        }

        var excluded = new HashSet<DirectoryNode>(catalogExcluded, ReferenceEqualityComparer.Instance);
        excluded.UnionWith(criteria.ExcludeUnder.SelectMany(p => Resolve(root, rootPath, p)));

        long minBytes = criteria.MinSizeMB * 1024L * 1024L;
        DateTime cutoff = environment.UtcNow.AddDays(-criteria.OlderThanDays);

        foreach (LargestFile file in files)
        {
            if (file.AllocatedBytes >= minBytes &&
                file.LastWriteTimeUtc < cutoff &&
                !criteria.ExcludeNames.Any(pattern => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, file.Name)) &&
                !IsUnder(file.Directory, excluded))
            {
                yield return new CleanupFinding(rule, file.Directory, file);
            }
        }
    }

    private static bool IsUnder(DirectoryNode node, HashSet<DirectoryNode> folders)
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

    private Dictionary<CleanupRule, List<DirectoryNode>> FindByFolderName(DirectoryNode root, HashSet<DirectoryNode> excluded)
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
