using Clearloft.App.Services;
using Clearloft.Localization;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Clearloft.App.Views;

/// <summary>
/// The space of the Memory view: a divider sets the height of the top pane (numbers, focus mode, warnings), and a
/// button collapses the top card to its main numbers. Both choices are kept in the settings.
/// </summary>
public sealed partial class MemoryView
{
    /// <summary>The top pane never gets smaller than this: the main numbers stay in view.</summary>
    private const double MinTopPaneHeight = 56;

    /// <summary>The lists never get less than this height from the divider.</summary>
    private const double MinListsHeight = 200;

    private const double ExpandedBarHeight = 12;
    private const double CollapsedBarHeight = 8;

    private const string ChevronUp = "";
    private const string ChevronDown = "";

    private readonly ISettingsStore _settings = new JsonSettingsStore();
    private bool _dragging;
    private double _dragStartY;
    private double _dragStartHeight;

    partial void InitializeLayout()
    {
        AppSettings settings = _settings.Load();
        ApplyCollapsed(settings.MemoryDetailsCollapsed);
        if (settings.MemoryTopPaneHeight is { } height)
        {
            TopPane.Height = height;
        }

        SizeChanged += (_, _) => ClampTopPane();
        Divider.PointerEntered += (_, _) => ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeNorthSouth);
        Divider.PointerExited += (_, _) =>
        {
            if (!_dragging)
            {
                ProtectedCursor = null;
            }
        };
    }

    private void CollapseButton_Click(object sender, RoutedEventArgs e)
    {
        bool collapse = CompactLegend.Visibility != Visibility.Visible;
        ApplyCollapsed(collapse);
        Save(s => s with { MemoryDetailsCollapsed = collapse });
    }

    /// <summary>
    /// Collapsed, the card keeps its main line, the bar (thinner) and a short legend with percentages and committed
    /// memory; the full legend, kernel pools, compressed memory, the link and the focus description are hidden.
    /// </summary>
    private void ApplyCollapsed(bool collapsed)
    {
        Visibility details = collapsed ? Visibility.Collapsed : Visibility.Visible;
        FullLegend.Visibility = details;
        CommitRow.Visibility = details;
        MoreDetails.Visibility = details;
        FocusDescription.Visibility = details;
        CompactLegend.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        CompositionBar.Height = collapsed ? CollapsedBarHeight : ExpandedBarHeight;
        CollapseGlyph.Glyph = collapsed ? ChevronDown : ChevronUp;
        string name = Loc.Get(collapsed ? "Memory_ShowMore" : "Memory_ShowLess");
        AutomationProperties.SetName(CollapseButton, name);
        ToolTipService.SetToolTip(CollapseButton, name);
    }

    private void Divider_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _dragging = Divider.CapturePointer(e.Pointer);
        _dragStartY = e.GetCurrentPoint(this).Position.Y;
        _dragStartHeight = TopPane.ActualHeight;
        e.Handled = true;
    }

    private void Divider_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        double delta = e.GetCurrentPoint(this).Position.Y - _dragStartY;
        TopPane.Height = Math.Clamp(_dragStartHeight + delta, MinTopPaneHeight, MaxTopPaneHeight());
        e.Handled = true;
    }

    private void Divider_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_dragging)
        {
            Divider.ReleasePointerCapture(e.Pointer);
        }
    }

    private void Divider_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        ProtectedCursor = null;
        double height = TopPane.Height;
        Save(s => s with { MemoryTopPaneHeight = double.IsNaN(height) ? null : height });
    }

    /// <summary>A double-click gives the top pane its natural height again.</summary>
    private void Divider_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        TopPane.Height = double.NaN;
        Save(s => s with { MemoryTopPaneHeight = null });
    }

    /// <summary>The tallest top pane that still leaves the lists <see cref="MinListsHeight"/>.</summary>
    private double MaxTopPaneHeight() =>
        Math.Max(MinTopPaneHeight, ActualHeight - MinListsHeight - Divider.ActualHeight);

    /// <summary>A smaller window must not push the lists out of view with a height set for a larger one.</summary>
    private void ClampTopPane()
    {
        if (!double.IsNaN(TopPane.Height) && ActualHeight > 0 && TopPane.Height > MaxTopPaneHeight())
        {
            TopPane.Height = MaxTopPaneHeight();
        }
    }

    private void Save(Func<AppSettings, AppSettings> change) => _settings.Save(change(_settings.Load()));
}
