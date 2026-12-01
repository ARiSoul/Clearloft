namespace Clearloft.Core.Treemap;

/// <summary>An axis-aligned rectangle in device-independent pixels.</summary>
public readonly record struct LayoutRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;

    public double Bottom => Y + Height;

    public double Area => Width * Height;

    public bool Contains(double x, double y) => x >= X && x < Right && y >= Y && y < Bottom;

    /// <summary>Shrinks the rectangle on every side; never below zero size.</summary>
    public LayoutRect Deflate(double left, double top, double right, double bottom) => new(
        X + left,
        Y + top,
        Math.Max(0, Width - left - right),
        Math.Max(0, Height - top - bottom));
}

/// <summary>
/// The squarified treemap layout (Bruls, Huizing and van Wijk, 2000): it fills a rectangle with
/// one rectangle per weight, with areas proportional to the weights, and keeps each rectangle
/// as close to a square as it can, so small items stay visible and easy to compare.
/// </summary>
public static class Squarify
{
    /// <param name="weights">Positive weights, largest first, for the best result.</param>
    /// <returns>One rectangle per weight, in the same order.</returns>
    public static LayoutRect[] Layout(IReadOnlyList<double> weights, LayoutRect bounds)
    {
        ArgumentNullException.ThrowIfNull(weights);
        var result = new LayoutRect[weights.Count];
        double total = 0;
        foreach (double weight in weights)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(weight);
            total += weight;
        }

        if (weights.Count == 0 || total <= 0 || bounds.Area <= 0)
        {
            return result;
        }

        // Work in area units: each weight becomes the area it must cover.
        double scale = bounds.Area / total;
        LayoutRect free = bounds;
        int start = 0;

        while (start < weights.Count)
        {
            double side = Math.Min(free.Width, free.Height);
            int end = start;
            double rowArea = 0;
            double best = double.MaxValue;

            // Grow the row while the worst aspect ratio in it gets better.
            while (end < weights.Count)
            {
                double area = weights[end] * scale;
                double candidate = WorstRatio(weights, start, end, rowArea + area, side, scale);
                if (end > start && candidate > best)
                {
                    break;
                }

                best = candidate;
                rowArea += area;
                end++;
            }

            free = PlaceRow(weights, start, end, rowArea, scale, free, result);
            start = end;
        }

        return result;
    }

    /// <summary>The worst (largest) aspect ratio of the items start..end in a row of the given area.</summary>
    private static double WorstRatio(IReadOnlyList<double> weights, int start, int end, double rowArea, double side, double scale)
    {
        if (rowArea <= 0 || side <= 0)
        {
            return double.MaxValue;
        }

        double max = 0;
        double min = double.MaxValue;
        for (int i = start; i <= end; i++)
        {
            double area = weights[i] * scale;
            max = Math.Max(max, area);
            min = Math.Min(min, area);
        }

        if (min <= 0)
        {
            return double.MaxValue;
        }

        double sideSquared = side * side;
        double rowSquared = rowArea * rowArea;
        return Math.Max(sideSquared * max / rowSquared, rowSquared / (sideSquared * min));
    }

    /// <summary>Lays the row along the shorter side of the free space, and returns what is left.</summary>
    private static LayoutRect PlaceRow(
        IReadOnlyList<double> weights,
        int start,
        int end,
        double rowArea,
        double scale,
        LayoutRect free,
        LayoutRect[] result)
    {
        bool horizontal = free.Width >= free.Height; // the row is a column on the left
        double length = horizontal ? free.Height : free.Width;
        double thickness = length > 0 ? rowArea / length : 0;
        double position = horizontal ? free.Y : free.X;

        for (int i = start; i < end; i++)
        {
            double area = weights[i] * scale;
            double extent = thickness > 0 ? area / thickness : 0;

            // The last item takes the rest, so rounding never leaves a gap.
            if (i == end - 1)
            {
                extent = (horizontal ? free.Bottom : free.Right) - position;
            }

            result[i] = horizontal
                ? new LayoutRect(free.X, position, thickness, extent)
                : new LayoutRect(position, free.Y, extent, thickness);
            position += extent;
        }

        return horizontal
            ? new LayoutRect(free.X + thickness, free.Y, Math.Max(0, free.Width - thickness), free.Height)
            : new LayoutRect(free.X, free.Y + thickness, free.Width, Math.Max(0, free.Height - thickness));
    }
}
