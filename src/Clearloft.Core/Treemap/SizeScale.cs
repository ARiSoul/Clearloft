namespace Clearloft.Core.Treemap;

/// <summary>
/// Maps an item's share of the shown folder to a position on a colour scale, from 0 (smallest)
/// to 1 (largest). The scale is logarithmic: most folders hold well under 1% of a drive, so a
/// linear scale would paint nearly everything with the first colour.
/// </summary>
public static class SizeScale
{
    /// <summary>Shares at or below this (0.01%) are at the start of the scale.</summary>
    public const double SmallestShare = 0.0001;

    /// <returns>0 for <see cref="SmallestShare"/> or less, 0.5 for 1%, 1 for the whole folder.</returns>
    public static double Position(double share)
    {
        if (double.IsNaN(share) || share <= SmallestShare)
        {
            return 0;
        }

        if (share >= 1)
        {
            return 1;
        }

        return Math.Log10(share / SmallestShare) / Math.Log10(1 / SmallestShare);
    }

    public static double Position(long bytes, long totalBytes) =>
        totalBytes <= 0 ? 0 : Position((double)bytes / totalBytes);
}
