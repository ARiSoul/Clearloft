using System.IO.Enumeration;
using System.Text;
using Clearloft.Cleanup;
using Clearloft.Core;

namespace Clearloft.Tests;

public sealed class CleanupAnalyzerTests
{
    private const string Local = @"C:\Users\me\AppData\Local";

    [Fact]
    public void Resolves_environment_variables_and_wildcard_segments()
    {
        var tree = new FakeTree(@"C:\");
        tree.Folder(@"Users\me\AppData\Local\Google\Chrome\User Data\Default\Cache", bytes: 300);
        tree.Folder(@"Users\me\AppData\Local\Google\Chrome\User Data\Profile 1\Cache", bytes: 200);
        tree.Folder(@"Users\me\AppData\Local\Google\Chrome\User Data\Default\History", bytes: 999);
        var rule = Rule("chrome", paths: [@"%LOCALAPPDATA%\Google\Chrome\User Data\*\Cache"]);

        CleanupGroup group = Assert.Single(Analyze(tree, rule));

        Assert.Equal(
            [$@"{Local}\Google\Chrome\User Data\Default\Cache", $@"{Local}\Google\Chrome\User Data\Profile 1\Cache"],
            group.Findings.Select(f => f.FullPath));
        Assert.Equal(500, group.TotalAllocatedBytes);
    }

    [Fact]
    public void Folder_name_rules_check_the_files_next_to_the_folder()
    {
        var tree = new FakeTree(@"C:\");
        tree.Folder(@"code\app\node_modules", bytes: 100);
        tree.Folder(@"code\lib\node_modules", bytes: 100);
        var env = new FakeEnvironment()
            .WithFiles(@"C:\code\app", "package.json", "package-lock.json")
            .WithFiles(@"C:\code\lib", "package.json");
        var rule = Rule("node", folderNames: ["node_modules"], requiresAll: ["package.json"], requiresAny: ["package-lock.json", "yarn.lock"]);

        CleanupGroup group = Assert.Single(Analyze(tree, rule, env));

        Assert.Equal(@"C:\code\app\node_modules", Assert.Single(group.Findings).FullPath);
    }

    [Fact]
    public void Folder_name_rules_support_file_patterns()
    {
        var tree = new FakeTree(@"C:\");
        tree.Folder(@"src\App\bin", bytes: 10);
        tree.Folder(@"src\App\obj", bytes: 10);
        tree.Folder(@"tools\bin", bytes: 10);
        var env = new FakeEnvironment().WithFiles(@"C:\src\App", "App.csproj");
        var rule = Rule("dotnet", folderNames: ["bin", "obj"], requiresAny: ["*.csproj"]);

        CleanupGroup group = Assert.Single(Analyze(tree, rule, env));

        Assert.Equal(2, group.Findings.Count);
        Assert.All(group.Findings, f => Assert.StartsWith(@"C:\src\App\", f.FullPath));
    }

    [Fact]
    public void Folder_name_rules_skip_excluded_folders()
    {
        var tree = new FakeTree(@"C:\");
        tree.Folder(@"Program Files\Editor\resources\app\node_modules", bytes: 100);
        var env = new FakeEnvironment().WithFiles(@"C:\Program Files\Editor\resources\app", "package.json");
        var rule = Rule("node", folderNames: ["node_modules"], requiresAll: ["package.json"]);
        var catalog = new RuleCatalog { FolderRulesExcludeUnder = ["%ProgramFiles%"], Rules = [rule] };

        Assert.Empty(new CleanupAnalyzer(catalog, env).Analyze(tree.Build()));
    }

    [Fact]
    public void A_matched_folder_is_not_searched_again_inside()
    {
        var tree = new FakeTree(@"C:\");
        tree.Folder(@"p\node_modules\a\node_modules", bytes: 100);
        var env = new FakeEnvironment()
            .WithFiles(@"C:\p", "package.json")
            .WithFiles(@"C:\p\node_modules\a", "package.json");
        var rule = Rule("node", folderNames: ["node_modules"], requiresAll: ["package.json"]);

        CleanupGroup group = Assert.Single(Analyze(tree, rule, env));

        Assert.Equal(@"C:\p\node_modules", Assert.Single(group.Findings).FullPath);
    }

    [Fact]
    public void Works_when_the_scan_root_is_a_subfolder()
    {
        var tree = new FakeTree(@"C:\Users\me");
        tree.Folder(@"AppData\Local\npm-cache", bytes: 50);
        var rule = Rule("npm", paths: [@"%LOCALAPPDATA%\npm-cache"]);

        CleanupGroup group = Assert.Single(Analyze(tree, rule));

        Assert.Equal($@"{Local}\npm-cache", Assert.Single(group.Findings).FullPath);
    }

    [Fact]
    public void Ignores_unknown_variables_empty_folders_and_paths_outside_the_scan()
    {
        var tree = new FakeTree(@"C:\");
        tree.Folder(@"Users\me\AppData\Local\Empty", bytes: 0);
        CleanupRule[] rules =
        [
            Rule("unknown", paths: [@"%NOT_DEFINED%\x"]),
            Rule("empty", paths: [@"%LOCALAPPDATA%\Empty"]),
            Rule("other-drive", paths: [@"D:\cache"]),
        ];
        var catalog = new RuleCatalog { Rules = rules };

        Assert.Empty(new CleanupAnalyzer(catalog, new FakeEnvironment()).Analyze(tree.Build()));
    }

    [Fact]
    public void Sorts_groups_by_risk_then_size()
    {
        var tree = new FakeTree(@"C:\");
        tree.Folder(@"a", bytes: 10);
        tree.Folder(@"b", bytes: 1_000);
        tree.Folder(@"c", bytes: 100);
        CleanupRule[] rules =
        [
            Rule("review-big", paths: [@"C:\b"], risk: CleanupRisk.Review),
            Rule("safe-small", paths: [@"C:\a"]),
            Rule("safe-medium", paths: [@"C:\c"]),
        ];

        IReadOnlyList<CleanupGroup> groups = new CleanupAnalyzer(new RuleCatalog { Rules = rules }, new FakeEnvironment()).Analyze(tree.Build());

        Assert.Equal(["safe-medium", "safe-small", "review-big"], groups.Select(g => g.Rule.Id));
    }

    [Fact]
    public void RemoveNested_keeps_only_the_outermost_folders()
    {
        var root = new DirectoryNode(@"C:\", null);
        DirectoryNode a = root.AddChild("a");
        DirectoryNode inner = a.AddChild("inner");
        DirectoryNode b = root.AddChild("b");

        IReadOnlyList<DirectoryNode> kept = CleanupAnalyzer.RemoveNested([inner, a, b]);

        Assert.Equal(2, kept.Count);
        Assert.Contains(a, kept);
        Assert.Contains(b, kept);
    }

    [Fact]
    public void The_sum_uses_the_given_sizes_and_counts_everything_once()
    {
        var root = new DirectoryNode(@"C:\", null);
        DirectoryNode a = root.AddChild("a");
        DirectoryNode inner = a.AddChild("inner");
        DirectoryNode b = root.AddChild("b");
        CleanupRule rule = Rule("r");
        CleanupFinding File(DirectoryNode folder, string name) =>
            new(rule, folder, new LargestFile(folder, name, 1, 1, DateTime.UnixEpoch));

        var findings = new List<(CleanupFinding, long)>
        {
            (new CleanupFinding(rule, inner), 10), // Inside "a".
            (new CleanupFinding(rule, a), 100),
            (new CleanupFinding(Rule("other"), a), 100), // Found by two rules.
            (File(inner, "x.bin"), 5), // Inside "a".
            (File(b, "y.bin"), 1_000),
            (File(b, "Y.bin"), 1_000), // The same file.
            (File(b, "z.bin"), 2_000),
        };
        Assert.Equal(3_100, CleanupAnalyzer.SumWithoutNested(findings));

        // The folders get other numbers, and "inner" leaves the tree: the sum stays.
        var fresh = new DirectoryNode(@"C:", null);
        fresh.SetOwnFiles(7, 7, 1);
        TreeAggregator.ComputeTotals(fresh);
        TreeEditor.Replace(a, fresh);
        Assert.Equal(3_100, CleanupAnalyzer.SumWithoutNested(findings));
    }

    private static IReadOnlyList<CleanupGroup> Analyze(FakeTree tree, CleanupRule rule, FakeEnvironment? env = null) =>
        new CleanupAnalyzer(new RuleCatalog { Rules = [rule] }, env ?? new FakeEnvironment()).Analyze(tree.Build());

    internal static CleanupRule Rule(
        string id,
        string[]? paths = null,
        string[]? folderNames = null,
        string[]? requiresAll = null,
        string[]? requiresAny = null,
        CleanupRisk risk = CleanupRisk.Safe,
        CleanupAction action = CleanupAction.RecycleFolder) => new()
        {
            Id = id,
            Name = id,
            Description = id,
            Risk = risk,
            Action = action,
            Paths = paths ?? [],
            FolderNames = folderNames ?? [],
            RequiresAll = requiresAll ?? [],
            RequiresAny = requiresAny ?? [],
        };

    /// <summary>Builds a DirectoryNode tree from relative paths, with sizes on the leaf folders.</summary>
    private sealed class FakeTree(string rootPath)
    {
        private readonly DirectoryNode _root = new(rootPath, null);

        public void Folder(string relativePath, long bytes)
        {
            DirectoryNode node = _root;
            foreach (string name in relativePath.Split('\\'))
            {
                node = node.Children.FirstOrDefault(c => c.Name == name) ?? node.AddChild(name);
            }

            node.SetOwnFiles(bytes, bytes, bytes > 0 ? 1 : 0);
        }

        public DirectoryNode Build()
        {
            TreeAggregator.ComputeTotals(_root);
            return _root;
        }
    }

}

public sealed class RuleCatalogTests
{
    [Fact]
    public void The_shipped_catalog_is_valid()
    {
        RuleCatalog catalog = RuleCatalogLoader.LoadFile(Path.Combine(AppContext.BaseDirectory, RuleCatalogLoader.DefaultFileName));

        Assert.NotEmpty(catalog.Rules);
        Assert.Contains(catalog.Rules, r => r.Risk == CleanupRisk.Protected);
        Assert.All(catalog.Rules.Where(r => r.Risk == CleanupRisk.Protected), r => Assert.False(r.CanRecycle));
    }

    [Theory]
    [InlineData("""{ "rules": [ { "id": "a", "name": "a", "description": "a", "paths": ["C:\\a"] }, { "id": "A", "name": "a", "description": "a", "paths": ["C:\\b"] } ] }""")]
    [InlineData("""{ "rules": [ { "id": "a", "name": "a", "description": "a" } ] }""")]
    [InlineData("""{ "rules": [ { "id": "a", "name": "a", "description": "a", "risk": "Protected", "action": "RecycleFolder", "paths": ["C:\\a"] } ] }""")]
    [InlineData("""{ "rules": [ { "id": "a", "name": "a", "description": "a", "action": "Manual", "paths": ["C:\\a"] } ] }""")]
    [InlineData("""{ "rules": [ { "id": "a", "name": "a", "description": "a", "action": "RecycleFolder", "folderNames": ["bin"] } ] }""")]
    [InlineData("""{ "rules": [ """)]
    public void Rejects_unsafe_or_broken_catalogs(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        Assert.Throws<InvalidDataException>(() => RuleCatalogLoader.Load(stream));
    }
}

public sealed class CleanupPlannerTests
{
    private readonly CleanupPlanner _planner = new(new FakeEnvironment());

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"D:\")]
    [InlineData(@"C:\Windows")]
    [InlineData(@"C:\Windows\System32\drivers")]
    [InlineData(@"C:\Windows\Temp")]
    [InlineData(@"C:\Program Files\App")]
    [InlineData(@"C:\Program Files (x86)\App\node_modules")]
    [InlineData(@"C:\Users")]
    [InlineData(@"C:\Users\me")]
    [InlineData(@"C:\Users\me\Downloads")]
    [InlineData(@"C:\Users\me\AppData\Local")]
    [InlineData(@"relative\path")]
    [InlineData("")]
    public void Refuses_critical_paths(string path) => Assert.False(_planner.IsSafeTarget(path));

    [Theory]
    [InlineData(@"C:\Windows\Temp\setup.log")]
    [InlineData(@"C:\Users\me\AppData\Local\Temp\x")]
    [InlineData(@"C:\Users\me\Downloads\old.zip")]
    [InlineData(@"D:\code\app\node_modules")]
    [InlineData(@"C:\Program FilesX\cache")]
    public void Allows_ordinary_paths(string path) => Assert.True(_planner.IsSafeTarget(path));

    [Theory]
    [InlineData(@"C:\Program Files\Epic Games\Game\Content\Paks\pak0.pak", true)]
    [InlineData(@"C:\Program Files\Epic Games", true)]
    [InlineData(@"C:\Users\me\AppData\Local\Programs\Tool", true)]
    [InlineData(@"C:\Program Files", false)]
    [InlineData(@"C:\Users\me\AppData\Local\Programs", false)]
    [InlineData(@"C:\Windows\System32\kernel32.dll", false)]
    [InlineData(@"C:\Windows", false)]
    [InlineData(@"C:\", false)]
    [InlineData(@"C:\Users\me", false)]
    public void User_choices_may_go_inside_Program_Files_but_never_Windows(string path, bool expected) =>
        Assert.Equal(expected, _planner.IsSafeTarget(path, TargetPolicy.UserChoice));

    [Theory]
    [InlineData(@"C:\Program Files\App\data.pak", true)]
    [InlineData(@"C:\Program Files (x86)\App", true)]
    [InlineData(@"C:\Users\me\AppData\Local\Programs\Code\Code.exe", true)]
    [InlineData(@"D:\Games\App\data.pak", false)]
    public void Detects_installed_programs(string path, bool expected) =>
        Assert.Equal(expected, _planner.IsInsideInstalledPrograms(path));

    [Fact]
    public void Plans_user_paths_without_nested_items_and_without_protected_ones()
    {
        CleanupPlan plan = _planner.BuildPlanForPaths(
            [@"D:\cache\big", @"D:\cache", @"C:\Windows\Fonts\a.ttf", @"C:\Program Files\App\data.pak", @"D:\cache\"]);

        Assert.Equal([@"D:\cache", @"C:\Program Files\App\data.pak"], plan.Targets);
        Assert.Equal([@"C:\Windows\Fonts\a.ttf"], plan.Rejected);
    }

    [Fact]
    public void Expands_contents_rules_to_their_entries_and_skips_nested_and_manual_findings()
    {
        using var temp = new TempTree();
        temp.File(@"cache\a.tmp", 10);
        temp.File(@"cache\sub\b.tmp", 10);
        temp.File(@"proj\node_modules\x\index.js", 10);
        temp.File(@"downloads\setup.exe", 10);

        var root = new DirectoryNode(temp.Root, null);
        DirectoryNode cache = root.AddChild("cache");
        DirectoryNode project = root.AddChild("proj");
        DirectoryNode modules = project.AddChild("node_modules");
        DirectoryNode downloads = root.AddChild("downloads");

        var contents = CleanupAnalyzerTests.Rule("cache", paths: ["x"], action: CleanupAction.RecycleContents);
        var folder = CleanupAnalyzerTests.Rule("node", paths: ["x"]);
        var manual = CleanupAnalyzerTests.Rule("dl", paths: ["x"], risk: CleanupRisk.Review, action: CleanupAction.Manual);

        CleanupPlan plan = new CleanupPlanner(new SystemCleanupEnvironment()).BuildPlan(
        [
            new CleanupFinding(contents, cache),
            new CleanupFinding(folder, modules),
            new CleanupFinding(folder, project), // ancestor of node_modules: node_modules is dropped
            new CleanupFinding(manual, downloads),
        ]);
        IReadOnlyList<string> paths = plan.Targets;
        Assert.Empty(plan.Rejected);

        Assert.Equal(
            new[]
            {
                Path.Combine(temp.Root, "cache", "a.tmp"),
                Path.Combine(temp.Root, "cache", "sub"),
                Path.Combine(temp.Root, "proj"),
            }.Order(),
            paths.Order());
    }
}
