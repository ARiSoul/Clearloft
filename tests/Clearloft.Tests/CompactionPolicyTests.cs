using Clearloft.Agent;
using Clearloft.Memory;

namespace Clearloft.Tests;

public sealed class CompactionPolicyTests
{
    private static readonly DateTime T0 = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly IReadOnlySet<string> NoKeep = new HashSet<string>();

    private static void Record(MemoryHistory history, int minute) =>
        history.Record(T0.AddMinutes(minute), [new AppGroup("a", "a", null, [])], 0, NoKeep);

    [Fact]
    public void Compacts_in_view_mode_once_per_history_record()
    {
        var policy = new CompactionPolicy();
        var history = new MemoryHistory();
        Record(history, 0);

        Assert.True(policy.AfterSample(history, viewMode: true, analysed: false));
        Assert.False(policy.AfterSample(history, viewMode: true, analysed: false));

        Record(history, 1);
        Assert.True(policy.AfterSample(history, viewMode: true, analysed: false));
    }

    [Fact]
    public void Compacts_outside_view_mode_only_after_an_analysis()
    {
        var policy = new CompactionPolicy();
        var history = new MemoryHistory();
        Record(history, 0);

        Assert.False(policy.AfterSample(history, viewMode: false, analysed: false));
        Assert.True(policy.AfterSample(history, viewMode: false, analysed: true));
        Assert.False(policy.AfterSample(history, viewMode: false, analysed: true));
    }

    [Fact]
    public void Another_compaction_counts_as_the_last_one()
    {
        var policy = new CompactionPolicy();
        var history = new MemoryHistory();
        Record(history, 0);

        policy.Compacted(history);

        Assert.False(policy.AfterSample(history, viewMode: true, analysed: true));
        Assert.True(policy.AfterSample(new MemoryHistory(), viewMode: true, analysed: false));
    }
}
