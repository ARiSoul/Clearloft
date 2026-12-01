using Clearloft.Core;
using Clearloft.Scanning.Mft;

namespace Clearloft.Tests;

public sealed class MftRecordParserTests
{
    private readonly MftRecord _record = new();

    [Fact]
    public void Reads_names_sizes_and_flags_of_a_file()
    {
        byte[] bytes = new MftRecordBuilder()
            .StandardInformation(attributes: 0x20, lastWrite: 133_000_000_000_000_000)
            .FileName(parent: 1234, "REPORT~1.PDF", nameSpace: MftFileName.Dos)
            .FileName(parent: 1234, "Report 2026.pdf", nameSpace: MftFileName.Win32)
            .NonResidentData(size: 10_000, allocated: 12_288)
            .Build();

        Assert.True(MftRecordParser.TryParse(bytes, _record));

        Assert.True(_record.InUse);
        Assert.False(_record.IsDirectory);
        Assert.Equal(0UL, _record.BaseRecord);
        Assert.Equal(0x20U, _record.StandardAttributes);
        Assert.Equal(133_000_000_000_000_000, _record.LastWriteTime);
        Assert.True(_record.HasData);
        Assert.Equal(10_000, _record.DataBytes);
        Assert.Equal(12_288, _record.DataAllocated);

        MftFileName best = _record.Names[_record.BestNameIndex()];
        Assert.Equal(1234UL, best.ParentRecord);
        Assert.Equal("Report 2026.pdf", new string(MftRecordParser.GetName(bytes, best)));
    }

    [Fact]
    public void Uses_the_real_clusters_of_sparse_and_compressed_streams()
    {
        byte[] bytes = new MftRecordBuilder()
            .FileName(5, "sparse.vhdx")
            .NonResidentData(size: 50_000_000, allocated: 50_003_968, totalAllocated: 4_096, flags: 0x8000)
            .Build();

        Assert.True(MftRecordParser.TryParse(bytes, _record));

        Assert.Equal(50_000_000, _record.DataBytes);
        Assert.Equal(4_096, _record.DataAllocated);
    }

    [Fact]
    public void Resident_data_is_allocated_like_Windows_reports_it()
    {
        byte[] bytes = new MftRecordBuilder().FileName(5, "tiny.txt").ResidentData(300).Build();

        Assert.True(MftRecordParser.TryParse(bytes, _record));

        Assert.Equal(300, _record.DataBytes);
        Assert.Equal(304, _record.DataAllocated);
    }

    [Theory]
    [InlineData(0xA000_0003u, true)]  // junction (mount point)
    [InlineData(0xA000_000Cu, true)]  // symbolic link
    [InlineData(0x9000_601Au, false)] // OneDrive placeholder folder
    [InlineData(0x8000_0013u, false)] // deduplication
    public void Tells_links_from_other_reparse_points(uint tag, bool isLink)
    {
        byte[] bytes = new MftRecordBuilder(directory: true)
            .StandardInformation(attributes: 0x410)
            .FileName(5, "folder")
            .ReparsePoint(tag)
            .Build();

        Assert.True(MftRecordParser.TryParse(bytes, _record));

        Assert.Equal(tag, _record.ReparseTag);
        Assert.Equal(isLink, _record.IsLink);
    }

    [Fact]
    public void Ignores_named_streams_and_later_extents()
    {
        byte[] bytes = new MftRecordBuilder()
            .FileName(5, "file.bin")
            .ResidentData(10, streamName: "Zone.Identifier")
            .NonResidentData(size: 9_999, allocated: 9_999, lowestVcn: 40)
            .Build();

        Assert.True(MftRecordParser.TryParse(bytes, _record));

        Assert.False(_record.HasData);
    }

    [Fact]
    public void Reads_directories_and_extension_records()
    {
        byte[] directory = new MftRecordBuilder(directory: true).FileName(5, "Users").Build();
        byte[] extension = new MftRecordBuilder(baseRecord: 777).NonResidentData(size: 1, allocated: 4_096).Build();

        Assert.True(MftRecordParser.TryParse(directory, _record));
        Assert.True(_record.IsDirectory);

        Assert.True(MftRecordParser.TryParse(extension, _record));
        Assert.Equal(777UL, _record.BaseRecord);
        Assert.Equal(4_096, _record.DataAllocated);
    }

    [Fact]
    public void Rejects_unused_and_torn_records()
    {
        Assert.False(MftRecordParser.TryParse(new MftRecordBuilder(inUse: false).FileName(5, "x").Build(), _record));
        Assert.False(MftRecordParser.TryParse(new MftRecordBuilder().FileName(5, "x").Build(tornWrite: true), _record));
        Assert.False(MftRecordParser.TryParse(new byte[MftRecordBuilder.Size], _record));
    }

    [Fact]
    public void Flags_an_attribute_list()
    {
        byte[] bytes = new MftRecordBuilder().FileName(5, "big").AttributeList().Build();

        Assert.True(MftRecordParser.TryParse(bytes, _record));

        Assert.True(_record.HasAttributeList);
    }

    [Fact]
    public void Exposes_the_data_runs_of_the_first_extent()
    {
        byte[] runs = [0x21, 0x18, 0x34, 0x56, 0x00];
        byte[] bytes = new MftRecordBuilder().FileName(5, "$MFT").NonResidentData(size: 1, allocated: 1, runs: runs).Build();

        Assert.True(MftRecordParser.TryParse(bytes, _record));

        List<Extent> extents = DataRuns.Decode(bytes.AsSpan(_record.DataRunsOffset, _record.DataRunsLength));
        Assert.Equal([new Extent(0x5634, 0x18)], extents);
    }
}

public sealed class AttributeListTests
{
    [Fact]
    public void Finds_the_later_data_segments_in_vcn_order()
    {
        byte[] list =
        [
            .. Entry(type: 0x10, vcn: 0, record: 0),
            .. Entry(type: 0x80, vcn: 0, record: 0),       // the first extent, in the record itself
            .. Entry(type: 0x80, vcn: 9000, record: 17),
            .. Entry(type: 0x80, vcn: 300, record: 16),
            .. Entry(type: 0x80, vcn: 50, record: 21, name: "$Bitmap"), // a named stream: not the data
            .. Entry(type: 0xB0, vcn: 0, record: 16),
        ];

        var segments = MftRecordParser.DataSegments(list, ownRecord: 0);

        Assert.Equal([(300L, 16UL), (9000L, 17UL)], segments);
    }

    [Fact]
    public void Reads_later_extents_from_an_extension_record()
    {
        byte[] bytes = new MftRecordBuilder(baseRecord: 0)
            .NonResidentData(size: 0, allocated: 0, lowestVcn: 300, runs: [0x11, 0x08, 0x20, 0x00])
            .Build();
        var record = new MftRecord();

        Assert.True(MftRecordParser.TryParse(bytes, record));

        Assert.False(record.HasData);
        Assert.Equal(300, record.DataRunsVcn);
        Assert.Equal([new Extent(0x20, 8)], DataRuns.Decode(bytes.AsSpan(record.DataRunsOffset, record.DataRunsLength)));
    }

    private static byte[] Entry(uint type, long vcn, ulong record, string? name = null)
    {
        int length = (26 + ((name?.Length ?? 0) * 2) + 7) & ~7;
        byte[] entry = new byte[length];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(entry, type);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(4), (ushort)length);
        entry[6] = (byte)(name?.Length ?? 0);
        entry[7] = 26;
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(entry.AsSpan(8), vcn);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(16), record | (3UL << 48));
        if (name is not null)
        {
            System.Text.Encoding.Unicode.GetBytes(name).CopyTo(entry, 26);
        }

        return entry;
    }
}

public sealed class DataRunsTests
{
    [Fact]
    public void Decodes_relative_negative_and_sparse_runs()
    {
        byte[] runs =
        [
            0x21, 0x18, 0x34, 0x56,       // 0x18 clusters at LCN 0x5634
            0x11, 0x05, 0xF6,             // 5 clusters, 10 before the previous run
            0x01, 0x10,                   // 16 sparse clusters
            0x31, 0x02, 0x00, 0x00, 0x01, // 2 clusters, 0x10000 after the last real run
            0x00,
        ];

        List<Extent> extents = DataRuns.Decode(runs);

        Assert.Equal(
            [new Extent(0x5634, 0x18), new Extent(0x5634 - 10, 5), new Extent(-1, 0x10), new Extent(0x5634 - 10 + 0x10000, 2)],
            extents);
        Assert.True(extents[2].IsSparse);
    }

    [Fact]
    public void Rejects_truncated_runs() =>
        Assert.Throws<InvalidDataException>(() => DataRuns.Decode([0x21, 0x18, 0x34]));
}

public sealed class MftTreeBuilderTests
{
    [Fact]
    public void Builds_the_tree_counts_hard_links_once_and_handles_strays()
    {
        var index = new MftIndex(64);
        Folder(index, 5, parent: 5, ".");
        Folder(index, 30, parent: 5, "Users");
        Folder(index, 31, parent: 30, "me");
        File(index, 40, parent: 31, bytes: 100, allocated: 4_096);
        File(index, 41, parent: 31, bytes: 50, allocated: 4_096);       // a hard link: only its first name counts
        File(index, 42, parent: 999, bytes: 7, allocated: 0);            // parent beyond the MFT: goes to the root
        Folder(index, 50, parent: 60, "lost");                           // parent is not a folder: goes to the root
        Folder(index, 51, parent: 5, "junction", reparse: true);         // reparse folders get no node
        Folder(index, 52, parent: 53, "cycle-a");                        // a parent cycle is never reached
        Folder(index, 53, parent: 52, "cycle-b");
        index.Flags[45] = MftIndex.InUse;                                // no name: ignored

        MftTree tree = MftTreeBuilder.Build(index, @"C:\");
        TreeAggregator.ComputeTotals(tree.Root);

        DirectoryNode root = tree.Root;
        Assert.Equal(@"C:\", root.Name);
        Assert.Equal(["Users", "lost"], root.Children.Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.Equal(1, root.OwnFileCount);
        Assert.Equal(8_192, root.TotalAllocatedBytes);
        Assert.Equal(157, root.TotalBytes);

        DirectoryNode me = root.Children.Single(c => c.Name == "Users").Children.Single();
        Assert.Equal("me", me.Name);
        Assert.Equal(2, me.OwnFileCount);
        Assert.Same(me, tree.FolderOfRecord(31));
        Assert.Same(root, tree.FolderOfRecord(51));

        Assert.Equal(3, tree.Files);
        Assert.Equal(3, tree.Directories);
        Assert.Equal(2, tree.Unreachable);
        Assert.Equal(1, tree.ReparsePoints);
    }

    [Fact]
    public void Needs_a_root_folder() =>
        Assert.Throws<InvalidDataException>(() => MftTreeBuilder.Build(new MftIndex(16), @"C:\"));

    private static void Folder(MftIndex index, int record, uint parent, string name, bool reparse = false)
    {
        index.Flags[record] = (byte)(MftIndex.InUse | MftIndex.HasName | MftIndex.LongName | MftIndex.Directory | (reparse ? MftIndex.ReparsePoint : 0));
        index.Parent[record] = parent;
        index.DirectoryNames[(uint)record] = name;
    }

    private static void File(MftIndex index, int record, uint parent, long bytes, long allocated)
    {
        index.Flags[record] = MftIndex.InUse | MftIndex.HasName;
        index.Parent[record] = parent;
        index.Bytes[record] = bytes;
        index.Allocated[record] = allocated;
    }
}

public sealed class AutoDiskScannerTests
{
    [Fact]
    public async Task Uses_the_directory_scanner_for_a_folder()
    {
        using var tree = new TempTree();
        tree.File(@"a\one.bin", 1_000);
        var scanner = new Clearloft.Scanning.AutoDiskScanner(new Clearloft.Scanning.Win32DiskScanner(), new Clearloft.Scanning.MftDiskScanner());

        ScanResult result = await scanner.ScanAsync(tree.Root, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(ScanMethod.Directory, result.Method);
        Assert.Equal(1_000, result.Root.TotalBytes);
    }

    [Fact]
    public void Only_whole_drives_can_use_the_MFT()
    {
        Assert.False(Clearloft.Scanning.MftDiskScanner.CanScan(Path.GetTempPath()));
        Assert.False(Clearloft.Scanning.MftDiskScanner.CanScan(@"\\server\share"));
    }
}
