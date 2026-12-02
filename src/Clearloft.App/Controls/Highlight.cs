using Clearloft.Core.Lists;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Clearloft.App.Controls;

/// <summary>
/// Attached property that marks the first match of a search query in a TextBlock.
/// The mark follows the text when the row updates in place.
/// </summary>
public static class Highlight
{
    private const string AccentColorKey = "SystemAccentColor";
    private const double MarkOpacity = 0.35;
    private const long NoToken = -1;

    public static readonly DependencyProperty QueryProperty = DependencyProperty.RegisterAttached(
        "Query", typeof(string), typeof(Highlight), new PropertyMetadata(null, OnQueryChanged));

    private static readonly DependencyProperty TextTokenProperty = DependencyProperty.RegisterAttached(
        "TextToken", typeof(long), typeof(Highlight), new PropertyMetadata(NoToken));

    public static string? GetQuery(TextBlock block) => (string?)block.GetValue(QueryProperty);

    public static void SetQuery(TextBlock block, string? value) => block.SetValue(QueryProperty, value);

    private static void OnQueryChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block)
        {
            return;
        }

        long token = (long)block.GetValue(TextTokenProperty);
        if (string.IsNullOrEmpty(e.NewValue as string))
        {
            if (token != NoToken)
            {
                block.UnregisterPropertyChangedCallback(TextBlock.TextProperty, token);
                block.SetValue(TextTokenProperty, NoToken);
            }
        }
        else if (token == NoToken)
        {
            block.SetValue(
                TextTokenProperty,
                block.RegisterPropertyChangedCallback(TextBlock.TextProperty, (sender, _) => Apply((TextBlock)sender)));
        }

        Apply(block);
    }

    private static void Apply(TextBlock block)
    {
        block.TextHighlighters.Clear();
        MatchRange? match = TextMatch.Find(block.Text, GetQuery(block));
        if (match is not { } range)
        {
            return;
        }

        var highlighter = new TextHighlighter { Background = CreateBrush() };
        highlighter.Ranges.Add(new TextRange { StartIndex = range.Start, Length = range.Length });
        block.TextHighlighters.Add(highlighter);
    }

    private static SolidColorBrush CreateBrush()
    {
        Color accent = Application.Current.Resources[AccentColorKey] is Color color ? color : Colors.Gold;
        return new SolidColorBrush(accent) { Opacity = MarkOpacity };
    }
}
