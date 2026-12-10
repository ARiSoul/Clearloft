namespace Clearloft.Core;

/// <summary>
/// One change that <see cref="TreeEditor.Apply"/> made to a tree, for code that holds folders from before the change.
/// The changed folder and the folders outside it are the same objects as before. The folders below it are new.
/// Use it right after the change, before the next one.
/// </summary>
/// <param name="folder">The folder that was read again. After a removal, the folder that left the tree.</param>
/// <param name="isRemoved">True when the folder left the tree.</param>
public sealed class TreeChange(DirectoryNode folder, bool isRemoved)
{
    /// <summary>The answers so far, so each folder and each of its parents is looked up once.</summary>
    private readonly Dictionary<DirectoryNode, Place> _known = new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<DirectoryNode, Dictionary<string, DirectoryNode>> _children = new(ReferenceEqualityComparer.Instance);

    private readonly Stack<DirectoryNode> _pending = new();

    /// <summary>
    /// The folder of the current tree with the same path as <paramref name="old"/>, or null when it is gone. The names
    /// must be equal, also in case: a renamed folder is a new one.
    /// </summary>
    public DirectoryNode? Locate(DirectoryNode old)
    {
        ArgumentNullException.ThrowIfNull(old);

        // Up to the changed folder, the root, or a folder with a known answer. A loop: a tree can be very deep.
        var place = new Place(null, IsInside: false);
        for (DirectoryNode? node = old; node is not null; node = node.Parent)
        {
            if (ReferenceEquals(node, folder))
            {
                place = new Place(isRemoved ? null : folder, IsInside: true);
                break;
            }

            if (_known.TryGetValue(node, out place))
            {
                break;
            }

            _pending.Push(node);
        }

        // And down again by name.
        while (_pending.TryPop(out DirectoryNode? node))
        {
            place = place.IsInside
                ? new Place(place.Current is { } parent ? FindChild(parent, node.Name) : null, IsInside: true)
                : new Place(node, IsInside: false);
            _known[node] = place;
        }

        return place.Current;
    }

    /// <summary>True when the change is in <paramref name="shown"/>, a folder of the current tree, or below it.</summary>
    public bool IsIn(DirectoryNode shown)
    {
        for (DirectoryNode? node = folder; node is not null; node = node.Parent)
        {
            if (ReferenceEquals(node, shown))
            {
                return true;
            }
        }

        return false;
    }

    private DirectoryNode? FindChild(DirectoryNode parent, string name)
    {
        if (!_children.TryGetValue(parent, out Dictionary<string, DirectoryNode>? byName))
        {
            byName = new Dictionary<string, DirectoryNode>(parent.Children.Count, StringComparer.Ordinal);
            foreach (DirectoryNode child in parent.Children)
            {
                byName.TryAdd(child.Name, child);
            }

            _children[parent] = byName;
        }

        return byName.GetValueOrDefault(name);
    }

    /// <param name="Current">The folder in the current tree, or null when it is gone.</param>
    /// <param name="IsInside">True for the changed folder and every folder below it.</param>
    private readonly record struct Place(DirectoryNode? Current, bool IsInside);
}
