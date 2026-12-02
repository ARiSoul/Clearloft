using System.Globalization;
using Clearloft.Core.Lists;

namespace Clearloft.App.ViewModels;

/// <summary>The sort columns of the Memory apps list. The trend is not sortable.</summary>
public static class AppColumn
{
    public const string Name = "name";
    public const string Processes = "processes";
    public const string Private = "private";
    public const string WorkingSet = "workingSet";

    /// <summary>The direction of a first click: the name ascending, numbers descending.</summary>
    public static SortDirection FirstDirection(string column) =>
        column == Name ? SortDirection.Ascending : SortDirection.Descending;

    /// <summary>A comparer for the sort. Equal values sort by name, ascending.</summary>
    public static IComparer<AppMemoryItemViewModel> For(SortState sort, CultureInfo? culture = null)
    {
        ArgumentNullException.ThrowIfNull(sort);
        StringComparer names = StringComparer.Create(culture ?? CultureInfo.CurrentCulture, CompareOptions.IgnoreCase);
        int sign = sort.Direction == SortDirection.Ascending ? 1 : -1;

        Func<AppMemoryItemViewModel, long>? key = sort.Column switch
        {
            Name => null,
            Processes => a => a.ProcessCount,
            WorkingSet => a => a.WorkingSetBytes,
            _ => a => a.PrivateBytes,
        };

        return Comparer<AppMemoryItemViewModel>.Create((a, b) =>
        {
            int result = key is null
                ? sign * names.Compare(a.Name, b.Name)
                : sign * key(a).CompareTo(key(b));
            return result != 0 ? result : names.Compare(a.Name, b.Name);
        });
    }
}
