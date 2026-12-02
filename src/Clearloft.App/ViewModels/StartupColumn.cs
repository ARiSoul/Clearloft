using System.Globalization;
using Clearloft.Core.Lists;

namespace Clearloft.App.ViewModels;

/// <summary>
/// The sort columns of the Start with Windows list. This type has no UI dependency: the tests compile it directly.
/// </summary>
public static class StartupColumn
{
    public const string Name = "name";
    public const string Publisher = "publisher";
    public const string MemoryNow = "memoryNow";
    public const string Starts = "starts";

    /// <summary>The direction of a first click: text ascending; memory and Starts descending (on first).</summary>
    public static SortDirection FirstDirection(string column) =>
        column is Name or Publisher ? SortDirection.Ascending : SortDirection.Descending;

    /// <summary>
    /// A comparer for the sort. A missing value (no memory because the app does not run, no publisher) sorts last in
    /// both directions. Descending Starts puts the entries that are on first. Equal values sort by name, ascending.
    /// </summary>
    public static IComparer<StartupAppItemViewModel> For(SortState sort, CultureInfo? culture = null)
    {
        ArgumentNullException.ThrowIfNull(sort);
        StringComparer text = StringComparer.Create(culture ?? CultureInfo.CurrentCulture, CompareOptions.IgnoreCase);
        int sign = sort.Direction == SortDirection.Ascending ? 1 : -1;

        Func<StartupAppItemViewModel, StartupAppItemViewModel, int> compare = sort.Column switch
        {
            Name => (a, b) => sign * text.Compare(a.Name, b.Name),
            Publisher => (a, b) => CompareText(a.Publisher, b.Publisher, text, sign),
            Starts => (a, b) => sign * a.IsOn.CompareTo(b.IsOn),
            _ => (a, b) => CompareBytes(a.PrivateBytes, b.PrivateBytes, sign),
        };

        return Comparer<StartupAppItemViewModel>.Create((a, b) =>
        {
            int result = compare(a, b);
            return result != 0 ? result : text.Compare(a.Name, b.Name);
        });
    }

    /// <summary>An empty text is missing: it sorts after every present text.</summary>
    private static int CompareText(string? a, string? b, StringComparer text, int sign)
    {
        bool aMissing = string.IsNullOrEmpty(a);
        bool bMissing = string.IsNullOrEmpty(b);
        return aMissing || bMissing ? aMissing.CompareTo(bMissing) : sign * text.Compare(a, b);
    }

    /// <summary>A null value is missing: it sorts after every present value.</summary>
    private static int CompareBytes(long? a, long? b, int sign) =>
        a is long x && b is long y ? sign * x.CompareTo(y) : (a is null).CompareTo(b is null);
}
