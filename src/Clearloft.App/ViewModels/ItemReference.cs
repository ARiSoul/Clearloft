namespace Clearloft.App.ViewModels;

/// <summary>A file or folder shown in a list, with its space on disk.</summary>
public sealed record ItemReference(string Path, long AllocatedBytes);

/// <summary>A list row with an actions menu. The menu copies these values when it opens.</summary>
public interface IItemRow
{
    ItemReference Item { get; }

    /// <summary>True when the menu offers to recycle and delete the item.</summary>
    bool CanRemove { get; }

    /// <summary>True when the menu offers to refresh and to follow the item: a folder, not its files.</summary>
    bool CanRefresh { get; }
}
