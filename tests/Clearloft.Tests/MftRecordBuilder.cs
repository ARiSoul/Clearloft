using System.Buffers.Binary;
using System.Text;

namespace Clearloft.Tests;

/// <summary>Builds NTFS file records byte by byte, with the update-sequence protection applied.</summary>
internal sealed class MftRecordBuilder
{
    public const int Size = 1024;
    private const int ArrayOffset = 48;
    private const int ArrayCount = 3; // check value + one entry per 512-byte stride
    private const int FirstAttribute = 56;

    private readonly byte[] _record = new byte[Size];
    private int _next = FirstAttribute;
    private ushort _attributeId;

    public MftRecordBuilder(bool inUse = true, bool directory = false, ulong baseRecord = 0)
    {
        Encoding.ASCII.GetBytes("FILE").CopyTo(_record, 0);
        WriteUInt16(4, ArrayOffset);
        WriteUInt16(6, ArrayCount);
        WriteUInt16(16, 1); // sequence number
        WriteUInt16(18, 1); // link count
        WriteUInt16(20, FirstAttribute);
        WriteUInt16(22, (ushort)((inUse ? 1 : 0) | (directory ? 2 : 0)));
        WriteUInt32(28, Size);
        WriteUInt64(32, baseRecord);
    }

    public MftRecordBuilder StandardInformation(uint attributes, long lastWrite = 0)
    {
        byte[] value = new byte[72];
        BinaryPrimitives.WriteInt64LittleEndian(value.AsSpan(8), lastWrite);
        BinaryPrimitives.WriteUInt32LittleEndian(value.AsSpan(32), attributes);
        return Resident(0x10, value);
    }

    public MftRecordBuilder FileName(ulong parent, string name, byte nameSpace = 1)
    {
        byte[] value = new byte[66 + (name.Length * 2)];
        BinaryPrimitives.WriteUInt64LittleEndian(value, parent | (1UL << 48)); // with a sequence number on top
        value[64] = (byte)name.Length;
        value[65] = nameSpace;
        Encoding.Unicode.GetBytes(name).CopyTo(value, 66);
        return Resident(0x30, value);
    }

    public MftRecordBuilder ResidentData(int length, string? streamName = null) =>
        Resident(0x80, new byte[length], streamName);

    public MftRecordBuilder AttributeList() => Resident(0x20, new byte[32]);

    public MftRecordBuilder ReparsePoint(uint tag)
    {
        byte[] value = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(value, tag);
        return Resident(0xC0, value);
    }

    public MftRecordBuilder NonResidentData(
        long size,
        long allocated,
        long totalAllocated = 0,
        ushort flags = 0,
        long lowestVcn = 0,
        byte[]? runs = null,
        string? streamName = null)
    {
        runs ??= [0x11, 0x01, 0x10, 0x00]; // one cluster at LCN 16
        bool compressedOrSparse = (flags & 0x8001) != 0;
        int header = compressedOrSparse ? 72 : 64;
        int nameBytes = (streamName?.Length ?? 0) * 2;
        int runsOffset = header + nameBytes;
        int length = Align8(runsOffset + runs.Length);

        int a = Begin(0x80, length, nonResident: true, streamName, nameOffset: header);
        WriteUInt16(a + 12, flags);
        WriteInt64(a + 16, lowestVcn);
        WriteInt64(a + 24, lowestVcn + 1);
        WriteUInt16(a + 32, (ushort)runsOffset);
        WriteInt64(a + 40, allocated);
        WriteInt64(a + 48, size);
        WriteInt64(a + 56, size);
        if (compressedOrSparse)
        {
            WriteInt64(a + 64, totalAllocated);
        }

        runs.CopyTo(_record, a + runsOffset);
        return this;
    }

    /// <summary>Ends the record and applies the update-sequence protection, as NTFS writes it.</summary>
    public byte[] Build(bool tornWrite = false)
    {
        WriteUInt32(_next, 0xFFFF_FFFF);
        WriteUInt32(24, (uint)(_next + 8));

        const ushort check = 0x0042;
        WriteUInt16(ArrayOffset, check);
        for (int stride = 0; stride < ArrayCount - 1; stride++)
        {
            int position = ((stride + 1) * 512) - 2;
            WriteUInt16(ArrayOffset + 2 + (stride * 2), BinaryPrimitives.ReadUInt16LittleEndian(_record.AsSpan(position)));
            WriteUInt16(position, tornWrite && stride == 1 ? (ushort)0x9999 : check);
        }

        return (byte[])_record.Clone();
    }

    private MftRecordBuilder Resident(uint type, byte[] value, string? streamName = null)
    {
        int nameBytes = (streamName?.Length ?? 0) * 2;
        int valueOffset = Align8(24 + nameBytes);
        int length = Align8(valueOffset + value.Length);
        int a = Begin(type, length, nonResident: false, streamName, nameOffset: 24);
        WriteUInt32(a + 16, (uint)value.Length);
        WriteUInt16(a + 20, (ushort)valueOffset);
        value.CopyTo(_record, a + valueOffset);
        return this;
    }

    private int Begin(uint type, int length, bool nonResident, string? streamName, int nameOffset)
    {
        int a = _next;
        WriteUInt32(a, type);
        WriteUInt32(a + 4, (uint)length);
        _record[a + 8] = nonResident ? (byte)1 : (byte)0;
        _record[a + 9] = (byte)(streamName?.Length ?? 0);
        WriteUInt16(a + 10, (ushort)nameOffset);
        WriteUInt16(a + 14, _attributeId++);
        if (streamName is not null)
        {
            Encoding.Unicode.GetBytes(streamName).CopyTo(_record, a + nameOffset);
        }

        _next += length;
        return a;
    }

    private static int Align8(int value) => (value + 7) & ~7;

    private void WriteUInt16(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(_record.AsSpan(offset), value);

    private void WriteUInt32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(_record.AsSpan(offset), value);

    private void WriteUInt64(int offset, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(_record.AsSpan(offset), value);

    private void WriteInt64(int offset, long value) => BinaryPrimitives.WriteInt64LittleEndian(_record.AsSpan(offset), value);
}
