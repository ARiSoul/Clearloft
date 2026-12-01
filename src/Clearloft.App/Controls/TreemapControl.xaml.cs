using System.Numerics;
using Clearloft.Core;
using Clearloft.Core.Treemap;
using Clearloft.Localization;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace Clearloft.App.Controls;

public sealed class TreemapItemEventArgs(TreemapItem item, Point position) : EventArgs
{
    public TreemapItem Item { get; } = item;

    /// <summary>Where the pointer was, relative to the control.</summary>
    public Point Position { get; } = position;
}

/// <summary>
/// Draws a folder as a squarified treemap. Each rectangle is a Composition sprite, so redrawing
/// thousands of them stays smooth. Colour follows the top-level branch; deeper levels are lighter.
/// </summary>
public sealed partial class TreemapControl : UserControl
{
    public static readonly DependencyProperty RootProperty = DependencyProperty.Register(
        nameof(Root),
        typeof(DirectoryNode),
        typeof(TreemapControl),
        new PropertyMetadata(null, static (d, _) => ((TreemapControl)d).ScheduleRender()));

    private const int MaxLabels = 300;
    private const double MinLabelWidth = 44;
    private const double MinLabelHeight = 14;

    // A soft, light palette: dark text reads well on every colour, in light and dark theme.
    private static readonly Color[] Palette =
    [
        Color.FromArgb(255, 0x7F, 0xB3, 0xE8), // blue
        Color.FromArgb(255, 0x8F, 0xD1, 0x9E), // green
        Color.FromArgb(255, 0xF2, 0xB8, 0x6B), // orange
        Color.FromArgb(255, 0xC9, 0xA3, 0xE6), // purple
        Color.FromArgb(255, 0xF0, 0x9A, 0x9A), // red
        Color.FromArgb(255, 0x7F, 0xD4, 0xD0), // teal
        Color.FromArgb(255, 0xE8, 0xD3, 0x6F), // yellow
        Color.FromArgb(255, 0xF2, 0xA6, 0xC8), // pink
        Color.FromArgb(255, 0xA8, 0xC3, 0x7A), // olive
        Color.FromArgb(255, 0x9F, 0xB0, 0xD9), // slate
    ];

    private static readonly Color FilesTint = Color.FromArgb(255, 0xC8, 0xC8, 0xC8);
    private static readonly Color LabelColor = Color.FromArgb(255, 0x1B, 0x1B, 0x1B);

    private readonly Dictionary<(int Branch, int Depth, bool Files), CompositionBrush> _brushes = [];
    private readonly DispatcherQueueTimer _renderTimer;
    private Compositor? _compositor;
    private ContainerVisual? _container;
    private ShapeVisual? _highlight;
    private CompositionRectangleGeometry? _highlightGeometry;
    private IReadOnlyList<TreemapItem> _items = [];
    private TreemapItem? _hovered;

    public TreemapControl()
    {
        InitializeComponent();
        _renderTimer = DispatcherQueue.CreateTimer();
        _renderTimer.Interval = TimeSpan.FromMilliseconds(80);
        _renderTimer.IsRepeating = false;
        _renderTimer.Tick += (_, _) => Render();
        Loaded += (_, _) => ScheduleRender();
    }

    /// <summary>The pointer moved onto another item, or off all items (null).</summary>
    public event EventHandler<TreemapItem?>? ItemHovered;

    /// <summary>A folder with subfolders was clicked.</summary>
    public event EventHandler<TreemapItemEventArgs>? FolderInvoked;

    /// <summary>An item was right-clicked.</summary>
    public event EventHandler<TreemapItemEventArgs>? ItemContextRequested;

    public DirectoryNode? Root
    {
        get => (DirectoryNode?)GetValue(RootProperty);
        set => SetValue(RootProperty, value);
    }

    private void ScheduleRender()
    {
        _renderTimer.Stop();
        _renderTimer.Start();
    }

    private void EnsureVisuals()
    {
        if (_compositor is not null)
        {
            return;
        }

        _compositor = ElementCompositionPreview.GetElementVisual(VisualHost).Compositor;
        _container = _compositor.CreateContainerVisual();
        ElementCompositionPreview.SetElementChildVisual(VisualHost, _container);

        _highlightGeometry = _compositor.CreateRectangleGeometry();
        CompositionSpriteShape outline = _compositor.CreateSpriteShape(_highlightGeometry);
        outline.StrokeBrush = _compositor.CreateColorBrush(Colors.White);
        outline.StrokeThickness = 2;
        _highlight = _compositor.CreateShapeVisual();
        _highlight.Shapes.Add(outline);
        _highlight.IsVisible = false;
    }

    private void Render()
    {
        double width = Surface.ActualWidth;
        double height = Surface.ActualHeight;
        DirectoryNode? root = Root;
        if (width < 10 || height < 10 || Visibility != Visibility.Visible)
        {
            return; // Drawn when it becomes visible: SizeChanged schedules it again.
        }

        EnsureVisuals();
        _container!.Children.RemoveAll();
        LabelLayer.Children.Clear();
        _hovered = null;
        _items = root is null ? [] : TreemapBuilder.Build(root, new LayoutRect(0, 0, width, height));

        foreach (TreemapItem item in _items)
        {
            SpriteVisual sprite = _compositor!.CreateSpriteVisual();
            sprite.Offset = new Vector3((float)item.Bounds.X, (float)item.Bounds.Y, 0);
            sprite.Size = new Vector2((float)item.Bounds.Width, (float)item.Bounds.Height);
            sprite.Brush = BrushFor(item);
            _container.Children.InsertAtTop(sprite);
        }

        _highlight!.Size = new Vector2((float)width, (float)height);
        _highlight.IsVisible = false;
        _container.Children.InsertAtTop(_highlight);

        AddLabels();
        ItemHovered?.Invoke(this, null);
    }

    private void AddLabels()
    {
        int count = 0;
        foreach (TreemapItem item in _items)
        {
            LayoutRect label = item.Label;
            if (label.Width < MinLabelWidth || label.Height < MinLabelHeight)
            {
                continue;
            }

            var text = new TextBlock
            {
                Text = item.IsFiles ? Loc.Format("Row_Files", item.Node.OwnFileCount) : item.Node.Name,
                FontSize = 11,
                Foreground = new SolidColorBrush(LabelColor),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                Width = Math.Max(0, label.Width - 6),
                MaxHeight = label.Height,
            };

            Canvas.SetLeft(text, label.X + 3);
            Canvas.SetTop(text, label.Y + 1);
            LabelLayer.Children.Add(text);

            if (++count >= MaxLabels)
            {
                break;
            }
        }
    }

    private CompositionBrush BrushFor(TreemapItem item)
    {
        int branch = Math.Max(0, item.Branch) % Palette.Length;
        int depth = Math.Min(item.Depth, 6);
        var key = (branch, depth, item.IsFiles);
        if (_brushes.TryGetValue(key, out CompositionBrush? cached))
        {
            return cached;
        }

        Color baseColor = Palette[branch];
        if (item.IsFiles)
        {
            baseColor = Blend(baseColor, FilesTint, 0.55);
        }

        // Deeper levels are lighter, so nesting shows; the gradient gives a soft "cushion" look.
        Color color = Blend(baseColor, Colors.White, depth * 0.07);
        CompositionLinearGradientBrush brush = _compositor!.CreateLinearGradientBrush();
        brush.StartPoint = new Vector2(0, 0);
        brush.EndPoint = new Vector2(1, 1);
        brush.ColorStops.Add(_compositor.CreateColorGradientStop(0, Blend(color, Colors.White, 0.22)));
        brush.ColorStops.Add(_compositor.CreateColorGradientStop(1, Blend(color, Colors.Black, 0.12)));
        _brushes[key] = brush;
        return brush;
    }

    private static Color Blend(Color from, Color to, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        return Color.FromArgb(
            255,
            (byte)(from.R + ((to.R - from.R) * amount)),
            (byte)(from.G + ((to.G - from.G) * amount)),
            (byte)(from.B + ((to.B - from.B) * amount)));
    }

    private TreemapItem? ItemAt(Point point) => TreemapBuilder.HitTest(_items, point.X, point.Y);

    private void Highlight(TreemapItem? item)
    {
        if (_highlight is null || _highlightGeometry is null)
        {
            return;
        }

        _highlight.IsVisible = item is not null;
        if (item is not null)
        {
            _highlightGeometry.Offset = new Vector2((float)item.Bounds.X + 1, (float)item.Bounds.Y + 1);
            _highlightGeometry.Size = new Vector2(
                (float)Math.Max(0, item.Bounds.Width - 2),
                (float)Math.Max(0, item.Bounds.Height - 2));
        }
    }

    private void Surface_SizeChanged(object sender, SizeChangedEventArgs e) => ScheduleRender();

    private void Surface_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        TreemapItem? item = ItemAt(e.GetCurrentPoint(Surface).Position);
        if (!ReferenceEquals(item, _hovered))
        {
            _hovered = item;
            Highlight(item);
            ItemHovered?.Invoke(this, item);
        }
    }

    private void Surface_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _hovered = null;
        Highlight(null);
        ItemHovered?.Invoke(this, null);
    }

    private void Surface_Tapped(object sender, TappedRoutedEventArgs e)
    {
        Point position = e.GetPosition(Surface);
        if (ItemAt(position) is { IsFiles: false } item && item.Node.Children.Count > 0)
        {
            FolderInvoked?.Invoke(this, new TreemapItemEventArgs(item, position));
        }
    }

    private void Surface_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        Point position = e.GetPosition(Surface);
        if (ItemAt(position) is { } item)
        {
            e.Handled = true;
            ItemContextRequested?.Invoke(this, new TreemapItemEventArgs(item, position));
        }
    }
}
