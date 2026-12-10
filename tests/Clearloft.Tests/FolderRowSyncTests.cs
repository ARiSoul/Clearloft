using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Runtime.CompilerServices;
using Clearloft.App.ViewModels;
using Clearloft.Core;
using Clearloft.Core.Lists;

namespace Clearloft.Tests;

public sealed class FolderRowSyncTests
{
    private static readonly IComparer<DirectoryNode> OnDisk = FolderOrder.For(
        new SortState(FolderOrder.OnDisk, SortDirection.Descending), CultureInfo.GetCultureInfo("en-US"));

    /// <summary>The rows of a tree, as the Folders list has them, with the events that they raise.</summary>
    private sealed class Fixture
    {
        private HashSet<DirectoryNode> _expanded;

        public Fixture(DirectoryNode root, params string[] open)
        {
            Root = root;
            _expanded = [.. open.Select(Find)];
            foreach (FolderRowSpec spec in FolderTreeLayout.Build(root, OnDisk, _expanded, TestContext.Current.CancellationToken))
            {
                TreeRowViewModel row = Create(spec);
                row.IsExpanded = row.CanExpand && _expanded.Contains(spec.Node);
                Rows.Add(row);
            }

            Properties.Clear();
            Rows.CollectionChanged += (_, e) => Changes.Add(e.Action);
        }

        public DirectoryNode Root { get; }

        public ObservableCollection<TreeRowViewModel> Rows { get; } = [];

        public List<NotifyCollectionChangedAction> Changes { get; } = [];

        /// <summary>The path of the row and the name of the property, for each event.</summary>
        public List<(string Path, string? Property)> Properties { get; } = [];

        public List<TreeRowViewModel> Removed { get; } = [];

        public string[] Names =>
            [.. Rows.Select(r => new string('.', r.Depth) + (r.IsFilesRow ? $"[{r.Node!.Name}]" : r.Node!.Name))];

        public DirectoryNode Find(string path) =>
            TreePath.Find(Root, path) ?? throw new InvalidOperationException(path + " is not in the tree.");

        public TreeRowViewModel Row(string path) => Rows.Single(r => !r.IsFilesRow && r.Item.Path == path);

        /// <summary>Puts a new read of the folder into the tree and into the rows.</summary>
        public void Read(string path, Action<DirectoryNode> content)
        {
            var fresh = new DirectoryNode(path, parent: null);
            content(fresh);
            TreeAggregator.ComputeTotals(fresh);
            Apply(path, new FolderRead(FolderReadOutcome.Updated, fresh));
        }

        public void Remove(string path) => Apply(path, new FolderRead(FolderReadOutcome.Removed, null));

        private void Apply(string path, FolderRead read)
        {
            DirectoryNode target = Find(path);
            Assert.True(TreeEditor.Apply(target, read));
            var change = new TreeChange(target, read.Outcome == FolderReadOutcome.Removed);
            _expanded = FolderRowSync.Update(Rows, Root, change, _expanded, OnDisk, Create, Removed.Add);
        }

        private TreeRowViewModel Create(FolderRowSpec spec)
        {
            TreeRowViewModel row = TreeRowViewModel.For(spec, static _ => { }, static _ => true);
            row.PropertyChanged += (_, e) => Properties.Add((row.Item.Path, e.PropertyName));
            return row;
        }
    }

    private static void Files(DirectoryNode node, long bytes) => node.SetOwnFiles(bytes, bytes, 1);

    // C:\ > photos (> a 300, b > b1 200, c 100, own files 10), other 5000
    private static DirectoryNode Tree()
    {
        var root = new DirectoryNode(@"C:\", parent: null);
        Files(root.AddChild("other"), 5_000);
        Photos(root.AddChild("photos"), 300, 200, 100);
        TreeAggregator.ComputeTotals(root);
        return root;
    }

    private static void Photos(DirectoryNode photos, long a, long b, long c)
    {
        Files(photos, 10);
        Files(photos.AddChild("a"), a);
        Files(photos.AddChild("b").AddChild("b1"), b);
        Files(photos.AddChild("c"), c);
    }

    [Fact]
    public void Shown_folders_keep_their_order_when_their_sizes_change()
    {
        var fixture = new Fixture(Tree(), @"C:\photos");
        Assert.Equal(["other", "photos", ".a", ".b", ".c", ".[photos]"], fixture.Names);

        // The order by size is now c, b, a, and "photos" is larger than "other".
        fixture.Read(@"C:\photos", static p => Photos(p, 1, 2_000, 90_000));

        Assert.Equal(["other", "photos", ".a", ".b", ".c", ".[photos]"], fixture.Names);
        Assert.Equal(90_000, fixture.Row(@"C:\photos\c").AllocatedBytes);
        Assert.Equal(92_011, fixture.Row(@"C:\photos").Item.AllocatedBytes);
        Assert.Empty(fixture.Changes);
    }

    [Fact]
    public void New_folders_come_after_the_shown_ones_and_before_the_files_row()
    {
        var fixture = new Fixture(Tree(), @"C:\photos");

        fixture.Read(@"C:\photos", static p =>
        {
            Photos(p, 300, 200, 100);
            Files(p.AddChild("small"), 1);
            Files(p.AddChild("large"), 50_000);
        });

        Assert.Equal(["other", "photos", ".a", ".b", ".c", ".large", ".small", ".[photos]"], fixture.Names);
        Assert.Equal([NotifyCollectionChangedAction.Add, NotifyCollectionChangedAction.Add], fixture.Changes);
    }

    [Fact]
    public void A_removed_folder_takes_its_open_rows_with_it()
    {
        var fixture = new Fixture(Tree(), @"C:\photos", @"C:\photos\b");
        Assert.Equal(["other", "photos", ".a", ".b", "..b1", ".c", ".[photos]"], fixture.Names);
        TreeRowViewModel[] gone = [fixture.Row(@"C:\photos\b"), fixture.Row(@"C:\photos\b\b1")];

        fixture.Read(@"C:\photos", static p =>
        {
            Files(p.AddChild("a"), 300);
            Files(p.AddChild("c"), 100);
        });

        // The folder has no files of its own any more either.
        Assert.Equal(["other", "photos", ".a", ".c"], fixture.Names);
        Assert.Equal(3, fixture.Removed.Count);
        Assert.All(gone, r => Assert.Contains(r, fixture.Removed));
        Assert.All(fixture.Removed, static r => Assert.Null(r.Node));
        Assert.All(fixture.Changes, static c => Assert.Equal(NotifyCollectionChangedAction.Remove, c));

        fixture.Remove(@"C:\photos");
        Assert.Equal(["other"], fixture.Names);
    }

    [Fact]
    public void Rows_that_stay_are_the_same_objects()
    {
        var fixture = new Fixture(Tree(), @"C:\photos", @"C:\photos\b");
        TreeRowViewModel[] before = [.. fixture.Rows];

        fixture.Read(@"C:\photos", static p =>
        {
            Photos(p, 5, 6, 7);
            Files(p.AddChild("new"), 1);
        });

        Assert.Equal(["other", "photos", ".a", ".b", "..b1", ".c", ".new", ".[photos]"], fixture.Names);
        Assert.Equal(before, fixture.Rows.Where(static r => r.Node!.Name != "new"));
        Assert.All(fixture.Rows, r => Assert.Same(fixture.Find(r.Item.Path), r.Node));
        Assert.True(fixture.Row(@"C:\photos\b").IsExpanded);
    }

    [Fact]
    public void No_change_raises_no_collection_event()
    {
        var fixture = new Fixture(Tree(), @"C:\photos", @"C:\photos\b");

        fixture.Read(@"C:\photos", static p => Photos(p, 300, 200, 100));

        Assert.Empty(fixture.Changes);
        Assert.Empty(fixture.Properties);
    }

    [Fact]
    public void Only_values_that_changed_raise_an_event()
    {
        var fixture = new Fixture(Tree(), @"C:\photos");

        // OneDrive frees a file: its size stays, and its space on disk goes away.
        fixture.Read(@"C:\photos", static p =>
        {
            Photos(p, 300, 200, 100);
            p.Children.Single(static n => n.Name == "c").SetOwnFiles(100, 0, 1);
        });

        Assert.Equal(
            [nameof(TreeRowViewModel.AllocatedText), nameof(TreeRowViewModel.PercentOfParent), nameof(TreeRowViewModel.PercentText)],
            fixture.Properties.Where(static p => p.Path == @"C:\photos\c").Select(static p => p.Property).Order());
        Assert.DoesNotContain(fixture.Properties, static p => p.Property is "SizeText" or "FilesText" or "Name" or "CanExpand");
    }

    [Fact]
    public void A_folder_without_subfolders_closes_and_one_that_gets_some_can_open()
    {
        var fixture = new Fixture(Tree(), @"C:\photos", @"C:\photos\b");

        fixture.Read(@"C:\photos", static p =>
        {
            Files(p, 10);
            Files(p.AddChild("a").AddChild("a1"), 300);
            Files(p.AddChild("b"), 200);
            Files(p.AddChild("c"), 100);
        });

        Assert.Equal(["other", "photos", ".a", ".b", ".c", ".[photos]"], fixture.Names);
        Assert.True(fixture.Row(@"C:\photos\a").CanExpand);
        Assert.False(fixture.Row(@"C:\photos\a").IsExpanded);
        Assert.False(fixture.Row(@"C:\photos\b").CanExpand);
        Assert.False(fixture.Row(@"C:\photos\b").IsExpanded);
    }

    [Fact]
    public void Many_folders_leave_and_come_in_one_read()
    {
        static void Numbered(DirectoryNode parent, IEnumerable<int> numbers)
        {
            foreach (int i in numbers)
            {
                Files(parent.AddChild($"f{i:0000}"), 10_000 - i);
            }
        }

        var root = new DirectoryNode(@"C:\", parent: null);
        Numbered(root.AddChild("x"), Enumerable.Range(0, 1_000));
        TreeAggregator.ComputeTotals(root);
        var fixture = new Fixture(root, @"C:\x");
        int[] even = [.. Enumerable.Range(0, 1_500).Where(static i => i % 2 == 0)];

        fixture.Read(@"C:\x", x => Numbered(x, even));

        Assert.Equal(["x", .. even.Select(static i => $".f{i:0000}")], fixture.Names);
        Assert.Equal(500, fixture.Removed.Count);
        Assert.Equal(750, fixture.Changes.Count);
    }

    [Fact]
    public void The_kept_order_is_the_same_as_a_comparer_and_in_the_rows()
    {
        DirectoryNode photos = TreePath.Find(Tree(), @"C:\photos")!;
        DirectoryNode Child(string name) => photos.Children.Single(n => n.Name == name);
        IComparer<DirectoryNode> order = FolderRowSync.KeepOrder([Child("c")], OnDisk);

        Assert.Equal(["c", "a", "b"], photos.Children.Order(order).Select(static n => n.Name));
        Assert.Equal(
            ["c", "a", "b", "photos"],
            FolderTreeLayout.Children(photos, depth: 0, order).Select(static r => r.Node.Name));
    }

    [Fact]
    public void Apply_gives_the_target_also_when_the_rows_had_another_order()
    {
        DirectoryNode root = Tree();
        List<FolderRowSpec> target = FolderTreeLayout.Build(
            root, OnDisk, new HashSet<DirectoryNode>(root.Children), TestContext.Current.CancellationToken);
        var rows = new ObservableCollection<FolderRowSpec>(Enumerable.Reverse(target));

        FolderRowSync.Apply(rows, target, static r => r, static (_, _) => { }, static s => s, static _ => { });

        Assert.Equal(target, rows);
    }

    [Fact]
    public void The_rows_do_not_keep_the_old_folders_in_memory()
    {
        var fixture = new Fixture(Tree(), @"C:\photos", @"C:\photos\b");
        TreeRowViewModel gone = fixture.Row(@"C:\photos\c");
        WeakReference[] old = OldFolders(fixture);

        fixture.Read(@"C:\photos", static p =>
        {
            Files(p.AddChild("a"), 3);
            Files(p.AddChild("b").AddChild("b1"), 2);
        });
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.All(old, static o => Assert.False(o.IsAlive));
        GC.KeepAlive(gone);
        GC.KeepAlive(fixture);
    }

    /// <summary>Not inlined, so no local of the test keeps a folder alive.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] OldFolders(Fixture fixture) =>
        [.. fixture.Find(@"C:\photos").Children.Select(static n => new WeakReference(n))];
}
