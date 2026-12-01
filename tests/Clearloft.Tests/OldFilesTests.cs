using System.Text;
using Clearloft.Cleanup;
using Clearloft.Core;
using Clearloft.Scanning;

namespace Clearloft.Tests;

public sealed class OldLargeFilesTests
{
    private const long MB = 1024 * 1024;
    private static readonly DateTime Now = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly DirectoryNode _root = new(@"C:\", parent: null);

    [Fact]
    public void Suggests_only_large_files_older_than_the_limit()
    {
        DirectoryNode downloads = Folder(@"Users\me\Downloads");
        LargestFile oldBig = File(downloads, "old-setup.exe", 300 * MB, Now.AddYears(-2));
        LargestFile recentBig = File(downloads, "new-setup.exe", 300 * MB, Now.AddDays(-30));
        LargestFile oldSmall = File(downloads, "notes.zip", 20 * MB, Now.AddYears(-3));

        CleanupGroup group = Assert.Single(Analyze([oldBig, recentBig, oldSmall]));

        CleanupFinding finding = Assert.Single(group.Findings);
        Assert.Same(oldBig, finding.File);
        Assert.Equal(@"C:\Users\me\Downloads\old-setup.exe", finding.FullPath);
        Assert.Equal(300 * MB, finding.AllocatedBytes);
        Assert.Same(downloads, finding.Node);
    }

    [Fact]
    public void Leaves_out_excluded_folders_and_names()
    {
        DateTime old = Now.AddYears(-5);
        LargestFile inPrograms = File(Folder(@"Program Files\Game"), "data.pak", 900 * MB, old);
        LargestFile pagefile = File(_root, "pagefile.sys", 900 * MB, old);
        LargestFile metadata = File(_root, "$MFT", 900 * MB, old);
        LargestFile kept = File(Folder(@"Backups"), "phone.zip", 900 * MB, old);

        CleanupGroup group = Assert.Single(Analyze([inPrograms, pagefile, metadata, kept]));

        Assert.Same(kept, Assert.Single(group.Findings).File);
    }

    [Fact]
    public void Leaves_out_the_folders_the_rule_excludes()
    {
        LargestFile synced = File(Folder(@"Users\me\OneDrive\Videos"), "trip.mp4", 900 * MB, Now.AddYears(-2));
        LargestFile local = File(Folder(@"Users\me\Videos"), "trip.mp4", 900 * MB, Now.AddYears(-2));
        CleanupRule rule = OldFilesRule() with
        {
            OldFiles = OldFilesRule().OldFiles! with { ExcludeUnder = [@"%USERPROFILE%\OneDrive"] },
        };
        TreeAggregator.ComputeTotals(_root);

        CleanupGroup group = Assert.Single(new CleanupAnalyzer(new RuleCatalog { Rules = [rule] }, new FakeEnvironment { UtcNow = Now })
            .Analyze(_root, [synced, local]));

        Assert.Same(local, Assert.Single(group.Findings).File);
    }

    [Fact]
    public void Plans_the_file_itself_unless_its_folder_is_selected_too()
    {
        DirectoryNode cache = Folder(@"cache");
        LargestFile inCache = File(cache, "big.bin", 200 * MB, Now.AddYears(-2));
        LargestFile alone = File(Folder(@"Videos"), "old.mp4", 200 * MB, Now.AddYears(-2));
        CleanupRule oldFiles = OldFilesRule();
        CleanupRule folders = CleanupAnalyzerTests.Rule("cache", paths: ["x"]);
        var planner = new CleanupPlanner(new FakeEnvironment());

        CleanupPlan plan = planner.BuildPlan(
        [
            new CleanupFinding(oldFiles, alone.Directory, alone),
            new CleanupFinding(oldFiles, inCache.Directory, inCache),
            new CleanupFinding(folders, cache),
        ]);

        Assert.Equal([@"C:\Videos\old.mp4", @"C:\cache"], plan.Targets);
    }

    [Theory]
    [InlineData("""{ "rules": [ { "id": "a", "name": "a", "description": "a", "action": "RecycleFile", "paths": ["C:\\a"] } ] }""")]
    [InlineData("""{ "rules": [ { "id": "a", "name": "a", "description": "a", "action": "RecycleFolder", "oldFiles": { } } ] }""")]
    [InlineData("""{ "rules": [ { "id": "a", "name": "a", "description": "a", "action": "RecycleFile", "oldFiles": { "minSizeMB": 0 } } ] }""")]
    public void Rejects_inconsistent_old_files_rules(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        Assert.Throws<InvalidDataException>(() => RuleCatalogLoader.Load(stream));
    }

    [Fact]
    public void The_shipped_catalog_has_the_old_large_files_rule()
    {
        RuleCatalog catalog = RuleCatalogLoader.LoadFile(Path.Combine(AppContext.BaseDirectory, RuleCatalogLoader.DefaultFileName));

        CleanupRule rule = Assert.Single(catalog.Rules, r => r.OldFiles is not null);
        Assert.Equal(CleanupRisk.Review, rule.Risk);
        Assert.Equal(CleanupAction.RecycleFile, rule.Action);
        Assert.Contains("pagefile.sys", rule.OldFiles!.ExcludeNames);
    }

    private IReadOnlyList<CleanupGroup> Analyze(IReadOnlyList<LargestFile> files)
    {
        TreeAggregator.ComputeTotals(_root);
        var catalog = new RuleCatalog { FolderRulesExcludeUnder = ["%ProgramFiles%"], Rules = [OldFilesRule()] };
        return new CleanupAnalyzer(catalog, new FakeEnvironment { UtcNow = Now }).Analyze(_root, files);
    }

    private static CleanupRule OldFilesRule() => new()
    {
        Id = "old-large-files",
        Name = "old",
        Description = "old",
        Risk = CleanupRisk.Review,
        Action = CleanupAction.RecycleFile,
        OldFiles = new OldFilesCriteria { MinSizeMB = 100, OlderThanDays = 365, ExcludeNames = ["pagefile.sys", "$*"] },
    };

    private DirectoryNode Folder(string relative)
    {
        DirectoryNode node = _root;
        foreach (string name in relative.Split('\\'))
        {
            node = node.Children.FirstOrDefault(c => c.Name == name) ?? node.AddChild(name);
        }

        return node;
    }

    private static LargestFile File(DirectoryNode folder, string name, long bytes, DateTime lastWrite) =>
        new(folder, name, bytes, bytes, lastWrite);
}

public sealed class LargeFilesScanTests
{
    [Fact]
    public async Task The_folder_scanner_collects_large_files_with_their_dates()
    {
        using var tree = new TempTree();
        string big = tree.File(@"a\big.bin", 40_000);
        tree.File(@"b\small.bin", 5_000);
        var old = new DateTime(2020, 5, 17, 10, 0, 0, DateTimeKind.Utc);
        System.IO.File.SetLastWriteTimeUtc(big, old);

        ScanResult result = await new Win32DiskScanner().ScanAsync(
            tree.Root,
            new ScanOptions { LargeFileMinBytes = 20_000 },
            cancellationToken: TestContext.Current.CancellationToken);

        LargestFile file = Assert.Single(result.LargeFiles);
        Assert.Equal(big, file.FullPath);
        Assert.Equal(old, file.LastWriteTimeUtc);
    }
}
