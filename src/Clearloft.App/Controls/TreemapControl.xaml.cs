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
        new PropertyMetadata(null, static (d, _) => ((TreemapControl)d).OnRootChanged()));

    private const int MaxLabels = 300;
    private const double MinLabelWidth = 44;
    private const double MinLabelHeight = 14;

    private const int ScaleSteps = 40;

    /// <summary>
    /// The size scale, from the smallest share (light green) through yellow to the largest share
    /// (dark red). Positions come from <see cref="SizeScale.Position(double)"/>.
    /// </summary>
    private static readonly (double Position, Color Color)[] SizeColors =
    [
        (0.00, Color.FromArgb(255, 0xD4, 0xEF, 0xC8)), // light green
        (0.30, Color.FromArgb(255, 0x8C, 0xCB, 0x6E)), // green
        (0.50, Color.FromArgb(255, 0xF2, 0xD3, 0x5B)), // yellow (about 1%)
        (0.72, Color.FromArgb(255, 0xEC, 0x8B, 0x3E)), // orange
        (0.88, Color.FromArgb(255, 0xCF, 0x3B, 0x2E)), // red
        (1.00, Color.FromArgb(255, 0x7A, 0x12, 0x12)), // dark red
    ];

    private static readonly Color FilesTint = Color.FromArgb(255, 0xB4, 0xB4, 0xB4);
    private static readonly Color DarkText = Color.FromArgb(255, 0x1B, 0x1B, 0x1B);
    private static readonly Color LightText = Colors.White;

    private readonly Dictionary<(int Step, bool Files), CompositionBrush> _brushes = [];
    private readonly DispatcherQueueTimer _renderTimer;
    private Compositor? _compositor;
    private ContainerVisual? _container;
    private ShapeVisual? _highlight;
    private CompositionRectangleGeometry? _highlightGeometry;
    private IReadOnlyList<TreemapItem> _items = [];
    private TreemapItem? _hovered;

    /// <summary>True while the tab of the map is on screen. See <see cref="SetShown"/>.</summary>
    private bool _isShown;

    /// <summary>True when the drawing does not match the folder any more.</summary>
    private bool _isOutdated = true;

    /// <summary>Where the pointer is over the map, or null.</summary>
    private Point? _pointer;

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

    /// <summary>
    /// Forgets the drawn items at once. A hidden map draws later, and until then they would keep the old tree in memory.
    /// </summary>
    private void OnRootChanged()
    {
        _items = [];
        _hovered = null;
        ScheduleRender();
    }

    /// <summary>
    /// Draws the same folder again after its content changed. It draws now and not after the delay of a resize, so the
    /// map has no moment without items under the pointer.
    /// </summary>
    public void Refresh()
    {
        // First, for a map that cannot draw yet: the items can hold folders that left the tree.
        _items = [];
        _hovered = null;
        _renderTimer.Stop();
        Render();
    }

    /// <summary>The window says if the map is on screen. A hidden map does not draw; it draws when it shows again.</summary>
    public void SetShown(bool shown)
    {
        if (_isShown == shown)
        {
            return;
        }

        _isShown = shown;
        if (shown && _isOutdated)
        {
            UpdateLayout(); // The window can have another size since the last drawing.
            Refresh();
        }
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
        _isOutdated = true;
        if (!_isShown)
        {
            return;
        }

        double width = Surface.ActualWidth;
        double height = Surface.ActualHeight;
        DirectoryNode? root = Root;
        if (width < 10 || height < 10 || Visibility != Visibility.Visible)
        {
            return; // Drawn when it becomes visible: SizeChanged schedules it again.
        }

        _isOutdated = false;
        EnsureVisuals();
        _container!.Children.RemoveAll();
        LabelLayer.Children.Clear();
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

        // The pointer can rest on the map while it changes: show the item that is under it now.
        Hover(_pointer is { } pointer ? ItemAt(pointer) : null);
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
                Text = item.IsFiles ? Loc.Files(item.Node.OwnFileCount) : item.Node.Name,
                FontSize = 11,
                Foreground = new SolidColorBrush(IsDark(ColorFor(item)) ? LightText : DarkText),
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

    /// <summary>A XAML brush with the same scale, for a legend next to the map.</summary>
    public static LinearGradientBrush CreateLegendBrush()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        foreach ((double position, Color color) in SizeColors)
        {
            brush.GradientStops.Add(new GradientStop { Offset = position, Color = color });
        }

        return brush;
    }

    /// <summary>The scale step of an item: its share of the shown folder, on the logarithmic size scale.</summary>
    private int StepOf(TreemapItem item)
    {
        long total = Root?.TotalAllocatedBytes ?? 0;
        return (int)Math.Round(SizeScale.Position(item.AllocatedBytes, total) * ScaleSteps);
    }

    private Color ColorFor(TreemapItem item)
    {
        Color color = ColorAt((double)StepOf(item) / ScaleSteps);

        // A folder's own files are greyer, so they stand apart from its subfolders.
        return item.IsFiles ? Blend(color, FilesTint, 0.25) : color;
    }

    private CompositionBrush BrushFor(TreemapItem item)
    {
        var key = (StepOf(item), item.IsFiles);
        if (_brushes.TryGetValue(key, out CompositionBrush? cached))
        {
            return cached;
        }

        // The gradient gives each rectangle a soft "cushion" look.
        Color color = ColorFor(item);
        CompositionLinearGradientBrush brush = _compositor!.CreateLinearGradientBrush();
        brush.StartPoint = new Vector2(0, 0);
        brush.EndPoint = new Vector2(1, 1);
        brush.ColorStops.Add(_compositor.CreateColorGradientStop(0, Blend(color, Colors.White, 0.18)));
        brush.ColorStops.Add(_compositor.CreateColorGradientStop(1, Blend(color, Colors.Black, 0.10)));
        _brushes[key] = brush;
        return brush;
    }

    private static Color ColorAt(double position)
    {
        for (int i = 1; i < SizeColors.Length; i++)
        {
            if (position <= SizeColors[i].Position)
            {
                (double startPosition, Color start) = SizeColors[i - 1];
                (double endPosition, Color end) = SizeColors[i];
                return Blend(start, end, (position - startPosition) / (endPosition - startPosition));
            }
        }

        return SizeColors[^1].Color;
    }

    /// <summary>True when white text reads better than dark text on the colour.</summary>
    private static bool IsDark(Color color) =>
        ((0.299 * color.R) + (0.587 * color.G) + (0.114 * color.B)) < 140;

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
        Point position = e.GetCurrentPoint(Surface).Position;
        _pointer = position;
        TreemapItem? item = ItemAt(position);
        if (!ReferenceEquals(item, _hovered))
        {
            Hover(item);
        }
    }

    private void Surface_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _pointer = null;
        Hover(null);
    }

    private void Hover(TreemapItem? item)
    {
        _hovered = item;
        Highlight(item);
        ItemHovered?.Invoke(this, item);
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
