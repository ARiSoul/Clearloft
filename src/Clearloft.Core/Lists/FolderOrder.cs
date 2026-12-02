using System.Globalization;

namespace Clearloft.Core.Lists;

/// <summary>The sort orders of the folder list.</summary>
public static class FolderOrder
{
    public const string OnDisk = "onDisk";
    public const string Name = "name";
    public const string Size = "size";
    public const string Files = "files";

    /// <summary>The share column. It sorts like <see cref="OnDisk"/>, because the share is the size on disk divided by a constant.</summary>
    public const string Percent = "percent";

    /// <summary>
    /// A comparer for the sort. Text sorts with the culture, ignoring case; numbers sort as numbers.
    /// Equal values sort by name, ascending.
    /// </summary>
    public static IComparer<DirectoryNode> For(SortState sort, CultureInfo? culture = null)
    {
        ArgumentNullException.ThrowIfNull(sort);
        StringComparer names = StringComparer.Create(culture ?? CultureInfo.CurrentCulture, CompareOptions.IgnoreCase);
        int sign = sort.Direction == SortDirection.Ascending ? 1 : -1;

        Func<DirectoryNode, long>? key = sort.Column switch
        {
            Name => null,
            Size => n => n.TotalBytes,
            Files => n => n.TotalFileCount,
            _ => n => n.TotalAllocatedBytes,
        };

        return Comparer<DirectoryNode>.Create((a, b) =>
        {
            int result = key is null
                ? sign * names.Compare(a.Name, b.Name)
                : sign * key(a).CompareTo(key(b));
            return result != 0 ? result : names.Compare(a.Name, b.Name);
        });
    }
}
