using System.Runtime.InteropServices;

namespace Clearloft.Scanning.Mft;

/// <summary>One $FILE_NAME attribute of a record. The name stays in the record buffer.</summary>
internal readonly record struct MftFileName(ulong ParentRecord, byte Namespace, int NameOffset, int NameLength)
{
    public const byte Posix = 0;
    public const byte Win32 = 1;
    public const byte Dos = 2;
    public const byte Win32AndDos = 3;
}

/// <summary>The parts of an MFT file record that Clearloft needs. Reused for every record.</summary>
internal sealed class MftRecord
{
    public bool InUse { get; set; }

    public bool IsDirectory { get; set; }

    /// <summary>Record number of the base record, or 0 when this is a base record.</summary>
    public ulong BaseRecord { get; set; }

    public bool HasAttributeList { get; set; }

    public uint StandardAttributes { get; set; }

    /// <summary>The tag of the $REPARSE_POINT attribute, or 0.</summary>
    public uint ReparseTag { get; set; }

    /// <summary>
    /// True for junctions and symbolic links ("name surrogates"), which point elsewhere. Other
    /// reparse points, such as OneDrive placeholders, are ordinary folders with real contents.
    /// </summary>
    public bool IsLink => (ReparseTag & 0x2000_0000) != 0;

    public long LastWriteTime { get; set; }

    /// <summary>True when the unnamed $DATA attribute, or its first extent (VCN 0), is in this record.</summary>
    public bool HasData { get; set; }

    public long DataBytes { get; set; }

    public long DataAllocated { get; set; }

    /// <summary>Where the mapping pairs of a non-resident unnamed $DATA attribute are, in the record buffer.</summary>
    public int DataRunsOffset { get; set; }

    public int DataRunsLength { get; set; }

    /// <summary>The first VCN that the data runs above describe (0 for the first extent).</summary>
    public long DataRunsVcn { get; set; }

    /// <summary>A resident $ATTRIBUTE_LIST value, in the record buffer.</summary>
    public int AttributeListOffset { get; set; }

    public int AttributeListLength { get; set; }

    /// <summary>A non-resident $ATTRIBUTE_LIST: its runs in the record buffer, and its real size.</summary>
    public int AttributeListRunsOffset { get; set; }

    public int AttributeListRunsLength { get; set; }

    public long AttributeListSize { get; set; }

    public List<MftFileName> Names { get; } = new(2);

    public void Reset()
    {
        InUse = false;
        IsDirectory = false;
        BaseRecord = 0;
        HasAttributeList = false;
        StandardAttributes = 0;
        ReparseTag = 0;
        LastWriteTime = 0;
        HasData = false;
        DataBytes = 0;
        DataAllocated = 0;
        DataRunsOffset = 0;
        DataRunsLength = 0;
        DataRunsVcn = 0;
        AttributeListOffset = 0;
        AttributeListLength = 0;
        AttributeListRunsOffset = 0;
        AttributeListRunsLength = 0;
        AttributeListSize = 0;
        Names.Clear();
    }

    /// <summary>The long name: Win32 or POSIX before the 8.3 DOS name. -1 when there is none.</summary>
    public int BestNameIndex()
    {
        int best = -1;
        for (int i = 0; i < Names.Count; i++)
        {
            if (Names[i].Namespace != MftFileName.Dos)
            {
                return i;
            }

            best = i;
        }

        return best;
    }
}

/// <summary>Parses NTFS file records ("FILE" records of the MFT).</summary>
internal static class MftRecordParser
{
    public const ulong RecordNumberMask = 0x0000_FFFF_FFFF_FFFF;

    private const uint FileSignature = 0x454C_4946; // "FILE"
    private const uint EndMarker = 0xFFFF_FFFF;

    private const uint StandardInformation = 0x10;
    private const uint AttributeList = 0x20;
    private const uint FileName = 0x30;
    private const uint Data = 0x80;
    private const uint ReparsePoint = 0xC0;

    private const ushort InUseFlag = 0x0001;
    private const ushort DirectoryFlag = 0x0002;
    private const ushort CompressedOrSparse = 0x0001 | 0x8000;

    /// <summary>True for a record that holds a file or folder now. A cheap test before the full parse.</summary>
    public static bool IsInUse(ReadOnlySpan<byte> record) =>
        record.Length >= 24 &&
        Read<uint>(record, 0) == FileSignature &&
        (Read<ushort>(record, 22) & InUseFlag) != 0;

    /// <summary>
    /// Undoes the "update sequence" protection: the last two bytes of each 512-byte stride were
    /// replaced on disk with a check value, and the real bytes are kept in a small array.
    /// </summary>
    /// <returns>False when the check fails, which means a torn or corrupt record.</returns>
    public static bool ApplyFixup(Span<byte> record)
    {
        int arrayOffset = Read<ushort>(record, 4);
        int arrayCount = Read<ushort>(record, 6);
        if (arrayCount < 2 || arrayOffset + (arrayCount * 2) > record.Length)
        {
            return false;
        }

        int strides = arrayCount - 1;
        int strideSize = record.Length / strides;
        if (strideSize < 2 || strideSize * strides != record.Length)
        {
            return false;
        }

        ushort check = Read<ushort>(record, arrayOffset);
        for (int i = 0; i < strides; i++)
        {
            int position = ((i + 1) * strideSize) - 2;
            if (Read<ushort>(record, position) != check)
            {
                return false;
            }

            ushort original = Read<ushort>(record, arrayOffset + 2 + (i * 2));
            MemoryMarshal.Write(record[position..], in original);
        }

        return true;
    }

    /// <summary>Parses a record in place (the fixup changes the buffer).</summary>
    /// <returns>False for a record that is not a valid, in-use file record.</returns>
    public static bool TryParse(Span<byte> record, MftRecord result)
    {
        result.Reset();
        if (!IsInUse(record) || record.Length < 48 || !ApplyFixup(record))
        {
            return false;
        }

        ushort flags = Read<ushort>(record, 22);
        result.InUse = true;
        result.IsDirectory = (flags & DirectoryFlag) != 0;
        result.BaseRecord = Read<ulong>(record, 32) & RecordNumberMask;

        int offset = Read<ushort>(record, 20);
        int used = (int)Math.Min(Read<uint>(record, 24), (uint)record.Length);

        while (offset + 16 <= used)
        {
            uint type = Read<uint>(record, offset);
            if (type == EndMarker)
            {
                break;
            }

            int length = (int)Read<uint>(record, offset + 4);
            if (length < 16 || offset + length > used)
            {
                return false; // Corrupt attribute chain.
            }

            ReadOnlySpan<byte> attribute = record.Slice(offset, length);
            bool nonResident = attribute[8] != 0;
            int nameLength = attribute[9];

            switch (type)
            {
                case StandardInformation when !nonResident:
                    if (TryGetValue(attribute, out int value, out int valueLength) && valueLength >= 36)
                    {
                        result.LastWriteTime = Read<long>(attribute, value + 8);
                        result.StandardAttributes = Read<uint>(attribute, value + 32);
                    }

                    break;

                case AttributeList:
                    result.HasAttributeList = true;
                    if (!nonResident && TryGetValue(attribute, out value, out valueLength))
                    {
                        result.AttributeListOffset = offset + value;
                        result.AttributeListLength = valueLength;
                    }
                    else if (nonResident && attribute.Length >= 64)
                    {
                        int listRuns = Read<ushort>(attribute, 32);
                        if (listRuns > 0 && listRuns < attribute.Length)
                        {
                            result.AttributeListRunsOffset = offset + listRuns;
                            result.AttributeListRunsLength = attribute.Length - listRuns;
                            result.AttributeListSize = Read<long>(attribute, 48);
                        }
                    }

                    break;

                case FileName when !nonResident:
                    if (TryGetValue(attribute, out value, out valueLength) && valueLength >= 66)
                    {
                        int chars = attribute[value + 64];
                        if (66 + (chars * 2) <= valueLength)
                        {
                            result.Names.Add(new MftFileName(
                                Read<ulong>(attribute, value) & RecordNumberMask,
                                attribute[value + 65],
                                offset + value + 66,
                                chars));
                        }
                    }

                    break;

                case Data when nameLength == 0:
                    ReadData(attribute, offset, nonResident, result);
                    break;

                case ReparsePoint when !nonResident:
                    if (TryGetValue(attribute, out value, out valueLength) && valueLength >= 4)
                    {
                        result.ReparseTag = Read<uint>(attribute, value);
                    }

                    break;
            }

            offset += length;
        }

        return true;
    }

    /// <summary>The name of a $FILE_NAME entry, read from the parsed record buffer.</summary>
    public static ReadOnlySpan<char> GetName(ReadOnlySpan<byte> record, MftFileName name) =>
        MemoryMarshal.Cast<byte, char>(record.Slice(name.NameOffset, name.NameLength * 2));

    private static void ReadData(ReadOnlySpan<byte> attribute, int offset, bool nonResident, MftRecord result)
    {
        if (!nonResident)
        {
            // Resident: the data lives inside the record and takes no clusters of its own. Windows
            // reports its allocation as the size rounded up to 8 bytes, so do the same.
            if (TryGetValue(attribute, out _, out int valueLength))
            {
                result.HasData = true;
                result.DataBytes = valueLength;
                result.DataAllocated = (valueLength + 7) & ~7;
            }

            return;
        }

        if (attribute.Length < 64)
        {
            return;
        }

        long lowestVcn = Read<long>(attribute, 16);
        int runs = Read<ushort>(attribute, 32);
        if (result.DataRunsLength == 0 && runs > 0 && runs < attribute.Length)
        {
            result.DataRunsOffset = offset + runs;
            result.DataRunsLength = attribute.Length - runs;
            result.DataRunsVcn = lowestVcn;
        }

        // Only the first extent (VCN 0) carries the sizes; later extents live in other records.
        if (lowestVcn != 0)
        {
            return;
        }

        ushort flags = Read<ushort>(attribute, 12);
        result.HasData = true;
        result.DataBytes = Read<long>(attribute, 48);
        result.DataAllocated = (flags & CompressedOrSparse) != 0 && attribute.Length >= 72
            ? Read<long>(attribute, 64) // Clusters really used by a compressed or sparse stream.
            : Read<long>(attribute, 40);
    }

    /// <summary>
    /// The extension records that hold later extents of the unnamed $DATA attribute, from an
    /// $ATTRIBUTE_LIST value: (first VCN, record number), in VCN order.
    /// </summary>
    public static List<(long Vcn, ulong Record)> DataSegments(ReadOnlySpan<byte> attributeList, ulong ownRecord)
    {
        var segments = new List<(long Vcn, ulong Record)>();
        int position = 0;
        while (position + 26 <= attributeList.Length)
        {
            uint type = Read<uint>(attributeList, position);
            int length = Read<ushort>(attributeList, position + 4);
            if (length < 26 || position + length > attributeList.Length)
            {
                break;
            }

            int nameLength = attributeList[position + 6];
            long vcn = Read<long>(attributeList, position + 8);
            ulong record = Read<ulong>(attributeList, position + 16) & RecordNumberMask;
            if (type == Data && nameLength == 0 && vcn > 0 && record != ownRecord)
            {
                segments.Add((vcn, record));
            }

            position += length;
        }

        segments.Sort(static (a, b) => a.Vcn.CompareTo(b.Vcn));
        return segments;
    }

    private static bool TryGetValue(ReadOnlySpan<byte> attribute, out int valueOffset, out int valueLength)
    {
        valueLength = (int)Read<uint>(attribute, 16);
        valueOffset = Read<ushort>(attribute, 20);
        return valueLength >= 0 && valueOffset >= 24 && valueOffset + valueLength <= attribute.Length;
    }

    private static T Read<T>(ReadOnlySpan<byte> buffer, int offset)
        where T : unmanaged =>
        MemoryMarshal.Read<T>(buffer[offset..]);
}
