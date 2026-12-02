using Clearloft.Memory;

namespace Clearloft.Agent;

/// <summary>
/// Decides when a sample is followed by a compacting collection: when the history recorded since the last
/// compaction and the agent is in the 2-second mode (it builds a view every sample) or a leak analysis just ran.
/// So the 2-second mode compacts about once a minute and the 60-second mode once per analysis (every 10 minutes).
/// </summary>
/// <remarks>Not thread-safe: use it from the window thread.</remarks>
internal sealed class CompactionPolicy
{
    private MemoryHistory? _history;
    private long _version;

    /// <summary>True when the agent should compact now; the compaction then counts as done.</summary>
    /// <param name="history">The history of the monitor after the sample.</param>
    /// <param name="viewMode">True in the 2-second mode.</param>
    /// <param name="analysed">True when the sample ran a leak analysis.</param>
    public bool AfterSample(MemoryHistory history, bool viewMode, bool analysed)
    {
        if (ReferenceEquals(history, _history) && history.Version == _version)
        {
            return false;
        }

        if (!viewMode && !analysed)
        {
            return false;
        }

        Compacted(history);
        return true;
    }

    /// <summary>Notes a compaction made for another reason (an update check, the periodic timer, leaving the view).</summary>
    public void Compacted(MemoryHistory history)
    {
        _history = history;
        _version = history.Version;
    }
}
