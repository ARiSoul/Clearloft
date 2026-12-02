namespace Clearloft.Memory.Focus;

/// <summary>
/// Focus mode: every process outside the active app gets a low memory priority, and the ones that stay idle
/// get their working set emptied once. The active app is the foreground process's group plus its child
/// processes. The original priorities go to a journal, so a crash can be undone at the next start.
/// </summary>
/// <remarks>Not thread-safe: the agent calls it from one thread.</remarks>
public sealed class FocusMode(IProcessController processes, IFocusJournalStore journal, TimeProvider time, FocusExclusionContext context)
{
    /// <summary>MEMORY_PRIORITY_LOW.</summary>
    public const int LowPriority = 2;

    /// <summary>A process whose CPU time grew less than <see cref="IdleCpuSeconds"/> for this long is idle.</summary>
    public static readonly TimeSpan IdleTime = TimeSpan.FromMinutes(5);

    /// <summary>Idleness is checked at most this often.</summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(1);

    /// <summary>
    /// A check may come this much early. In the 60-second mode the samples can come a few milliseconds early, and a strict
    /// minute would then skip every second sample.
    /// </summary>
    public static readonly TimeSpan CheckTolerance = TimeSpan.FromSeconds(5);

    /// <summary>CPU growth, in seconds, that makes a process active again.</summary>
    public const double IdleCpuSeconds = 1.0;

    /// <summary>The original priority of every process changed since Enable. This is the journal.</summary>
    private readonly Dictionary<ProcessKey, int> recorded = [];

    /// <summary>The processes that are at <see cref="LowPriority"/> now.</summary>
    private readonly HashSet<ProcessKey> lowered = [];

    /// <summary>The processes that could not be changed, with the name of their app.</summary>
    private readonly Dictionary<ProcessKey, string> notChanged = [];

    private readonly Dictionary<ProcessKey, IdleClock> idle = [];

    private HashSet<ProcessKey> active = [];
    private int foregroundId;
    private DateTimeOffset lastCheck;
    private bool journalChanged;

    public bool IsOn { get; private set; }

    /// <summary>The number of processes at <see cref="LowPriority"/> now.</summary>
    public int Changed => lowered.Count;

    /// <summary>The number of processes that could not be read or set (elevated, protected, exited).</summary>
    public int NotChanged => notChanged.Count;

    /// <summary>The names of the apps with at least one process that could not be changed, sorted.</summary>
    public IReadOnlyList<string> NotChangedApps => [.. notChanged.Values.Distinct().Order(StringComparer.CurrentCulture)];

    /// <summary>Turns focus mode on: lowers every process outside the active app. Does nothing when it is on.</summary>
    public void Enable(IReadOnlyList<AppGroup> apps, int foregroundProcessId)
    {
        if (IsOn)
        {
            return;
        }

        IsOn = true;
        foregroundId = foregroundProcessId;
        active = ActiveSet(apps, foregroundProcessId);
        lastCheck = time.GetUtcNow();

        journalChanged = true; // Enable always saves the journal, once.
        LowerAll([.. Processes(apps).Where(x => !active.Contains(x.Process.Key))]);
    }

    /// <summary>
    /// The foreground moved to another process. The new active app goes back to its original priority;
    /// the old one goes back to <see cref="LowPriority"/>. Nothing is trimmed here.
    /// </summary>
    public void OnForeground(int processId, IReadOnlyList<AppGroup> apps)
    {
        if (!IsOn)
        {
            return;
        }

        // The old set as it is now (new child processes included), plus what it held before.
        HashSet<ProcessKey> previous = ActiveSet(apps, foregroundId);
        previous.UnionWith(active);

        foregroundId = processId;
        active = ActiveSet(apps, processId);

        foreach (ProcessKey key in active)
        {
            Restore(key);
        }

        LowerAll([.. Processes(apps).Where(x => previous.Contains(x.Process.Key) && !active.Contains(x.Process.Key))]);
    }

    /// <summary>Checks the lowered processes for idleness, at most once per <see cref="CheckInterval"/>, and trims the idle ones once.</summary>
    public void Tick(IReadOnlyList<AppGroup> apps)
    {
        DateTimeOffset now = time.GetUtcNow();
        if (!IsOn || now - lastCheck < CheckInterval - CheckTolerance)
        {
            return;
        }

        lastCheck = now;
        Dictionary<ProcessKey, ProcessMemory> running = [];
        foreach (var (_, process) in Processes(apps))
        {
            running[process.Key] = process;
        }

        ForgetExited(running);
        foreach (ProcessKey key in lowered)
        {
            if (!active.Contains(key))
            {
                CheckIdle(key, running[key].CpuTime, now);
            }
        }

        SaveJournalIfChanged();
    }

    /// <summary>Turns focus mode off: restores every recorded priority and deletes the journal.</summary>
    public void Disable()
    {
        if (!IsOn)
        {
            return;
        }

        foreach (var (key, priority) in recorded)
        {
            // A process that exited or refuses is skipped.
            processes.TrySetMemoryPriority(key, priority);
        }

        journal.Delete();
        recorded.Clear();
        lowered.Clear();
        notChanged.Clear();
        idle.Clear();
        active = [];
        journalChanged = false;
        IsOn = false;
    }

    /// <summary>
    /// Undoes a journal left by a crash: restores the entries whose process still runs (same id and create
    /// time), then deletes the journal. Returns the number restored.
    /// </summary>
    public static int RestoreJournal(IFocusJournalStore journal, IProcessController processes)
    {
        int restored = 0;
        foreach (FocusJournalEntry entry in journal.Load())
        {
            if (processes.TrySetMemoryPriority(new ProcessKey(entry.Id, entry.CreateTime), entry.Priority))
            {
                restored++;
            }
        }

        journal.Delete();
        return restored;
    }

    /// <summary>
    /// Records the originals of the candidates, saves the journal (once, when it changed), and only then sets
    /// <see cref="LowPriority"/>: a crash never leaves a lowered process without its original on disk.
    /// </summary>
    private void LowerAll(List<(AppGroup Group, ProcessMemory Process)> candidates)
    {
        List<(AppGroup Group, ProcessMemory Process)> toLower = [.. candidates.Where(c => Record(c.Group, c.Process))];
        SaveJournalIfChanged();
        foreach (var (group, process) in toLower)
        {
            SetLow(group, process);
        }
    }

    /// <summary>Records the original priority the first time. False when the process is skipped or cannot be read.</summary>
    private bool Record(AppGroup group, ProcessMemory process)
    {
        ProcessKey key = process.Key;
        if (lowered.Contains(key) || FocusExclusions.IsExcluded(process, context))
        {
            return false;
        }

        if (recorded.ContainsKey(key))
        {
            return true;
        }

        if (!processes.TryGetMemoryPriority(key, out int original))
        {
            notChanged[key] = group.DisplayName;
            return false;
        }

        recorded[key] = original;
        journalChanged = true;
        return true;
    }

    private void SetLow(AppGroup group, ProcessMemory process)
    {
        ProcessKey key = process.Key;
        if (!processes.TrySetMemoryPriority(key, LowPriority))
        {
            notChanged[key] = group.DisplayName;
            return;
        }

        lowered.Add(key);
        notChanged.Remove(key);
        idle[key] = IdleClock.Start(process.CpuTime, time.GetUtcNow());
    }

    private void Restore(ProcessKey key)
    {
        // A process that refuses stays in the lowered set: it is still low.
        if (lowered.Contains(key) && processes.TrySetMemoryPriority(key, recorded[key]))
        {
            lowered.Remove(key);
            idle.Remove(key);
        }
    }

    private void CheckIdle(ProcessKey key, TimeSpan cpu, DateTimeOffset now)
    {
        IdleClock clock = idle.TryGetValue(key, out IdleClock found) ? found : IdleClock.Start(cpu, now);

        if ((cpu - clock.LastCpu).TotalSeconds >= IdleCpuSeconds)
        {
            // Active in this check: it may be trimmed again once it is idle again.
            clock = IdleClock.Start(cpu, now);
        }
        else if ((cpu - clock.StartCpu).TotalSeconds >= IdleCpuSeconds)
        {
            // Small growth that adds up: not idle, but not a new burst of work either.
            clock = clock with { StartCpu = cpu, LastCpu = cpu, Since = now };
        }
        else if (!clock.Trimmed && now - clock.Since >= IdleTime)
        {
            processes.TryTrimWorkingSet(key);
            clock = clock with { LastCpu = cpu, Trimmed = true };
        }
        else
        {
            clock = clock with { LastCpu = cpu };
        }

        idle[key] = clock;
    }

    private void ForgetExited(Dictionary<ProcessKey, ProcessMemory> running)
    {
        foreach (ProcessKey key in recorded.Keys.Where(k => !running.ContainsKey(k)).ToList())
        {
            recorded.Remove(key);
            lowered.Remove(key);
            idle.Remove(key);
            journalChanged = true;
        }

        foreach (ProcessKey key in notChanged.Keys.Where(k => !running.ContainsKey(k)).ToList())
        {
            notChanged.Remove(key);
        }
    }

    private void SaveJournalIfChanged()
    {
        if (journalChanged)
        {
            SaveJournal();
        }
    }

    private void SaveJournal()
    {
        journal.Save([.. recorded.Select(r => new FocusJournalEntry(r.Key.Id, r.Key.CreateTime, r.Value))]);
        journalChanged = false;
    }

    /// <summary>
    /// The foreground process's group plus all its descendants by parent id. Empty when the process is not in
    /// the list: then no listed process is active, which is the same as a set of just that id.
    /// </summary>
    private static HashSet<ProcessKey> ActiveSet(IReadOnlyList<AppGroup> apps, int foregroundProcessId)
    {
        AppGroup? group = apps.FirstOrDefault(g => g.Processes.Any(p => p.Id == foregroundProcessId));
        if (group is null)
        {
            return [];
        }

        ILookup<int, ProcessMemory> children = apps.SelectMany(g => g.Processes).ToLookup(p => p.ParentId);
        HashSet<ProcessKey> result = [];
        Queue<ProcessMemory> pending = new(group.Processes);
        while (pending.TryDequeue(out ProcessMemory? process))
        {
            if (!result.Add(process.Key))
            {
                continue; // Seen already: parent ids can form a cycle.
            }

            // A child is never older than its parent; an older one names a reused parent id.
            foreach (ProcessMemory child in children[process.Id].Where(c => c.CreateTime >= process.CreateTime))
            {
                pending.Enqueue(child);
            }
        }

        return result;
    }

    private static IEnumerable<(AppGroup Group, ProcessMemory Process)> Processes(IReadOnlyList<AppGroup> apps) =>
        apps.SelectMany(g => g.Processes.Select(p => (g, p)));

    /// <summary>The idle state of one lowered process.</summary>
    /// <param name="StartCpu">The CPU time when the idle clock started.</param>
    /// <param name="LastCpu">The CPU time at the last check.</param>
    /// <param name="Since">When the idle clock started (the process was last seen active).</param>
    /// <param name="Trimmed">True after the trim, until the process is active again.</param>
    private readonly record struct IdleClock(TimeSpan StartCpu, TimeSpan LastCpu, DateTimeOffset Since, bool Trimmed)
    {
        public static IdleClock Start(TimeSpan cpu, DateTimeOffset now) => new(cpu, cpu, now, Trimmed: false);
    }
}
