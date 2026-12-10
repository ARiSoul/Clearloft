using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Clearloft.App.Controls;

/// <summary>
/// Shows a long path on one line, with the cut in the middle. It has two text blocks that trim: the start of the path,
/// and the name at its end. The start gives up its space first. The name trims only when it is wider than the rest.
/// </summary>
public sealed partial class PathPanel : Panel
{
    /// <summary>The space that the start keeps next to a very long name.</summary>
    private const double MinimumStart = 130;

    protected override Size MeasureOverride(Size availableSize)
    {
        UIElement start = Children[0];
        UIElement name = Children[1];

        start.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        double kept = Math.Min(Math.Min(start.DesiredSize.Width, MinimumStart), availableSize.Width);
        name.Measure(new Size(availableSize.Width - kept, availableSize.Height));
        start.Measure(new Size(Math.Max(0, availableSize.Width - name.DesiredSize.Width), availableSize.Height));

        return new Size(
            Math.Min(start.DesiredSize.Width + name.DesiredSize.Width, availableSize.Width),
            Math.Max(start.DesiredSize.Height, name.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        UIElement start = Children[0];
        UIElement name = Children[1];

        double nameWidth = Math.Min(name.DesiredSize.Width, finalSize.Width);
        double startWidth = Math.Min(start.DesiredSize.Width, finalSize.Width - nameWidth);
        start.Arrange(new Rect(0, 0, startWidth, finalSize.Height));
        name.Arrange(new Rect(startWidth, 0, nameWidth, finalSize.Height));
        return finalSize;
    }
}
