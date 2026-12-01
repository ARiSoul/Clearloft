using Clearloft.Core;

namespace Clearloft.Scanning.Mft;

/// <summary>What the first pass over the MFT learned about each record, by record number.</summary>
internal sealed class MftIndex
{
    public const byte InUse = 1;
    public const byte Directory = 2;
    public const byte HasName = 4;
    public const byte ReparsePoint = 8;

    /// <summary>The kept name is a long (Win32 or POSIX) name, not only the DOS 8.3 name.</summary>
    public const byte LongName = 16;

    public MftIndex(int recordCount)
    {
        Parent = new uint[recordCount];
        Flags = new byte[recordCount];
        Bytes = new long[recordCount];
        Allocated = new long[recordCount];
    }

    public int Count => Flags.Length;

    public uint[] Parent { get; }

    public byte[] Flags { get; }

    public long[] Bytes { get; }

    public long[] Allocated { get; }

    /// <summary>Names of folders only. Files are never kept by name, to keep memory low.</summary>
    public Dictionary<uint, string> DirectoryNames { get; } = [];

    public bool IsFile(int record) =>
        (Flags[record] & (InUse | HasName | Directory)) == (InUse | HasName);

    public bool IsLiveDirectory(int record) =>
        (Flags[record] & (InUse | HasName | Directory)) == (InUse | HasName | Directory);
}

internal sealed record MftTree(
    DirectoryNode Root,
    Func<uint, DirectoryNode> FolderOfRecord,
    long Files,
    long Directories,
    long Unreachable,
    long ReparsePoints);

/// <summary>
/// Turns the flat MFT index into the folder tree. Each file counts once, under the parent of its
/// first long name, so hard links are not counted twice. Junctions and other reparse folders get
/// no node, like the directory scanner. Pure: no disk access, so it is tested directly.
/// </summary>
internal static class MftTreeBuilder
{
    public const uint RootRecord = 5;

    public static MftTree Build(MftIndex index, string rootName)
    {
        int count = index.Count;
        if (RootRecord >= count || !index.IsLiveDirectory((int)RootRecord))
        {
            throw new InvalidDataException("The MFT has no root folder record.");
        }

        // 1. A compact slot for every live folder.
        int[] slotOf = new int[count];
        Array.Fill(slotOf, -1);
        var recordOf = new List<uint>();
        long reparsePoints = 0;

        for (int i = 0; i < count; i++)
        {
            if (!index.IsLiveDirectory(i))
            {
                continue;
            }

            if ((index.Flags[i] & MftIndex.ReparsePoint) != 0 && i != RootRecord)
            {
                reparsePoints++;
                continue;
            }

            slotOf[i] = recordOf.Count;
            recordOf.Add((uint)i);
        }

        int folders = recordOf.Count;
        int rootSlot = slotOf[RootRecord];

        // 2. Totals of the files directly in each folder. A file with no known folder goes to the root.
        long[] ownBytes = new long[folders];
        long[] ownAllocated = new long[folders];
        int[] ownCount = new int[folders];
        long files = 0;

        for (int i = 0; i < count; i++)
        {
            if (!index.IsFile(i))
            {
                continue;
            }

            int slot = SlotOfParent(index.Parent[i], slotOf, rootSlot);
            ownBytes[slot] += index.Bytes[i];
            ownAllocated[slot] += index.Allocated[i];
            ownCount[slot]++;
            files++;
        }

        // 3. Children of each folder, as one flat array (start offset per folder).
        int[] parentSlot = new int[folders];
        int[] start = new int[folders + 1];
        for (int s = 0; s < folders; s++)
        {
            if (s == rootSlot)
            {
                parentSlot[s] = -1;
                continue;
            }

            int p = SlotOfParent(index.Parent[recordOf[s]], slotOf, rootSlot);
            parentSlot[s] = p == s ? rootSlot : p;
            start[parentSlot[s] + 1]++;
        }

        for (int s = 0; s < folders; s++)
        {
            start[s + 1] += start[s];
        }

        int[] children = new int[Math.Max(0, folders - 1)];
        int[] fill = start[..folders];
        for (int s = 0; s < folders; s++)
        {
            if (parentSlot[s] >= 0)
            {
                children[fill[parentSlot[s]]++] = s;
            }
        }

        // 4. Create the nodes from the root down. Folders in a parent cycle are never reached.
        var nodes = new DirectoryNode?[folders];
        DirectoryNode root = nodes[rootSlot] = new DirectoryNode(rootName, parent: null);
        root.SetOwnFiles(ownBytes[rootSlot], ownAllocated[rootSlot], ownCount[rootSlot]);
        long reached = 1;

        var stack = new Stack<int>();
        stack.Push(rootSlot);
        while (stack.TryPop(out int slot))
        {
            DirectoryNode node = nodes[slot]!;
            for (int c = start[slot]; c < start[slot + 1]; c++)
            {
                int child = children[c];
                uint record = recordOf[child];
                string name = index.DirectoryNames.TryGetValue(record, out string? known) ? known : $"<{record}>";
                DirectoryNode childNode = nodes[child] = node.AddChild(name);
                childNode.SetOwnFiles(ownBytes[child], ownAllocated[child], ownCount[child]);
                reached++;
                stack.Push(child);
            }
        }

        DirectoryNode FolderOf(uint record) =>
            record < count && slotOf[record] >= 0 && nodes[slotOf[record]] is { } node ? node : root;

        return new MftTree(root, FolderOf, files, reached - 1, folders - reached, reparsePoints);
    }

    private static int SlotOfParent(uint parent, int[] slotOf, int rootSlot) =>
        parent < slotOf.Length && slotOf[parent] >= 0 ? slotOf[parent] : rootSlot;
}
