using System.Globalization;

namespace Clearloft.Core.Lists;

/// <summary>A run of characters in the original text: where it starts and how many characters it covers.</summary>
public readonly record struct MatchRange(int Start, int Length);

/// <summary>Search-box matching: ignores case and accents, and finds the query anywhere in the text.</summary>
public static class TextMatch
{
    private const CompareOptions Options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    /// <summary>
    /// Finds the first match of <paramref name="query"/> in <paramref name="text"/>. Returns null when
    /// the query is blank or does not match. The range covers the matched characters of the original text.
    /// </summary>
    public static MatchRange? Find(string? text, string? query, CultureInfo? culture = null)
    {
        if (string.IsNullOrWhiteSpace(query) || string.IsNullOrEmpty(text))
        {
            return null;
        }

        CompareInfo compare = (culture ?? CultureInfo.CurrentCulture).CompareInfo;
        int start = compare.IndexOf(text, query, Options, out int length);
        return start < 0 ? null : new MatchRange(start, length);
    }

    /// <summary>True when the query is blank, or when it matches the text.</summary>
    public static bool Contains(string? text, string? query, CultureInfo? culture = null) =>
        string.IsNullOrWhiteSpace(query) || Find(text, query, culture) is not null;
}
