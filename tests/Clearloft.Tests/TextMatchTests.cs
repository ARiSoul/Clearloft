using System.Globalization;
using Clearloft.Core.Lists;

namespace Clearloft.Tests;

public sealed class TextMatchTests
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-US");

    [Fact]
    public void Case_is_ignored()
    {
        Assert.Equal(new MatchRange(0, 8), TextMatch.Find("OneDrive", "onedrive", Culture));
    }

    [Fact]
    public void Accents_are_ignored()
    {
        Assert.Equal(new MatchRange(0, 7), TextMatch.Find("Memória", "memoria", Culture));
    }

    [Fact]
    public void The_range_covers_the_original_text()
    {
        MatchRange? range = TextMatch.Find("Café Bar", "cafe", Culture);

        Assert.Equal(new MatchRange(0, 5), range);
    }

    [Fact]
    public void A_blank_query_matches_everything()
    {
        Assert.True(TextMatch.Contains("x", "", Culture));
        Assert.True(TextMatch.Contains("x", null, Culture));
        Assert.Null(TextMatch.Find("x", " ", Culture));
    }

    [Fact]
    public void No_match_gives_null()
    {
        Assert.Null(TextMatch.Find("Windows", "linux", Culture));
        Assert.False(TextMatch.Contains("Windows", "linux", Culture));
        Assert.Null(TextMatch.Find(null, "a", Culture));
    }
}
