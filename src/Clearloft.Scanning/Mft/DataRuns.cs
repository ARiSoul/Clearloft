namespace Clearloft.Scanning.Mft;

/// <summary>A run of clusters of a non-resident attribute. A negative LCN is a sparse run (no clusters on disk).</summary>
internal readonly record struct Extent(long Lcn, long ClusterCount)
{
    public bool IsSparse => Lcn < 0;
}

/// <summary>Decodes NTFS mapping pairs ("data runs"): where the clusters of an attribute are on the volume.</summary>
internal static class DataRuns
{
    /// <exception cref="InvalidDataException">The runs are truncated or malformed.</exception>
    public static List<Extent> Decode(ReadOnlySpan<byte> runs)
    {
        var extents = new List<Extent>();
        long lcn = 0;
        int i = 0;

        while (i < runs.Length && runs[i] != 0)
        {
            int header = runs[i++];
            int lengthSize = header & 0x0F;
            int offsetSize = header >> 4;
            if (lengthSize is 0 or > 8 || offsetSize > 8 || i + lengthSize + offsetSize > runs.Length)
            {
                throw new InvalidDataException("Malformed data run.");
            }

            long clusters = ReadUnsigned(runs.Slice(i, lengthSize));
            i += lengthSize;

            if (offsetSize == 0)
            {
                extents.Add(new Extent(-1, clusters)); // Sparse: no clusters on disk.
                continue;
            }

            // Each offset is relative to the previous run's start, and signed.
            lcn += ReadSigned(runs.Slice(i, offsetSize));
            i += offsetSize;
            extents.Add(new Extent(lcn, clusters));
        }

        return extents;
    }

    private static long ReadUnsigned(ReadOnlySpan<byte> bytes)
    {
        long value = 0;
        for (int b = bytes.Length - 1; b >= 0; b--)
        {
            value = (value << 8) | bytes[b];
        }

        return value;
    }

    private static long ReadSigned(ReadOnlySpan<byte> bytes)
    {
        long value = ReadUnsigned(bytes);
        int bits = bytes.Length * 8;
        if (bits < 64 && (bytes[^1] & 0x80) != 0)
        {
            value -= 1L << bits; // Sign-extend.
        }

        return value;
    }
}
