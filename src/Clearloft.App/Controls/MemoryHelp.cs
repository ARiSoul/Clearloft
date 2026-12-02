using Clearloft.Localization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Clearloft.App.Controls;

/// <summary>
/// The page "How memory works": one section per topic, in a dialog. Each topic has a title, a short
/// text (the ⓘ flyout, also the start of its section) and the rest of its section, in the string tables
/// as <c>Help_{Topic}_Title</c>, <c>Help_{Topic}_Short</c> and <c>Help_{Topic}_Rest</c>.
/// </summary>
public static class MemoryHelp
{
    public const string Bar = "Bar";
    public const string Committed = "Committed";
    public const string Pools = "Pools";
    public const string Compressed = "Compressed";
    public const string Focus = "Focus";
    public const string NoButton = "NoButton";
    public const string Apps = "Apps";
    public const string Restart = "Restart";
    public const string Startup = "Startup";

    /// <summary>The sections of the page, in order. <see cref="NoButton"/> has no short text and no ⓘ.</summary>
    public static readonly IReadOnlyList<string> Topics = (string[])[Bar, Committed, Pools, Compressed, Focus, NoButton, Apps, Restart, Startup];

    private static bool _showing;

    public static string Title(string topic) => Loc.Get($"Help_{topic}_Title");

    /// <summary>The ⓘ text: the first sentences of the topic's section.</summary>
    public static string Short(string topic) => topic == NoButton ? string.Empty : Loc.Get($"Help_{topic}_Short");

    /// <summary>The whole section: the short text, then the rest.</summary>
    public static string Full(string topic) =>
        string.Join(" ", new[] { Short(topic), Loc.Get($"Help_{topic}_Rest") }.Where(s => s.Length > 0));

    /// <summary>Shows the page, scrolled to <paramref name="topic"/> (or its start when null). One page at a time.</summary>
    public static async Task ShowAsync(XamlRoot root, string? topic = null)
    {
        if (_showing)
        {
            return;
        }

        _showing = true;
        try
        {
            var sections = new StackPanel { Spacing = 16 };
            sections.Children.Add(new TextBlock
            {
                Text = Loc.Get("Help_Intro"),
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            });

            FrameworkElement? target = null;
            foreach (string t in Topics)
            {
                var section = new StackPanel { Spacing = 4 };
                section.Children.Add(new TextBlock
                {
                    Text = Title(t),
                    Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
                    TextWrapping = TextWrapping.Wrap,
                });
                section.Children.Add(new TextBlock
                {
                    Text = Full(t),
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                });
                sections.Children.Add(section);
                if (t == topic)
                {
                    target = section;
                }
            }

            var scroller = new ScrollViewer
            {
                Content = sections,
                MaxHeight = 420,
                Padding = new Thickness(0, 0, 16, 0),
            };

            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = Loc.Get("Help_Title"),
                Content = scroller,
                CloseButtonText = Loc.Get("Help_Close"),
                DefaultButton = ContentDialogButton.Close,
                Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            };

            if (target is not null)
            {
                dialog.Opened += (_, _) => target.StartBringIntoView(new BringIntoViewOptions
                {
                    VerticalAlignmentRatio = 0,
                    AnimationDesired = false,
                });
            }

            await dialog.ShowAsync();
        }
        finally
        {
            _showing = false;
        }
    }
}
