namespace Clearloft.Core.Lists;

public enum SortDirection
{
    Ascending,
    Descending,
}

/// <summary>The column a list is sorted by, and the direction.</summary>
public sealed record SortState(string Column, SortDirection Direction)
{
    /// <summary>
    /// The state after a click on a column header. The same column flips the direction;
    /// another column starts with <paramref name="firstDirection"/>.
    /// </summary>
    public SortState Toggle(string column, SortDirection firstDirection) =>
        string.Equals(column, Column, StringComparison.Ordinal)
            ? this with { Direction = Direction == SortDirection.Ascending ? SortDirection.Descending : SortDirection.Ascending }
            : new SortState(column, firstDirection);
}
