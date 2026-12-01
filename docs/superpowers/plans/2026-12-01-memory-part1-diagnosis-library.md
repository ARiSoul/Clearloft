# Memory, part 1: diagnosis library — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A new class library, `Clearloft.Memory`, that reads system and per-process memory, groups processes into apps, keeps a 24-hour history, and flags leak suspects and system warnings. No UI, no agent yet.

**Architecture:** Pure logic (grouping, history, leak detection, warnings, the monitor that ties them) works on records and talks to the system only through `IMemoryReader` and `TimeProvider`, so it is tested with fakes. One Windows implementation, `WindowsMemoryReader`, uses Toolhelp, `GetProcessMemoryInfo`, `GetPerformanceInfo` and PDH. Parts 2–6 of the spec (agent, view, focus mode, startup apps, installer) are separate plans that consume this library.

**Tech Stack:** .NET 11 (`net11.0-windows`), C# latest, `LibraryImport` P/Invoke, AOT-compatible, xUnit v3 on Microsoft Testing Platform.

**Spec:** `docs/superpowers/specs/2026-12-01-memory-design.md` (sections "What the agent measures", "Leak detection").

## Global Constraints

- Target `net11.0-windows`, `IsAotCompatible` true, `AllowUnsafeBlocks` true, same as `Clearloft.Scanning`.
- `TreatWarningsAsErrors` (from `Directory.Build.props`); nullable enabled.
- No new NuGet packages. Use `System.TimeProvider` for time; tests use a small hand-written fake.
- No reflection-based JSON or other AOT-unsafe APIs: the agent (part 2) compiles this with NativeAOT.
- Do not use `System.Diagnostics.Process` in the reader: it allocates heavily, and the agent must stay ≤ 15 MB private bytes idle.
- History: one sample per minute, 24 hours (1440 samples) per app, for the top 50 apps by private bytes plus any app already flagged.
- Leak thresholds (named constants, spec examples): window ≥ 2 h, growth ≥ 500 MB **and** ≥ 50 %, R² ≥ 0.8.
- Driver leak: non-paged pool ≥ 1 GB, or a steady non-paged growth ≥ 200 MB and ≥ 50 % over ≥ 2 h.
- Commit near the limit: commit charge ≥ 90 % of the commit limit.
- Code comments and identifiers in English; follow the style of `Clearloft.Cleanup` (records, `sealed`, XML doc summaries).

## Review Focus

1. **An app restarts** (its memory drops sharply, then grows again): the older growth must not count. Expect detection to look only at samples after the last drop of ≥ 50 %. Test in Task 3.
2. **The clock goes backwards or jumps** (sleep/resume, time zone or manual change): a sample older than the last recorded one is ignored; a gap after sleep does not break the trend. Test in Task 2.
3. **A flagged app falls out of the top 50**: its history is kept while it is a suspect. Test in Task 2.
4. **Processes that cannot be read** (protected, elevated, other users, exited between listing and opening): skipped, counted in `UnreadableProcesses` (exited ones are not counted), never an exception. Test in Task 5 (fake) and covered by the real reader test.
5. **The Memory view polls every 2 s**: history must still record at most one sample per minute. Test in Task 4.

---

### Task 1: Project, model, and app grouping

**Files:**
- Create: `src/Clearloft.Memory/Clearloft.Memory.csproj`
- Create: `src/Clearloft.Memory/MemoryModel.cs`
- Create: `src/Clearloft.Memory/IMemoryReader.cs`
- Create: `src/Clearloft.Memory/AppGrouper.cs`
- Modify: `Clearloft.slnx` (add the project under `/src/`)
- Modify: `tests/Clearloft.Tests/Clearloft.Tests.csproj` (add the project reference)
- Test: `tests/Clearloft.Tests/MemoryTests.cs` (class `AppGrouperTests`)

**Interfaces:**
- Produces (namespace `Clearloft.Memory`):
  - `public sealed record SystemMemory(long TotalPhysicalBytes, long AvailablePhysicalBytes, long CommitChargeBytes, long CommitLimitBytes, long KernelPagedBytes, long KernelNonPagedBytes, long? StandbyBytes, long? ModifiedBytes, long? FreeBytes, long? CompressedBytes, double? HardFaultsPerSecond)`
  - `public sealed record ProcessMemory(int Id, int ParentId, string Name, string? ExecutablePath, int SessionId, long PrivateBytes, long WorkingSetBytes, TimeSpan CpuTime, bool HasVisibleWindow)`
  - `public sealed record ProcessReadResult(IReadOnlyList<ProcessMemory> Processes, int UnreadableProcesses)`
  - `public sealed record AppGroup(string Id, string DisplayName, string? ExecutablePath, IReadOnlyList<ProcessMemory> Processes)` with computed `long PrivateBytes` and `long WorkingSetBytes` (sums).
  - `public interface IMemoryReader { SystemMemory ReadSystem(); ProcessReadResult ReadProcesses(); }`
  - `public static class AppGrouper { public static IReadOnlyList<AppGroup> Group(IEnumerable<ProcessMemory> processes); }`

- [ ] **Step 1: Create the project** — copy the shape of `src/Clearloft.Scanning/Clearloft.Scanning.csproj` (TFM, `AllowUnsafeBlocks`, `IsAotCompatible`, `InternalsVisibleTo Clearloft.Tests`), no project references. Add it to `Clearloft.slnx` and to the test project.

- [ ] **Step 2: Write the failing tests** in `MemoryTests.cs`, class `AppGrouperTests`:

```csharp
[Fact]
public void Groups_processes_by_executable_path_ignoring_case()
{
    var groups = AppGrouper.Group(
    [
        P(1, "chrome.exe", @"C:\Apps\Chrome\chrome.exe", privateBytes: 300),
        P(2, "chrome.exe", @"c:\apps\chrome\CHROME.EXE", privateBytes: 200),
        P(3, "Teams.exe", @"C:\Apps\Teams\Teams.exe", privateBytes: 400),
    ]);

    Assert.Equal(2, groups.Count);
    Assert.Equal("chrome", groups[0].DisplayName);       // largest first: 500 > 400
    Assert.Equal(500, groups[0].PrivateBytes);
    Assert.Equal(2, groups[0].Processes.Count);
    Assert.Equal(@"c:\apps\chrome\chrome.exe", groups[0].Id);
}

[Fact]
public void Processes_without_a_path_are_grouped_by_name()
{
    var groups = AppGrouper.Group([P(1, "svchost.exe", null, 10), P(2, "svchost.exe", null, 20)]);

    AppGroup group = Assert.Single(groups);
    Assert.Equal("name:svchost.exe", group.Id);
    Assert.Equal("svchost", group.DisplayName);
}
```

`P(...)` is a private helper in the test class that builds a `ProcessMemory` with defaults for the other fields.

- [ ] **Step 3: Run to verify they fail**
Run: `dotnet test --project tests/Clearloft.Tests/Clearloft.Tests.csproj --filter-class Clearloft.Tests.AppGrouperTests`
Expected: build error (types missing).

- [ ] **Step 4: Implement the model, `IMemoryReader` and `AppGrouper.Group`**
Id: `ExecutablePath.ToLowerInvariant()`, or `"name:" + Name.ToLowerInvariant()`. DisplayName: file name without extension (from the path, else from `Name`). Order: `PrivateBytes` descending, then `Id` ordinal.

- [ ] **Step 5: Run to verify they pass** — same command, Expected: 2 passed.

- [ ] **Step 6: Commit** — `git add src/Clearloft.Memory tests/Clearloft.Tests Clearloft.slnx` then `git commit -m "Add the Clearloft.Memory library with the memory model and app grouping"`.

---

### Task 2: Memory history

**Files:**
- Create: `src/Clearloft.Memory/MemoryHistory.cs`
- Test: `tests/Clearloft.Tests/MemoryTests.cs` (class `MemoryHistoryTests`)

**Interfaces:**
- Consumes: `AppGroup` (Task 1).
- Produces:
  - `public readonly record struct MemorySample(DateTime AtUtc, long Bytes)`
  - `public sealed class MemoryHistory`
    - `public const int Capacity = 1440;` `public const int TrackedApps = 50;`
    - `public void Record(DateTime atUtc, IReadOnlyList<AppGroup> apps, long kernelNonPagedBytes, IReadOnlySet<string> keep)`
    - `public IReadOnlyList<MemorySample> Series(string appId)` (oldest first; empty if unknown)
    - `public IReadOnlyList<MemorySample> NonPagedPool { get; }`
    - `public IReadOnlyCollection<string> TrackedIds { get; }`

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Keeps_at_most_1440_samples_per_app()        // record 1500 times → Series(id).Count == 1440, first sample is the 61st
[Fact] public void Tracks_only_the_top_50_apps()                // 60 apps → TrackedIds.Count == 50, the 10 smallest absent
[Fact] public void Keeps_an_app_outside_the_top_50_when_asked() // 60 apps, keep = { smallest id } → TrackedIds.Count == 51, contains it
[Fact] public void Forgets_an_app_that_leaves_the_top_50()      // in top 50 at t0, not at t1 and not kept → Series(id) is empty
[Fact] public void Ignores_a_sample_older_than_the_last_one()   // Record(t0+2min), then Record(t0+1min) → Series has 1 sample, at t0+2min
[Fact] public void Records_the_non_paged_pool()                 // two records → NonPagedPool has 2 samples with the given bytes
```

Write the bodies with the values in the comments.

- [ ] **Step 2: Run to verify they fail** — `dotnet test --project tests/Clearloft.Tests/Clearloft.Tests.csproj --filter-class Clearloft.Tests.MemoryHistoryTests`, Expected: build error.

- [ ] **Step 3: Implement `MemoryHistory`** — one fixed-size ring buffer (`MemorySample[1440]` plus start and count) per tracked id in a `Dictionary<string, Ring>`; tracked set per `Record` = top `TrackedApps` by `PrivateBytes` ∪ (`keep` ∩ apps present). Ids not in the set are removed.

- [ ] **Step 4: Run to verify they pass** — Expected: 6 passed.

- [ ] **Step 5: Commit** — `git commit -m "Add a 24-hour memory history per app"`.

---

### Task 3: Leak detection and system warnings

**Files:**
- Create: `src/Clearloft.Memory/LeakDetector.cs`
- Create: `src/Clearloft.Memory/MemoryWarnings.cs`
- Test: `tests/Clearloft.Tests/MemoryTests.cs` (classes `LeakDetectorTests`, `MemoryWarningsTests`)

**Interfaces:**
- Consumes: `MemorySample`, `SystemMemory`.
- Produces:
  - `public sealed record LeakThresholds(TimeSpan MinWindow, long MinGrowthBytes, double MinGrowthRatio, double MinRSquared)` with `public static LeakThresholds Apps { get; }` = (2 h, 500 MB, 0.5, 0.8) and `public static LeakThresholds NonPagedPool { get; }` = (2 h, 200 MB, 0.5, 0.8).
  - `public sealed record LeakTrend(DateTime SinceUtc, long GrowthBytes, double BytesPerHour)`
  - `public static class LeakDetector { public static LeakTrend? Analyze(IReadOnlyList<MemorySample> series, LeakThresholds thresholds); }`
  - `public sealed record LeakSuspect(string AppId, string DisplayName, LeakTrend Trend)`
  - `public enum MemoryWarningKind { DriverLeak, CommitNearLimit }`
  - `public sealed record MemoryWarning(MemoryWarningKind Kind, long Bytes)` (Bytes: non-paged pool size, or commit charge)
  - `public static class MemoryWarnings { public const long NonPagedPoolLimitBytes = 1L << 30; public const double CommitWarningRatio = 0.9; public static IReadOnlyList<MemoryWarning> Evaluate(SystemMemory system, IReadOnlyList<MemorySample> nonPagedPool); }`

- [ ] **Step 1: Write the failing tests** — build series with a helper `Series(TimeSpan step, params long[] bytes)` starting at a fixed UTC time.

```csharp
// LeakDetectorTests (thresholds: LeakThresholds.Apps; one sample per minute)
[Fact] public void Flags_steady_growth()          // 1 GB → 2 GB linearly over 3 h → not null, GrowthBytes ≈ 1 GB (±5 %), SinceUtc == first sample
[Fact] public void Ignores_a_stable_app()         // 1 GB ± 20 MB noise over 6 h → null
[Fact] public void Ignores_a_sawtooth()           // 1 GB rising to 1.4 GB and back, every 20 min, over 6 h → null
[Fact] public void Ignores_a_short_window()       // 1 GB → 2 GB over 90 min → null
[Fact] public void Ignores_small_absolute_growth() // 200 MB → 400 MB over 3 h (100 % but < 500 MB) → null
[Fact] public void Ignores_small_relative_growth() // 4 GB → 4.6 GB over 3 h (600 MB but 15 %) → null
[Fact] public void Starts_again_after_a_restart()  // 1 → 3 GB over 4 h, drop to 0.5 GB, then 0.5 → 0.7 GB over 1 h → null
[Fact] public void Survives_a_gap_after_sleep()    // 1 → 1.5 GB over 90 min, 8 h gap, 1.5 → 2.1 GB over 90 min → not null

// MemoryWarningsTests
[Fact] public void Warns_when_commit_is_near_the_limit()   // charge 22 of 24 GB → contains CommitNearLimit with Bytes 22 GB; 20 of 24 GB → none
[Fact] public void Warns_when_the_non_paged_pool_is_large() // non-paged 1.2 GB, empty series → contains DriverLeak with Bytes 1.2 GB
[Fact] public void Warns_when_the_non_paged_pool_keeps_growing() // 300 → 600 MB over 3 h → DriverLeak
```

- [ ] **Step 2: Run to verify they fail** — `--filter-class Clearloft.Tests.LeakDetectorTests` and `--filter-class Clearloft.Tests.MemoryWarningsTests`, Expected: build error.

- [ ] **Step 3: Implement `LeakDetector.Analyze`**

```text
1. Start the window after the last sample that is < 50 % of the sample before it (a restart).
2. Active time: x of each sample = hours since first.At, but every gap longer than
   MaxGap = 5 minutes counts as 1 minute (sleep or a stopped agent does not stretch the trend).
3. If the active span (x of the last sample) < MinWindow → null.
4. Least-squares fit bytes over active hours (x as above, y = bytes).
5. If slope <= 0 or R² < MinRSquared → null.
6. start = fit(0), end = fit(active span). growth = end - start.
7. If growth < MinGrowthBytes or start <= 0 or growth / start < MinGrowthRatio → null.
8. Return new LeakTrend(first.At, (long)growth, slope).   // BytesPerHour is per active hour
```

Use `double` sums; R² = 1 − SSres/SStot, with SStot == 0 → null.

- [ ] **Step 4: Implement `MemoryWarnings.Evaluate`** — `CommitNearLimit` when `CommitChargeBytes >= CommitWarningRatio * CommitLimitBytes`; `DriverLeak` when `KernelNonPagedBytes >= NonPagedPoolLimitBytes` or `LeakDetector.Analyze(nonPagedPool, LeakThresholds.NonPagedPool)` is not null (one `DriverLeak` at most).

- [ ] **Step 5: Run to verify they pass** — Expected: 11 passed.

- [ ] **Step 6: Commit** — `git commit -m "Detect memory leaks and system memory warnings"`.

---

### Task 4: Memory monitor

**Files:**
- Create: `src/Clearloft.Memory/MemoryMonitor.cs`
- Create: `tests/Clearloft.Tests/FakeMemoryReader.cs` (also holds `FakeTimeProvider : TimeProvider` with a settable `UtcNow`, overriding `GetUtcNow()`)
- Test: `tests/Clearloft.Tests/MemoryTests.cs` (class `MemoryMonitorTests`)

**Interfaces:**
- Consumes: `IMemoryReader`, `AppGrouper`, `MemoryHistory`, `LeakDetector`, `MemoryWarnings`.
- Produces:
  - `public sealed record MemorySnapshot(DateTime AtUtc, SystemMemory System, IReadOnlyList<AppGroup> Apps, int UnreadableProcesses, IReadOnlyList<LeakSuspect> Suspects, IReadOnlyList<MemoryWarning> Warnings)`
  - `public sealed class MemoryMonitor(IMemoryReader reader, TimeProvider time)`
    - `public static readonly TimeSpan HistoryInterval = TimeSpan.FromMinutes(1);`
    - `public MemorySnapshot Sample()`
    - `public MemoryHistory History { get; }`

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Records_history_at_most_once_a_minute()   // Sample() every 2 s for 3 min → History.Series(id).Count == 3
[Fact] public void Reports_a_leaking_app_as_a_suspect()      // fake app grows 1 → 2 GB, Sample() each minute for 3 h → last snapshot Suspects has that AppId and DisplayName
[Fact] public void Keeps_a_suspect_tracked_outside_the_top_50() // the leaking app is in the top 50 for 2.5 h and becomes a suspect; then 60 larger apps appear → still in Suspects at 3 h, with History.Series(id).Count == 180
[Fact] public void Passes_on_unreadable_processes_and_warnings() // fake reader: Unreadable = 7, commit 23 of 24 GB → snapshot.UnreadableProcesses == 7, Warnings contains CommitNearLimit
```

`FakeMemoryReader` returns whatever `SystemMemory` and `ProcessReadResult` the test sets (settable properties, or a `Func<DateTime, ...>` driven by the fake time).

- [ ] **Step 2: Run to verify they fail** — `--filter-class Clearloft.Tests.MemoryMonitorTests`, Expected: build error.

- [ ] **Step 3: Implement `MemoryMonitor.Sample`** — read, group, and when `now - lastRecorded >= HistoryInterval` (or nothing recorded yet) call `History.Record(now, apps, system.KernelNonPagedBytes, keep: current suspect ids)` and recompute suspects (`LeakDetector.Analyze(History.Series(id), LeakThresholds.Apps)` for each tracked id) and warnings. Between records, reuse the last suspects and warnings, with warnings re-evaluated for the commit check on every sample.

- [ ] **Step 4: Run to verify they pass** — Expected: 4 passed.

- [ ] **Step 5: Commit** — `git commit -m "Add the memory monitor"`.

---

### Task 5: Windows memory reader

**Files:**
- Create: `src/Clearloft.Memory/Windows/NativeMethods.cs`
- Create: `src/Clearloft.Memory/Windows/PdhCounters.cs`
- Create: `src/Clearloft.Memory/Windows/WindowsMemoryReader.cs`
- Test: `tests/Clearloft.Tests/WindowsMemoryReaderTests.cs`

**Interfaces:**
- Consumes: `IMemoryReader`, model records (Task 1).
- Produces: `public sealed class WindowsMemoryReader : IMemoryReader, IDisposable` (namespace `Clearloft.Memory.Windows`).

- [ ] **Step 1: Write the failing tests** (they read the real machine)

```csharp
[Fact]
public void Reads_sane_system_numbers()
{
    using var reader = new WindowsMemoryReader();
    SystemMemory system = reader.ReadSystem();

    Assert.True(system.TotalPhysicalBytes > 0);
    Assert.InRange(system.AvailablePhysicalBytes, 0, system.TotalPhysicalBytes);
    Assert.InRange(system.CommitChargeBytes, 1, system.CommitLimitBytes);
    Assert.True(system.KernelNonPagedBytes > 0);
    Assert.Null(system.HardFaultsPerSecond);               // a rate needs two reads
    Assert.NotNull(reader.ReadSystem().HardFaultsPerSecond);
}

[Fact]
public void Reads_this_test_process()
{
    using var reader = new WindowsMemoryReader();
    ProcessReadResult result = reader.ReadProcesses();

    ProcessMemory self = Assert.Single(result.Processes, p => p.Id == Environment.ProcessId);
    Assert.True(self.PrivateBytes > 0);
    Assert.True(self.WorkingSetBytes > 0);
    Assert.Equal(Environment.ProcessPath, self.ExecutablePath, ignoreCase: true);
    Assert.True(self.CpuTime > TimeSpan.Zero);
    Assert.True(result.Processes.Count > 10);
}
```

- [ ] **Step 2: Run to verify they fail** — `--filter-class Clearloft.Tests.WindowsMemoryReaderTests`, Expected: build error.

- [ ] **Step 3: Implement `ReadSystem`**
  - `GlobalMemoryStatusEx` → total and available physical.
  - `GetPerformanceInfo` → `CommitTotal`, `CommitLimit`, `KernelPaged`, `KernelNonpaged` (pages × `PageSize`).
  - `PdhCounters`: one PDH query opened in the constructor with `PdhAddEnglishCounterW` (English paths work on every Windows language): `\Memory\Standby Cache Core Bytes`, `\Memory\Standby Cache Normal Priority Bytes`, `\Memory\Standby Cache Reserve Bytes` (summed into `StandbyBytes`), `\Memory\Modified Page List Bytes`, `\Memory\Free & Zero Page List Bytes`, `\Memory\Pages Input/sec` (`HardFaultsPerSecond`, null on the first read). A counter that fails to add or read gives null; it never throws.
  - `CompressedBytes`: the working set of the process named `Memory Compression` from the last `ReadProcesses`, else null.

- [ ] **Step 4: Implement `ReadProcesses`**
  - `CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS)` → id, parent id, exe name.
  - `EnumWindows` once → set of process ids with a visible, unowned top-level window (`IsWindowVisible`, `GetWindow(GW_OWNER) == 0`, `GetWindowThreadProcessId`).
  - Per process: `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)`; `GetProcessMemoryInfo` with `PROCESS_MEMORY_COUNTERS_EX` (`PrivateUsage`, `WorkingSetSize`); `QueryFullProcessImageNameW`; `ProcessIdToSessionId`; `GetProcessTimes` (kernel + user).
  - `OpenProcess` or memory info failing with access denied → `UnreadableProcesses++`. Failing because the process exited (`ERROR_INVALID_PARAMETER`) → skipped, not counted. Ids 0 (Idle) and 4 (System) are skipped.
  - Reuse buffers across calls (one `char[]` for paths); no LINQ in the per-process loop.

- [ ] **Step 5: Run to verify they pass** — Expected: 2 passed. Then run the whole suite: `dotnet test --solution Clearloft.slnx`, Expected: all pass (142 existing + new).

- [ ] **Step 6: Check AOT** — `dotnet build src/Clearloft.Memory/Clearloft.Memory.csproj -c Release`, Expected: 0 warnings (the AOT and trim analyzers run because of `IsAotCompatible`, and warnings are errors).

- [ ] **Step 7: Commit** — `git commit -m "Read system and process memory on Windows"`.

---

### Task 6: Pull request

- [ ] **Step 1:** Add a line under `## [Unreleased]` → `### Added` in `CHANGELOG.md`: "Memory diagnosis library (`Clearloft.Memory`): system and per-app memory, a 24-hour history and leak detection. Not visible in the app yet." Commit.
- [ ] **Step 2:** Push the branch and open a PR to `main`; wait for CI. Merge only when the user says so; then delete the branch.

---

## Outcome and items carried to part 2

Built as planned, with these changes from the final review (all in this branch):
- Process enumeration uses `NtQuerySystemInformation(SystemProcessInformation)`, so a non-elevated caller sees every process (services and Memory Compression included); `OpenProcess` is used only for the image path.
- Leak detection judges trailing 2, 4, 8 and 24 h windows and returns the longest that qualifies.
- The history gate has 1 s slack; a clock moved back by more than a minute restarts the history; an empty read never wipes it.
- The non-paged trend is computed once a minute, not on every sample.

For part 2 (the agent) to pick up:
- Cache image paths per (process id, create time): today about 170 `OpenProcess` calls fail on every read at normal level.
- Measure private bytes after a 24 h soak (60 s samples plus 2 s polling) against the 15 MB budget.
- "Driver leak while no process explains it" and the per-process memory priority are not in the library yet (focus mode needs the priority).
- `MemoryWarnings.Evaluate(system, null)` is ambiguous between the two overloads.
