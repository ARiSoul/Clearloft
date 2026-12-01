using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Clearloft.Scanning.Mft;

/// <summary>Called for each MFT record slot, in order. The span is the record, which the callee may change.</summary>
internal delegate void RecordVisitor(long recordNumber, Span<byte> record);

/// <summary>
/// Raw, read-only access to the MFT of an NTFS volume. Needs administrator rights, because it
/// opens the volume device itself.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class MftVolume : IDisposable
{
    private const uint GenericRead = 0x8000_0000;
    private const uint FsctlGetNtfsVolumeData = 0x0009_0064;
    private const int VolumeDataSize = 96;
    private const int Alignment = 4096;
    private const int ChunkBytes = 4 * 1024 * 1024;

    private readonly SafeFileHandle _handle;
    private readonly List<Extent> _extents;

    private MftVolume(SafeFileHandle handle, int bytesPerCluster, int recordSize, long recordCount, List<Extent> extents)
    {
        _handle = handle;
        BytesPerCluster = bytesPerCluster;
        RecordSize = recordSize;
        RecordCount = recordCount;
        _extents = extents;
    }

    public int BytesPerCluster { get; }

    public int RecordSize { get; }

    public long RecordCount { get; }

    /// <param name="driveRoot">A drive root such as C:\.</param>
    /// <exception cref="UnauthorizedAccessException">Not running as administrator.</exception>
    /// <exception cref="NotSupportedException">The MFT layout is not supported (for example, very fragmented).</exception>
    public static MftVolume Open(string driveRoot)
    {
        string device = @"\\.\" + driveRoot.TrimEnd('\\');
        SafeFileHandle handle = NativeMethods.CreateFile(
            device,
            GenericRead,
            NativeMethods.FILE_SHARE_READ_WRITE_DELETE,
            securityAttributes: 0,
            NativeMethods.OPEN_EXISTING,
            flagsAndAttributes: 0,
            templateFile: 0);

        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw error == NativeMethods.ERROR_ACCESS_DENIED
                ? new UnauthorizedAccessException($"Opening {device} needs administrator rights.")
                : new Win32Exception(error);
        }

        try
        {
            return Create(handle);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Reads every record slot of the MFT in large sequential blocks.</summary>
    public void ReadAll(RecordVisitor visitor, CancellationToken cancellationToken)
    {
        int recordsPerChunk = Math.Max(1, ChunkBytes / RecordSize);
        using var buffer = new AlignedBuffer(recordsPerChunk * RecordSize);
        long recordNumber = 0;

        foreach (Extent extent in _extents)
        {
            long extentBytes = extent.ClusterCount * BytesPerCluster;
            long done = 0;

            while (done < extentBytes && recordNumber < RecordCount)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long recordsLeft = RecordCount - recordNumber;
                int records = (int)Math.Min(Math.Min(recordsPerChunk, (extentBytes - done) / RecordSize), recordsLeft);
                if (records <= 0)
                {
                    break;
                }

                Span<byte> chunk = buffer.Span[..(records * RecordSize)];
                if (extent.IsSparse)
                {
                    chunk.Clear(); // Never happens for a healthy MFT, but stay safe.
                }
                else
                {
                    ReadExactly((extent.Lcn * BytesPerCluster) + done, chunk);
                }

                for (int i = 0; i < records; i++)
                {
                    visitor(recordNumber++, chunk.Slice(i * RecordSize, RecordSize));
                }

                done += (long)records * RecordSize;
            }
        }
    }

    /// <summary>Reads one record. Used for the few records read a second time.</summary>
    public void ReadRecord(long recordNumber, Span<byte> destination)
    {
        using var cluster = new AlignedBuffer(BytesPerCluster);
        long position = recordNumber * RecordSize;
        int copied = 0;

        while (copied < RecordSize)
        {
            long vcn = (position + copied) / BytesPerCluster;
            int inCluster = (int)((position + copied) % BytesPerCluster);
            long lcn = LcnOf(vcn);
            ReadExactly(lcn * BytesPerCluster, cluster.Span);

            int count = Math.Min(BytesPerCluster - inCluster, RecordSize - copied);
            cluster.Span.Slice(inCluster, count).CopyTo(destination[copied..]);
            copied += count;
        }
    }

    public void Dispose() => _handle.Dispose();

    private static MftVolume Create(SafeFileHandle handle)
    {
        byte* data = stackalloc byte[VolumeDataSize];
        if (!DeviceIoControl(handle, FsctlGetNtfsVolumeData, null, 0, data, VolumeDataSize, out _, 0))
        {
            throw new NotSupportedException("The volume is not NTFS.", new Win32Exception(Marshal.GetLastPInvokeError()));
        }

        var volumeData = new ReadOnlySpan<byte>(data, VolumeDataSize);
        int bytesPerCluster = MemoryMarshal.Read<int>(volumeData[44..]);
        int recordSize = MemoryMarshal.Read<int>(volumeData[48..]);
        long mftValidDataLength = MemoryMarshal.Read<long>(volumeData[56..]);
        long mftStartLcn = MemoryMarshal.Read<long>(volumeData[64..]);

        if (bytesPerCluster <= 0 || recordSize <= 0 || bytesPerCluster % Alignment != 0 && Alignment % bytesPerCluster != 0)
        {
            throw new NotSupportedException("Unexpected NTFS geometry.");
        }

        // Record 0 is the MFT itself: its $DATA runs say where the whole MFT is.
        var bootstrap = new MftVolume(handle, bytesPerCluster, recordSize, recordCount: 1, [new Extent(mftStartLcn, Math.Max(1, recordSize / bytesPerCluster))]);
        byte[] first = new byte[recordSize];
        bootstrap.ReadRecord(0, first);

        var record = new MftRecord();
        if (!MftRecordParser.TryParse(first, record) || record.DataRunsLength == 0 || record.DataRunsVcn != 0)
        {
            throw new NotSupportedException("The MFT record of the MFT could not be read.");
        }

        List<Extent> extents = DataRuns.Decode(first.AsSpan(record.DataRunsOffset, record.DataRunsLength));
        var volume = new MftVolume(handle, bytesPerCluster, recordSize, mftValidDataLength / recordSize, extents);

        // A fragmented MFT keeps the rest of its extents in other records, listed in $ATTRIBUTE_LIST.
        if (record.HasAttributeList)
        {
            byte[] list = bootstrap.ReadAttributeList(first, record);
            volume.AddDataSegments(MftRecordParser.DataSegments(list, ownRecord: 0));
        }

        return volume;
    }

    private byte[] ReadAttributeList(byte[] record, MftRecord parsed)
    {
        if (parsed.AttributeListLength > 0)
        {
            return record.AsSpan(parsed.AttributeListOffset, parsed.AttributeListLength).ToArray();
        }

        if (parsed.AttributeListRunsLength == 0 || parsed.AttributeListSize is <= 0 or > 64 * 1024 * 1024)
        {
            throw new NotSupportedException("The attribute list of the MFT could not be read.");
        }

        List<Extent> runs = DataRuns.Decode(record.AsSpan(parsed.AttributeListRunsOffset, parsed.AttributeListRunsLength));
        byte[] list = new byte[parsed.AttributeListSize];
        using var cluster = new AlignedBuffer(BytesPerCluster);
        int copied = 0;

        foreach (Extent extent in runs)
        {
            for (long c = 0; c < extent.ClusterCount && copied < list.Length; c++)
            {
                if (extent.IsSparse)
                {
                    cluster.Span.Clear();
                }
                else
                {
                    ReadExactly((extent.Lcn + c) * BytesPerCluster, cluster.Span);
                }

                int count = Math.Min(BytesPerCluster, list.Length - copied);
                cluster.Span[..count].CopyTo(list.AsSpan(copied));
                copied += count;
            }
        }

        return list;
    }

    /// <summary>
    /// Appends the extents kept in extension records, in VCN order. Each extension record is read
    /// through the extents known so far, which is where NTFS keeps them.
    /// </summary>
    private void AddDataSegments(List<(long Vcn, ulong Record)> segments)
    {
        byte[] buffer = new byte[RecordSize];
        var record = new MftRecord();

        foreach ((long vcn, ulong number) in segments)
        {
            long known = _extents.Sum(static e => e.ClusterCount);
            if (vcn != known)
            {
                throw new NotSupportedException("The extents of the MFT are not contiguous.");
            }

            ReadRecord((long)number, buffer);
            if (!MftRecordParser.TryParse(buffer, record) || record.DataRunsLength == 0 || record.DataRunsVcn != vcn)
            {
                throw new NotSupportedException("An extension record of the MFT could not be read.");
            }

            _extents.AddRange(DataRuns.Decode(buffer.AsSpan(record.DataRunsOffset, record.DataRunsLength)));
        }
    }

    private long LcnOf(long vcn)
    {
        foreach (Extent extent in _extents)
        {
            if (vcn < extent.ClusterCount)
            {
                if (extent.IsSparse)
                {
                    throw new InvalidDataException("A record points to a sparse part of the MFT.");
                }

                return extent.Lcn + vcn;
            }

            vcn -= extent.ClusterCount;
        }

        throw new InvalidDataException("A record number is beyond the end of the MFT.");
    }

    private void ReadExactly(long offset, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = RandomAccess.Read(_handle, buffer[total..], offset + total);
            if (read <= 0)
            {
                throw new EndOfStreamException("Unexpected end of the volume.");
            }

            total += read;
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(
        SafeFileHandle device,
        uint controlCode,
        void* inBuffer,
        uint inBufferSize,
        void* outBuffer,
        uint outBufferSize,
        out uint bytesReturned,
        nint overlapped);

    /// <summary>Native memory aligned to 4 KB, as raw volume reads need.</summary>
    private sealed class AlignedBuffer : IDisposable
    {
        private readonly int _length;
        private void* _pointer;

        public AlignedBuffer(int length)
        {
            _length = length;
            _pointer = NativeMemory.AlignedAlloc((nuint)length, Alignment);
        }

        public Span<byte> Span => new(_pointer, _length);

        public void Dispose()
        {
            if (_pointer is not null)
            {
                NativeMemory.AlignedFree(_pointer);
                _pointer = null;
            }
        }
    }
}
