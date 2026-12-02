using Clearloft.Localization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Clearloft.App.Controls;

/// <summary>
/// A small ⓘ button next to a concept. A click opens its short explanation and a "Learn more" link
/// to the page "How memory works", at that concept's section.
/// </summary>
public sealed partial class InfoTip : Button
{
    private const string InfoGlyph = "";

    public static readonly DependencyProperty TopicProperty = DependencyProperty.Register(
        nameof(Topic), typeof(string), typeof(InfoTip), new PropertyMetadata(string.Empty, OnTopicChanged));

    public InfoTip()
    {
        // The glyph takes the button's theme foreground, so it follows a light/dark switch. 14 + 2 × 5 = 24 px,
        // the smallest target size for a pointer (WCAG 2.2, 2.5.8).
        Content = new FontIcon { Glyph = InfoGlyph, FontSize = 14 };
        Padding = new Thickness(5);
        MinWidth = 0;
        MinHeight = 0;
        VerticalAlignment = VerticalAlignment.Center;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        BorderThickness = new Thickness(0);
        Click += (_, _) => ShowFlyout();
    }

    /// <summary>One of the <see cref="MemoryHelp"/> topics.</summary>
    public string Topic
    {
        get => (string)GetValue(TopicProperty);
        set => SetValue(TopicProperty, value);
    }

    private static void OnTopicChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var tip = (InfoTip)d;
        string title = MemoryHelp.Title(tip.Topic);
        AutomationProperties.SetName(tip, Loc.Format("Help_About", title));
        ToolTipService.SetToolTip(tip, title);
    }

    private void ShowFlyout()
    {
        var learnMore = new HyperlinkButton { Content = Loc.Get("Help_LearnMore"), Padding = new Thickness(0) };
        AutomationProperties.SetName(learnMore, $"{Loc.Get("Help_LearnMore")}: {MemoryHelp.Title(Topic)}");
        var panel = new StackPanel { Spacing = 8, MaxWidth = 340 };
        panel.Children.Add(new TextBlock
        {
            Text = MemoryHelp.Title(Topic),
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock { Text = MemoryHelp.Short(Topic), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(learnMore);

        var flyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.Bottom };
        learnMore.Click += async (_, _) =>
        {
            flyout.Hide();
            await MemoryHelp.ShowSafelyAsync(XamlRoot, Topic);
        };
        flyout.ShowAt(this);
    }
}
