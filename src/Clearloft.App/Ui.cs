using Clearloft.Cleanup;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Clearloft.App;

/// <summary>Small functions for x:Bind, so the view models stay free of XAML types.</summary>
public static class Ui
{
    private const double IndentPerLevel = 20;

    public static Thickness Indent(int depth) => new(depth * IndentPerLevel, 0, 0, 0);

    public static Visibility VisibleIf(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility CollapsedIf(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility VisibleUnless(bool value, bool hidden) => VisibleIf(value && !hidden);

    public static Visibility CollapsedIfAny(bool first, bool second) => CollapsedIf(first || second);

    public static Brush RiskBackground(CleanupRisk risk) => Resource(risk switch
    {
        CleanupRisk.Safe => "SystemFillColorSuccessBackgroundBrush",
        CleanupRisk.Review => "SystemFillColorCautionBackgroundBrush",
        _ => "SystemFillColorCriticalBackgroundBrush",
    });

    public static Brush RiskForeground(CleanupRisk risk) => Resource(risk switch
    {
        CleanupRisk.Safe => "SystemFillColorSuccessBrush",
        CleanupRisk.Review => "SystemFillColorCautionBrush",
        _ => "SystemFillColorCriticalBrush",
    });

    public static InfoBarSeverity ResultSeverity(bool hasProblems) =>
        hasProblems ? InfoBarSeverity.Warning : InfoBarSeverity.Success;

    /// <summary>
    /// A copy of the points for one polyline. A PointCollection can belong to one shape only, and a list can
    /// bind the same item to more than one container.
    /// </summary>
    public static PointCollection CopyPoints(PointCollection points)
    {
        var copy = new PointCollection();
        foreach (Windows.Foundation.Point point in points)
        {
            copy.Add(point);
        }

        return copy;
    }

    public static Brush CriticalForeground() => Resource("SystemFillColorCriticalBrush");

    private static Brush Resource(string key) => (Brush)Application.Current.Resources[key];
}
