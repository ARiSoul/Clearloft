using Clearloft.Core.Lists;

namespace Clearloft.Tests;

public sealed class SortStateTests
{
    [Fact]
    public void The_same_column_flips_the_direction()
    {
        var state = new SortState("name", SortDirection.Ascending);

        SortState flipped = state.Toggle("name", SortDirection.Descending);
        SortState back = flipped.Toggle("name", SortDirection.Descending);

        Assert.Equal(new SortState("name", SortDirection.Descending), flipped);
        Assert.Equal(new SortState("name", SortDirection.Ascending), back);
    }

    [Fact]
    public void Another_column_starts_with_its_first_direction()
    {
        var state = new SortState("name", SortDirection.Ascending);

        Assert.Equal(new SortState("size", SortDirection.Descending), state.Toggle("size", SortDirection.Descending));
    }
}
