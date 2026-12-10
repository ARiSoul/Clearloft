using Clearloft.Cleanup;
using Clearloft.Core;

namespace Clearloft.Tests;

/// <summary>
/// A name that ends in a dot or a space ("twin.", "twin ") has a twin without it ("twin"). Win32 drops the dot or the
/// space unless the path starts with \\?\, so a removal of "twin." must never reach "twin".
/// </summary>
public sealed class TrailingNameTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("twin.")]
    [InlineData("twin ")]
    public async Task Deletes_the_exact_folder_and_not_its_twin(string name)
    {
        using var tree = new TempTree();
        tree.ExactFile(name + @"\a.bin", 1_000);
        string twin = tree.File(@"twin\keep.bin", 500);
        var executor = new CleanupExecutor(new CleanupPlanner(new SystemCleanupEnvironment()));

        CleanupResult result = await executor.RunPathsAsync(
            [tree.Root + @"\" + name], CleanupMode.Permanent, ownerWindow: 0, progress: null, Token);

        Assert.Equal(1, result.ItemsDone);
        Assert.Equal(1_000, result.BytesFreed);
        Assert.True(File.Exists(twin), "The twin must survive.");
        Assert.False(Directory.Exists(@"\\?\" + tree.Root + @"\" + name));
    }

    [Fact]
    public async Task Deletes_the_exact_file_and_not_its_twin()
    {
        using var tree = new TempTree();
        tree.ExactFile("note.txt.", 100);
        string twin = tree.File("note.txt", 50);
        var executor = new CleanupExecutor(new CleanupPlanner(new SystemCleanupEnvironment()));

        CleanupResult result = await executor.RunPathsAsync(
            [tree.Root + @"\note.txt."], CleanupMode.Permanent, ownerWindow: 0, progress: null, Token);

        Assert.Equal(1, result.ItemsDone);
        Assert.True(File.Exists(twin), "The twin must survive.");
        Assert.False(File.Exists(@"\\?\" + tree.Root + @"\note.txt."));
    }

    [Fact]
    public async Task Deletes_inside_a_folder_whose_name_ends_in_a_dot()
    {
        using var tree = new TempTree();
        tree.ExactFile(@"dir.\old.bin", 100);
        string twin = tree.File(@"dir\old.bin", 50);
        var executor = new CleanupExecutor(new CleanupPlanner(new SystemCleanupEnvironment()));

        CleanupResult result = await executor.RunPathsAsync(
            [tree.Root + @"\dir.\old.bin"], CleanupMode.Permanent, ownerWindow: 0, progress: null, Token);

        Assert.Equal(1, result.ItemsDone);
        Assert.True(File.Exists(twin), "The twin must survive.");
        Assert.False(File.Exists(@"\\?\" + tree.Root + @"\dir.\old.bin"));
    }

    [Theory]
    [InlineData("twin.")]
    [InlineData(@"dir.\twin")]
    public async Task The_Recycle_Bin_leaves_a_path_with_such_a_name(string relativePath)
    {
        // The shell drops the dot too, and it has no exact form. Clearloft leaves the item and says why.
        using var tree = new TempTree();
        tree.ExactFile(relativePath + @"\a.bin", 100);
        string twin = tree.File(@"twin\keep.bin", 50);
        string twinInDir = tree.File(@"dir\twin\keep.bin", 50);
        var executor = new CleanupExecutor(new CleanupPlanner(new SystemCleanupEnvironment()));

        CleanupResult result = await executor.RunPathsAsync(
            [tree.Root + @"\" + relativePath], CleanupMode.RecycleBin, ownerWindow: 0, progress: null, Token);

        Assert.Equal(0, result.ItemsDone);
        Assert.Equal(0, result.ItemsFailed);
        Assert.Equal(1, result.ItemsNotRecyclable);
        Assert.True(File.Exists(twin));
        Assert.True(File.Exists(twinInDir));
        Assert.True(File.Exists(@"\\?\" + tree.Root + @"\" + relativePath + @"\a.bin"));
    }

    [Fact]
    public async Task Empties_the_exact_folder_of_a_contents_rule()
    {
        using var tree = new TempTree();
        tree.ExactFile(@"cache.\a.tmp", 1_000);
        tree.ExactFile(@"cache.\sub\b.tmp", 2_000);
        string twin = tree.File(@"cache\keep.tmp", 50);
        var root = new DirectoryNode(tree.Root, null);
        DirectoryNode cache = root.AddChild("cache.");
        var contents = CleanupAnalyzerTests.Rule("cache", paths: ["x"], action: CleanupAction.RecycleContents);
        var planner = new CleanupPlanner(new SystemCleanupEnvironment());

        CleanupPlan plan = planner.BuildPlan([new CleanupFinding(contents, cache)]);
        Assert.Equal(
            new[] { tree.Root + @"\cache.\a.tmp", tree.Root + @"\cache.\sub" }.Order(),
            plan.Targets.Order());

        CleanupResult result = await new CleanupExecutor(planner).RunAsync(
            [new CleanupFinding(contents, cache)], CleanupMode.Permanent, ownerWindow: 0, progress: null, Token);

        Assert.Equal(2, result.ItemsDone);
        Assert.Equal(3_000, result.BytesFreed);
        Assert.True(File.Exists(twin), "The twin must survive.");
        Assert.True(Directory.Exists(@"\\?\" + tree.Root + @"\cache."), "RecycleContents keeps the folder.");
    }

    [Theory]
    [InlineData(@"D:\x\twin.")]
    [InlineData(@"D:\x\twin ")]
    [InlineData(@"D:\x.\twin")]
    public void Plans_keep_the_exact_name(string path)
    {
        CleanupPlan plan = new CleanupPlanner(new FakeEnvironment()).BuildPlanForPaths([path, @"D:\x\twin"]);

        Assert.Equal(new[] { path, @"D:\x\twin" }.Order(), plan.Targets.Order());
        Assert.Empty(plan.Rejected);
    }

    [Theory]
    [InlineData(@"D:\x\..\y")]
    [InlineData(@"D:\x\.\y")]
    [InlineData(@"D:/x/y")]
    [InlineData(@"D:\x\\y")]
    [InlineData(@"\\?\D:\x\y")]
    [InlineData(@"\\?\C:\Windows")]
    [InlineData(@"\\.\C:\Windows")]
    [InlineData(@"\??\C:\Windows\System32")]
    [InlineData(@"D:\x::$INDEX_ALLOCATION")]
    [InlineData(@"D:\x\a.txt:stream")]
    [InlineData(@"C:\Windows.\System32")]
    [InlineData(@"C:\Users\me.")]
    [InlineData(@"C:\Users\me\Downloads ")]
    public void Refuses_paths_that_are_not_in_their_exact_form_or_that_trim_to_a_protected_one(string path)
    {
        var planner = new CleanupPlanner(new FakeEnvironment());

        Assert.False(planner.IsSafeTarget(path, TargetPolicy.UserChoice));
        Assert.Equal([path], planner.BuildPlanForPaths([path]).Rejected);
    }

    [Theory]
    [InlineData(@"\\server\share", true)]
    [InlineData(@"\\server\share\a.", true)]
    [InlineData(@"C:\", true)]
    [InlineData(@"C:\a\", false)]
    [InlineData(@"\\server\share\\a", false)]
    [InlineData(@"\??\C:\a", false)]
    [InlineData(@"C:\a:b", false)]
    public void Knows_the_plain_form(string path, bool expected) =>
        Assert.Equal(expected, ExactPath.IsPlain(path));

    [Fact]
    public async Task Deletes_a_tree_whose_subfolder_has_a_twin_next_to_it()
    {
        using var tree = new TempTree();
        tree.ExactFile(@"victim\sub.\a.bin", 100);
        string twin = tree.File(@"victim\sub\keep.bin", 50);
        string outside = tree.File(@"keep\b.bin", 50);
        var executor = new CleanupExecutor(new CleanupPlanner(new SystemCleanupEnvironment()));

        // Only "sub." goes: "sub" is a different folder, picked on its own.
        CleanupResult result = await executor.RunPathsAsync(
            [tree.Root + @"\victim\sub."], CleanupMode.Permanent, ownerWindow: 0, progress: null, Token);

        Assert.Equal(1, result.ItemsDone);
        Assert.True(File.Exists(twin), "The twin must survive.");
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void Lists_the_entries_of_a_contents_folder_at_a_drive_root_in_plain_form()
    {
        // Path.Join adds no second separator after "D:\".
        Assert.Equal(@"D:\x", Path.Join(@"D:\", "x"));
        Assert.True(new CleanupPlanner(new FakeEnvironment()).IsSafeTarget(Path.Join(@"D:\", "x")));
    }

    [Theory]
    [InlineData(@"C:\a.\b", true)]
    [InlineData(@"C:\a\b ", true)]
    [InlineData(@"\\server\share\a.", true)]
    [InlineData(@"C:\a\b", false)]
    [InlineData(@"C:\a.b\c", false)]
    [InlineData(@"C:\", false)]
    public void Finds_names_that_Win32_would_trim(string path, bool expected) =>
        Assert.Equal(expected, ExactPath.HasTrimmedName(path));

    [Theory]
    [InlineData(@"C:\a.", @"\\?\C:\a.")]
    [InlineData(@"\\server\share\a ", @"\\?\UNC\server\share\a ")]
    [InlineData(@"\\?\C:\a", @"\\?\C:\a")]
    public void Builds_the_exact_form(string path, string expected) =>
        Assert.Equal(expected, ExactPath.ToExtended(path));
}
