using Clearloft.Memory;
using Clearloft.Memory.Focus;

namespace Clearloft.Tests;

public sealed class FocusJournalTests
{
    [Fact]
    public void Restore_at_start_skips_a_reused_process_id()
    {
        using var tree = new TempTree();
        var file = new FocusJournalFile(tree.Root);
        file.Save([new FocusJournalEntry(10, 100, 5), new FocusJournalEntry(11, 200, 4), new FocusJournalEntry(12, 300, 6)]);
        var controller = new FakeProcessController();
        controller.Add(new ProcessKey(10, 100), 2);
        controller.Add(new ProcessKey(11, 999), 2);
        controller.Add(new ProcessKey(12, 300), 2);

        int restored = FocusMode.RestoreJournal(file, controller);

        Assert.Equal(2, restored);
        Assert.Equal([(new ProcessKey(10, 100), 5), (new ProcessKey(12, 300), 6)], controller.Sets);
        Assert.False(file.Exists);
        Assert.False(File.Exists(Path.Combine(tree.Root, "focus.json")));
    }

    [Fact]
    public void A_broken_journal_file_loads_as_empty()
    {
        using var tree = new TempTree();
        File.WriteAllText(Path.Combine(tree.Root, "focus.json"), "{");
        var file = new FocusJournalFile(tree.Root);

        Assert.True(file.Exists);
        Assert.Empty(file.Load());
    }

    [Fact]
    public void A_missing_journal_file_loads_as_empty()
    {
        using var tree = new TempTree();
        var file = new FocusJournalFile(Path.Combine(tree.Root, "absent"));

        Assert.False(file.Exists);
        Assert.Empty(file.Load());
        file.Delete();
    }

    [Fact]
    public void Save_replaces_the_file_atomically()
    {
        using var tree = new TempTree();
        var file = new FocusJournalFile(tree.Root);
        file.Save([new FocusJournalEntry(1, 11, 5)]);

        FocusJournalEntry[] second = [new FocusJournalEntry(2, 22, 4), new FocusJournalEntry(3, 33, 6)];
        file.Save(second);

        Assert.Equal(second, file.Load());
        Assert.False(File.Exists(Path.Combine(tree.Root, "focus.json.tmp")));
        Assert.Contains("\"createTime\"", File.ReadAllText(Path.Combine(tree.Root, "focus.json")));
    }
}
