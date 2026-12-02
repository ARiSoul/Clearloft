using Clearloft.Memory;
using Clearloft.Memory.Focus;

namespace Clearloft.Tests;

public sealed class FocusModeTests
{
    private const int Session = 1;

    private readonly FakeProcessController controller = new();
    private readonly MemoryJournalStore journal = new();
    private readonly FakeTimeProvider time = new();

    private static readonly FocusExclusionContext Context = new(
        Session, @"C:\Windows", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "game.exe" });

    [Fact]
    public void Enable_lowers_background_apps_and_keeps_the_active_app()
    {
        var (apps, a, b, c) = ThreeApps();
        FocusMode focus = NewFocus();

        focus.Enable(apps, a.Id);

        Assert.True(focus.IsOn);
        Assert.Equal(FocusMode.LowPriority, controller.Priority(b));
        Assert.Equal(FocusMode.LowPriority, controller.Priority(c));
        Assert.Equal(5, controller.Priority(a));
        Assert.DoesNotContain(controller.Sets, s => s.Key == a.Key);
        Assert.Equal(2, focus.Changed);
        Assert.Equal(0, focus.NotChanged);
        Assert.Equal(1, journal.Saves);
    }

    [Fact]
    public void Children_of_the_active_app_stay_untouched()
    {
        ProcessMemory a = Proc(1, @"C:\Apps\a.exe", parent: 3); // A cycle: a, child, grandchild, a.
        ProcessMemory child = Proc(2, @"C:\Apps\helper.exe", parent: 1);
        ProcessMemory grandchild = Proc(3, @"C:\Apps\worker.exe", parent: 2);
        ProcessMemory b = Proc(4, @"C:\Apps\b.exe", parent: 5);
        ProcessMemory cycle = Proc(5, @"C:\Apps\cycle.exe", parent: 4);
        IReadOnlyList<AppGroup> apps = Groups(a, child, grandchild, b, cycle);
        FocusMode focus = NewFocus();

        focus.Enable(apps, a.Id);

        Assert.DoesNotContain(controller.Sets, s => s.Key == a.Key || s.Key == child.Key || s.Key == grandchild.Key);
        Assert.Equal(FocusMode.LowPriority, controller.Priority(b));
        Assert.Equal(FocusMode.LowPriority, controller.Priority(cycle));
    }

    [Fact]
    public void Excluded_processes_are_never_changed()
    {
        ProcessMemory a = Proc(1, @"C:\Apps\a.exe");
        ProcessMemory explorer = Proc(2, @"D:\Shell\EXPLORER.EXE");
        ProcessMemory system = Proc(3, @"c:\windows\System32\svchost.exe");
        ProcessMemory otherSession = Proc(4, @"C:\Apps\other.exe", session: 2);
        ProcessMemory game = Proc(5, @"C:\Games\Game.exe");
        ProcessMemory noPath = Proc(6, null);
        ProcessMemory b = Proc(7, @"C:\Apps\b.exe");
        IReadOnlyList<AppGroup> apps = Groups(a, explorer, system, otherSession, game, noPath, b);
        FocusMode focus = NewFocus();

        focus.Enable(apps, a.Id);

        Assert.Equal([b.Key], controller.Sets.Select(s => s.Key).Distinct());
        Assert.Equal(1, focus.Changed);
        Assert.Equal(0, focus.NotChanged);
    }

    [Fact]
    public void A_folder_named_like_the_windows_folder_is_not_excluded()
    {
        ProcessMemory p = Proc(1, @"C:\WindowsApps\tool.exe");

        Assert.False(FocusExclusions.IsExcluded(p, Session, @"C:\Windows", new HashSet<string>()));
        Assert.True(FocusExclusions.IsExcluded(p with { ExecutablePath = @"C:\Windows\tool.exe" }, Session, @"C:\Windows\", new HashSet<string>()));
    }

    [Fact]
    public void The_diagnostic_scope_changes_only_one_image_name()
    {
        ProcessMemory a = Proc(1, @"C:\Apps\a.exe");
        ProcessMemory probe = Proc(2, @"C:\Temp\Probe.exe");
        ProcessMemory b = Proc(3, @"C:\Apps\b.exe");
        FocusMode focus = new(controller, journal, time, Context with { OnlyImageName = "probe.exe" });

        focus.Enable(Groups(a, probe, b), a.Id);

        Assert.Equal([probe.Key], controller.Sets.Select(s => s.Key));
    }

    [Fact]
    public void A_process_that_cannot_be_set_counts_as_not_changed()
    {
        var (apps, a, b, _) = ThreeApps();
        controller.Refused.Add(b.Key);
        FocusMode focus = NewFocus();

        focus.Enable(apps, a.Id);

        Assert.Equal(1, focus.Changed);
        Assert.Equal(1, focus.NotChanged);
        Assert.Equal(["B"], focus.NotChangedApps);
    }

    [Fact]
    public void A_foreground_process_outside_the_list_leaves_every_listed_app_in_the_set()
    {
        var (apps, a, b, c) = ThreeApps();
        FocusMode focus = NewFocus();

        focus.Enable(apps, 999);

        Assert.Equal(3, focus.Changed);
        Assert.All([a, b, c], p => Assert.Equal(FocusMode.LowPriority, controller.Priority(p)));
    }

    [Fact]
    public void Switching_restores_the_new_app_and_lowers_the_old_one()
    {
        var (apps, a, b, _) = ThreeApps();
        FocusMode focus = NewFocus();
        focus.Enable(apps, a.Id);

        focus.OnForeground(b.Id, apps);

        Assert.Equal(4, controller.Priority(b));
        Assert.Equal(FocusMode.LowPriority, controller.Priority(a));
        Assert.Empty(controller.Trims);
        Assert.Equal(2, focus.Changed);
    }

    [Fact]
    public void The_original_priority_is_recorded_once()
    {
        var (apps, a, b, c) = ThreeApps();
        FocusMode focus = NewFocus();
        focus.Enable(apps, a.Id);

        focus.OnForeground(b.Id, apps);
        focus.OnForeground(a.Id, apps);
        focus.OnForeground(b.Id, apps);

        Assert.Equal(1, controller.Reads[a.Key]);
        Assert.Equal(1, controller.Reads[b.Key]);
        Assert.Equal(
            [new FocusJournalEntry(a.Id, a.CreateTime, 5), new FocusJournalEntry(b.Id, b.CreateTime, 4), new FocusJournalEntry(c.Id, c.CreateTime, 6)],
            journal.Entries!.OrderBy(e => e.Id));
    }

    [Fact]
    public void Enable_saves_each_original_before_it_lowers_the_process()
    {
        var (apps, a, _, _) = ThreeApps();
        controller.WatchJournal(journal);
        FocusMode focus = NewFocus();

        focus.Enable(apps, a.Id);

        Assert.Equal(2, controller.LowSets.Count);
        Assert.All(controller.LowSets, s => Assert.Contains(s.Journal, e => e.Id == s.Key.Id && e.CreateTime == s.Key.CreateTime));
        Assert.Equal(1, journal.Saves);
    }

    [Fact]
    public void Switching_saves_a_new_original_before_it_lowers_the_process()
    {
        var (apps, a, b, _) = ThreeApps();
        FocusMode focus = NewFocus();
        focus.Enable(apps, a.Id);
        controller.WatchJournal(journal);

        focus.OnForeground(b.Id, apps);

        (ProcessKey key, IReadOnlyList<FocusJournalEntry> saved) = Assert.Single(controller.LowSets);
        Assert.Equal(a.Key, key);
        Assert.Contains(new FocusJournalEntry(a.Id, a.CreateTime, 5), saved);
        Assert.Equal(2, journal.Saves);
    }

    [Fact]
    public void An_app_started_later_joins_when_it_loses_the_foreground()
    {
        var (apps, a, b, c) = ThreeApps();
        FocusMode focus = NewFocus();
        focus.Enable(apps, a.Id);
        ProcessMemory d = Proc(4, @"C:\Apps\d.exe");
        IReadOnlyList<AppGroup> later = Groups(a, b, c, d);

        time.Advance(TimeSpan.FromMinutes(10));
        focus.Tick(later);
        Assert.DoesNotContain(controller.Sets, s => s.Key == d.Key);

        focus.OnForeground(d.Id, later);
        Assert.DoesNotContain(controller.Sets, s => s.Key == d.Key);

        focus.OnForeground(a.Id, later);
        Assert.Equal(FocusMode.LowPriority, controller.Priority(d));
        Assert.Contains(new FocusJournalEntry(d.Id, d.CreateTime, 5), journal.Entries!);
    }

    [Fact]
    public void Idle_processes_are_trimmed_once_after_five_minutes()
    {
        ProcessMemory a = Proc(1, @"C:\Apps\a.exe");
        ProcessMemory b = Proc(2, @"C:\Apps\b.exe");
        FocusMode focus = NewFocus();
        focus.Enable(Groups(a, b), a.Id);

        for (int minute = 1; minute <= 4; minute++)
        {
            time.Advance(TimeSpan.FromMinutes(1));
            focus.Tick(Groups(a, b));
        }

        Assert.Empty(controller.Trims);

        time.Advance(TimeSpan.FromMinutes(1));
        focus.Tick(Groups(a, b));
        Assert.Equal([b.Key], controller.Trims);

        time.Advance(TimeSpan.FromMinutes(1));
        focus.Tick(Groups(a, b));
        Assert.Single(controller.Trims);

        ProcessMemory busy = b with { CpuTime = TimeSpan.FromSeconds(2) };
        time.Advance(TimeSpan.FromMinutes(1));
        focus.Tick(Groups(a, busy));
        for (int minute = 1; minute <= 4; minute++)
        {
            time.Advance(TimeSpan.FromMinutes(1));
            focus.Tick(Groups(a, busy));
        }

        Assert.Single(controller.Trims);

        time.Advance(TimeSpan.FromMinutes(1));
        focus.Tick(Groups(a, busy));
        Assert.Equal([b.Key, b.Key], controller.Trims);
    }

    [Fact]
    public void A_sample_a_few_milliseconds_early_does_not_skip_the_check()
    {
        ProcessMemory a = Proc(1, @"C:\Apps.exe");
        ProcessMemory b = Proc(2, @"C:\Apps.exe");
        FocusMode focus = NewFocus();
        focus.Enable(Groups(a, b), a.Id);

        // The 60-second mode: samples come about every 59.98 s, and the checks must not slip to every second sample.
        for (int sample = 1; sample <= 5; sample++)
        {
            time.Advance(TimeSpan.FromSeconds(59.98));
            focus.Tick(Groups(a, b));
        }

        Assert.Empty(controller.Trims);

        time.Advance(TimeSpan.FromSeconds(59.98));
        focus.Tick(Groups(a, b));
        Assert.Equal([b.Key], controller.Trims);
    }

    [Fact]
    public void Tick_checks_at_most_once_a_minute()
    {
        ProcessMemory a = Proc(1, @"C:\Apps\a.exe");
        ProcessMemory b = Proc(2, @"C:\Apps\b.exe");
        FocusMode focus = NewFocus();
        focus.Enable(Groups(a, b), a.Id);

        time.Advance(TimeSpan.FromSeconds(4 * 60 + 55));
        focus.Tick(Groups(a, b));
        time.Advance(TimeSpan.FromSeconds(10));
        focus.Tick(Groups(a, b));

        Assert.Empty(controller.Trims);

        time.Advance(TimeSpan.FromSeconds(50));
        focus.Tick(Groups(a, b));

        Assert.Equal([b.Key], controller.Trims);
    }

    [Fact]
    public void Tick_forgets_exited_processes()
    {
        var (apps, a, b, c) = ThreeApps();
        FocusMode focus = NewFocus();
        focus.Enable(apps, a.Id);

        time.Advance(TimeSpan.FromMinutes(1));
        focus.Tick(Groups(a, b));

        Assert.Equal(1, focus.Changed);
        Assert.DoesNotContain(journal.Entries!, e => e.Id == c.Id);
    }

    [Fact]
    public void Disable_restores_everything_and_deletes_the_journal()
    {
        var (apps, a, b, c) = ThreeApps();
        FocusMode focus = NewFocus();
        focus.Enable(apps, a.Id);
        focus.OnForeground(b.Id, apps);

        focus.Disable();

        Assert.Equal(5, controller.Priority(a));
        Assert.Equal(4, controller.Priority(b));
        Assert.Equal(6, controller.Priority(c));
        Assert.False(journal.Exists);
        Assert.False(focus.IsOn);
        Assert.Equal(0, focus.Changed);
    }

    [Fact]
    public void Calls_while_off_do_nothing()
    {
        var (apps, _, b, _) = ThreeApps();
        FocusMode focus = NewFocus();

        focus.OnForeground(b.Id, apps);
        time.Advance(TimeSpan.FromMinutes(10));
        focus.Tick(apps);

        Assert.Empty(controller.Sets);
        Assert.Empty(controller.Trims);
        Assert.False(journal.Exists);
    }

    private FocusMode NewFocus() => new(controller, journal, time, Context);

    private (IReadOnlyList<AppGroup> Apps, ProcessMemory A, ProcessMemory B, ProcessMemory C) ThreeApps()
    {
        ProcessMemory a = Proc(1, @"C:\Apps\a.exe");
        ProcessMemory b = Proc(2, @"C:\Apps\b.exe");
        ProcessMemory c = Proc(3, @"C:\Apps\c.exe");
        controller.Add(a, 5);
        controller.Add(b, 4);
        controller.Add(c, 6);
        return (Groups(a, b, c), a, b, c);
    }

    internal static ProcessMemory Proc(int id, string? path, int parent = 0, int session = Session) =>
        new(id, parent, Path.GetFileNameWithoutExtension(path) ?? $"p{id}", path, session,
            PrivateBytes: 1 << 20, WorkingSetBytes: 1 << 20, CpuTime: TimeSpan.Zero, HasVisibleWindow: false);

    /// <summary>
    /// One group per process, named after its file name in upper case ("a.exe" → "A"). A process the
    /// controller does not know yet starts running at priority 5.
    /// </summary>
    private IReadOnlyList<AppGroup> Groups(params ProcessMemory[] processes)
    {
        foreach (ProcessMemory p in processes)
        {
            controller.AddIfMissing(p.Key, 5);
        }

        return [.. processes.Select(p => new AppGroup($"g{p.Id}", p.Name.ToUpperInvariant(), p.ExecutablePath, [p]))];
    }
}

/// <summary>A process controller over a table of running processes. Records every call.</summary>
internal sealed class FakeProcessController : IProcessController
{
    private readonly Dictionary<ProcessKey, int> priorities = [];

    public HashSet<ProcessKey> Refused { get; } = [];

    public List<(ProcessKey Key, int Priority)> Sets { get; } = [];

    public List<ProcessKey> Trims { get; } = [];

    /// <summary>Each set to the low priority, with the journal as it was saved at that moment.</summary>
    public List<(ProcessKey Key, IReadOnlyList<FocusJournalEntry> Journal)> LowSets { get; } = [];

    private IFocusJournalStore? watched;

    /// <summary>From now on, <see cref="LowSets"/> records the saved journal at each set to the low priority.</summary>
    public void WatchJournal(IFocusJournalStore journal) => watched = journal;

    public Dictionary<ProcessKey, int> Reads { get; } = [];

    public void Add(ProcessMemory p, int priority) => priorities[p.Key] = priority;

    public void Add(ProcessKey key, int priority) => priorities[key] = priority;

    public void AddIfMissing(ProcessKey key, int priority) => priorities.TryAdd(key, priority);

    public int Priority(ProcessMemory p) => priorities[p.Key];

    public bool TryGetMemoryPriority(ProcessKey key, out int priority)
    {
        Reads[key] = Reads.GetValueOrDefault(key) + 1;
        priority = 0;
        return CanOpen(key) && priorities.TryGetValue(key, out priority);
    }

    public bool TrySetMemoryPriority(ProcessKey key, int priority)
    {
        if (!CanOpen(key))
        {
            return false;
        }

        Sets.Add((key, priority));
        if (watched is not null && priority == FocusMode.LowPriority)
        {
            LowSets.Add((key, watched.Load()));
        }

        priorities[key] = priority;
        return true;
    }

    public bool TryTrimWorkingSet(ProcessKey key)
    {
        if (!CanOpen(key))
        {
            return false;
        }

        Trims.Add(key);
        return true;
    }

    private bool CanOpen(ProcessKey key) => priorities.ContainsKey(key) && !Refused.Contains(key);
}

/// <summary>A journal kept in memory.</summary>
internal sealed class MemoryJournalStore : IFocusJournalStore
{
    public IReadOnlyList<FocusJournalEntry>? Entries { get; private set; }

    public int Saves { get; private set; }

    public bool Exists => Entries is not null;

    public IReadOnlyList<FocusJournalEntry> Load() => Entries ?? [];

    public void Save(IReadOnlyList<FocusJournalEntry> entries)
    {
        Entries = [.. entries];
        Saves++;
    }

    public void Delete() => Entries = null;
}
