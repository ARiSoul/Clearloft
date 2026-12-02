using System.Globalization;
using Clearloft.Core.Lists;

namespace Clearloft.App.ViewModels;

/// <summary>The sort columns of the Largest files list.</summary>
public static class FileColumn
{
    public const string Name = "name";
    public const string OnDisk = "onDisk";
    public const string Size = "size";
    public const string Modified = "modified";

    /// <summary>A comparer for the sort. Equal values sort by name, ascending.</summary>
    public static IComparer<LargestFileViewModel> For(SortState sort, CultureInfo? culture = null)
    {
        ArgumentNullException.ThrowIfNull(sort);
        StringComparer names = StringComparer.Create(culture ?? CultureInfo.CurrentCulture, CompareOptions.IgnoreCase);
        int sign = sort.Direction == SortDirection.Ascending ? 1 : -1;

        Func<LargestFileViewModel, long>? key = sort.Column switch
        {
            Name => null,
            Size => f => f.Bytes,
            Modified => f => f.LastWriteTimeUtc.Ticks,
            _ => f => f.AllocatedBytes,
        };

        return Comparer<LargestFileViewModel>.Create((a, b) =>
        {
            int result = key is null
                ? sign * names.Compare(a.Name, b.Name)
                : sign * key(a).CompareTo(key(b));
            return result != 0 ? result : names.Compare(a.Name, b.Name);
        });
    }
}
