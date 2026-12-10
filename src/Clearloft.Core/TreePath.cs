namespace Clearloft.Core;

/// <summary>
/// Finds folders in a scan tree by their path. After a tree changes, the old folder objects
/// can be gone. Their path is still enough to find the same folder again.
/// A name matches by ordinal first, then by ordinal ignoring case. Only <see cref="FindExact"/> does not ignore case.
/// </summary>
public static class TreePath
{
    /// <summary>The folder with this full path, or null when the path is not in the tree.</summary>
    public static DirectoryNode? Find(DirectoryNode root, string fullPath)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(fullPath);
        return Walk(root, fullPath, null, exactNames: false, out bool complete) is { } node && complete ? node : null;
    }

    /// <summary>
    /// Like <see cref="Find"/>, but every name below the root must be equal in case too. For code that changes the
    /// folder it finds: in a case-sensitive directory, "Foo" and "foo" are two folders.
    /// </summary>
    public static DirectoryNode? FindExact(DirectoryNode root, string fullPath)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(fullPath);
        return Walk(root, fullPath, null, exactNames: true, out bool complete) is { } node && complete ? node : null;
    }

    /// <summary>The folder with the same path as <paramref name="old"/> below <paramref name="root"/>, or null.</summary>
    public static DirectoryNode? Locate(DirectoryNode root, DirectoryNode old)
    {
        ArgumentNullException.ThrowIfNull(old);
        return Find(root, old.GetFullPath());
    }

    /// <summary>The same folder, or its nearest ancestor that exists. At worst the root.</summary>
    public static DirectoryNode Nearest(DirectoryNode root, DirectoryNode old)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(old);
        return Walk(root, old.GetFullPath(), null, exactNames: false, out _) ?? root;
    }

    /// <summary>
    /// The folders below <paramref name="root"/> that match <paramref name="old"/>. Folders that no
    /// longer exist are dropped. Each parent builds its name lookup once, so a long list of folders
    /// does not cause a quadratic search.
    /// </summary>
    public static HashSet<DirectoryNode> LocateAll(DirectoryNode root, IEnumerable<DirectoryNode> old)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(old);

        var lookups = new Dictionary<DirectoryNode, ChildLookup>(ReferenceEqualityComparer.Instance);
        var found = new HashSet<DirectoryNode>();
        foreach (DirectoryNode node in old)
        {
            if (Walk(root, node.GetFullPath(), lookups, exactNames: false, out bool complete) is { } match && complete)
            {
                found.Add(match);
            }
        }

        return found;
    }

    /// <summary>
    /// Goes down from the root as far as the path matches. Returns the deepest folder that matches,
    /// or null when the path is not below the root. <paramref name="complete"/> says that every name matched.
    /// </summary>
    private static DirectoryNode? Walk(
        DirectoryNode root, string fullPath, Dictionary<DirectoryNode, ChildLookup>? lookups, bool exactNames, out bool complete)
    {
        complete = false;
        if (!TryGetRest(root.Name, fullPath, out string rest))
        {
            return null;
        }

        DirectoryNode current = root;
        foreach (string name in rest.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            DirectoryNode? child = FindChild(current, name, lookups);
            if (child is null || (exactNames && !string.Equals(child.Name, name, StringComparison.Ordinal)))
            {
                return current;
            }

            current = child;
        }

        complete = true;
        return current;
    }

    private static readonly char[] Separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    /// <summary>
    /// Cuts the root path off the front of the path. The root is "C:\" (ends in a separator) or a
    /// folder such as "D:\Photos". "C:\PhotosOld" is not below "C:\Photos".
    /// </summary>
    private static bool TryGetRest(string rootPath, string fullPath, out string rest)
    {
        rest = string.Empty;
        if (!fullPath.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        bool rootEndsInSeparator = Array.IndexOf(Separators, rootPath[^1]) >= 0;
        if (!rootEndsInSeparator && fullPath.Length > rootPath.Length && Array.IndexOf(Separators, fullPath[rootPath.Length]) < 0)
        {
            return false;
        }

        rest = fullPath[rootPath.Length..];
        return true;
    }

    private static DirectoryNode? FindChild(DirectoryNode parent, string name, Dictionary<DirectoryNode, ChildLookup>? lookups)
    {
        if (lookups is not null)
        {
            if (!lookups.TryGetValue(parent, out ChildLookup? lookup))
            {
                lookup = new ChildLookup(parent.Children);
                lookups[parent] = lookup;
            }

            return lookup.Find(name);
        }

        DirectoryNode? ignoringCase = null;
        foreach (DirectoryNode child in parent.Children)
        {
            if (string.Equals(child.Name, name, StringComparison.Ordinal))
            {
                return child;
            }

            if (ignoringCase is null && string.Equals(child.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                ignoringCase = child;
            }
        }

        return ignoringCase;
    }

    /// <summary>The children of one folder by name. The first child wins when two names differ only in case.</summary>
    private sealed class ChildLookup
    {
        private readonly Dictionary<string, DirectoryNode> _exact = new(StringComparer.Ordinal);
        private readonly Dictionary<string, DirectoryNode> _ignoringCase = new(StringComparer.OrdinalIgnoreCase);

        public ChildLookup(IReadOnlyList<DirectoryNode> children)
        {
            foreach (DirectoryNode child in children)
            {
                _exact.TryAdd(child.Name, child);
                _ignoringCase.TryAdd(child.Name, child);
            }
        }

        public DirectoryNode? Find(string name) =>
            _exact.TryGetValue(name, out DirectoryNode? exact) ? exact
            : _ignoringCase.TryGetValue(name, out DirectoryNode? other) ? other
            : null;
    }
}
