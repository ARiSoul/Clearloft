# Memory, part 4: focus mode and restarting a leaking app — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A reversible **focus mode** (lower the memory priority of background apps, trim the idle ones, follow the foreground app, undo on turn-off, exit, crash and uninstall) with a before/after measure, and a **Restart** button for an app in the Memory view (polite close, then an **End and restart** offer with a warning). Both run in the tray agent; the window only asks.

**Architecture:** The decisions live in `Clearloft.Memory` as pure classes behind small system interfaces (`IProcessController`, `IAppControl`, `IFocusJournalStore`), tested with fakes. The agent owns one `FocusMode` and one `AppRestarter`, drives them from its window thread (sample timer, a foreground WinEvent hook, a 500 ms action timer) and publishes their state inside the `MemoryView` that the window already polls every 2 s. Pipe requests for actions only queue work for the window thread and return at once.

**Tech Stack:** .NET 11, NativeAOT agent (`[GeneratedComInterface]` for COM), WinUI 3 (Windows App SDK 2.7), CommunityToolkit.Mvvm, `System.Text.Json` source generation, xUnit v3.

**Spec:** `docs/superpowers/specs/2026-12-01-memory-design.md` ("Focus mode", "Restarting a leaking app", "The agent", "Talking to the agent", "The window", "Success measures"). Part 3 outcome and carried items: last section of `docs/superpowers/plans/2026-12-01-memory-part3-view.md`.

## Scope (decided in this plan)

- **In:** focus mode (agent logic, crash journal, foreground tracking, tray item, view switch, before/after measure); Restart and End-and-restart for an app group; the protocol for both.
- **Out, part 5:** startup apps. **Out, later:** a UI for the focus exclusion list (the list is in `agent.json`, edited by hand).
- Focus mode is **off** at every agent start. A journal found at start is undone and deleted; focus mode does not turn itself back on. *(Ruling: an unexpected state after a crash is worse than one more click.)*
- "End" exists only as **End and restart**, offered after a polite close fails. *(Ruling: the spec's flow is restart-first; a bare "End" with no restart is not asked for.)*
- The protocol stays at `Version = 1`: no release has shipped an agent yet. *(Ruling, as in part 3.)*

## Global Constraints

- The agent is never elevated, and every system change happens in the agent. The window never changes a process itself.
- Pipe requests name only ids the agent knows (app group ids from its last snapshot). The agent never starts a path or a command line received from the pipe.
- Agent memory: private bytes ≤ 20 MB in both modes (60 s after 30 min, 2 s after 10 min), also with focus mode on (Task 7 measures).
- Agent rules from parts 2–3 stay: NativeAOT with 0 publish warnings; `AgentState.Handle` never blocks and reads only published immutable state (or enqueues); all agent state on the window thread.
- Focus mode values (named constants in `FocusMode`): set `MEMORY_PRIORITY_LOW` (**2**); idle = CPU time grew by **< 1 s** over the last **5 minutes**; idleness is checked at most **once a minute**; a trimmed process is trimmed again only after it was active (CPU grew ≥ 1 s in a check) and became idle again.
- Before/after measure: **10 s** of `\Memory\Pages Input/sec` before the change, then **60 s** after it.
- Restart: the polite close waits **10 s** (checked every **500 ms**).
- Exclusions (never changed, never restarted): processes of another session; processes whose path is under `%SystemRoot%`; processes with no readable path; the image names `explorer.exe, dwm.exe, sihost.exe, ctfmon.exe, textinputhost.exe, searchhost.exe, startmenuexperiencehost.exe, shellexperiencehost.exe, runtimebroker.exe, audiodg.exe, fontdrvhost.exe, taskhostw.exe, clearloft.exe, clearloft.agent.exe` (ignoring case); and the names in `agent.json` `focusExclusions`.
- `focus.json` lives in `%LOCALAPPDATA%\Clearloft`, written atomically (temp file, then `File.Move(…, overwrite: true)`).
- Strings exactly as in the Task 6 table, in en, es and pt (pt-PT with "tu", as the existing strings).
- Machine safety for every task: focus mode and restarts on the real machine only through the diagnostic scope (Task 4) or on processes the task started itself; never end processes by image name (only PIDs you started); never restart or close an app the user has open; never run Setup.exe or an uninstaller; never stop explorer.exe; never change the user's `settings.json`; restore `agent.json` and the HKCU Run value `Clearloft` to the state you found.

## Review Focus

1. **The agent dies or the PC loses power while focus mode is on:** the next agent start restores the recorded priorities of processes that still run (same PID and create time) and deletes `focus.json`. A PID reused by another process is left alone. Tests in Task 3 (journal) and Task 4 (start-up restore order).
2. **A process the agent cannot open** (elevated, protected): focus mode skips it, counts it as not changed and names its app; restart reports "could not restart". Tests in Tasks 3 and 5.
3. **The user switches apps quickly** (Alt+Tab several times in a second): each switch restores the app switched to and lowers the one switched away from, never trims at once, and the original priority is recorded only once. Test in Task 3.
4. **The app asks to save and the user takes longer than 10 s, or the app has no window:** the view says it did not close and offers End and restart; nothing is ended without that click and its confirmation. Tests in Task 5.
5. **Focus mode is on when the user picks Exit, the window updates the app, or the app is uninstalled:** every path goes through the agent's shutdown, which restores before it exits. Test in Task 4 (shutdown restores; the update and uninstall paths already send `exit`).

---

### Task 1: Protocol for focus mode and app actions

**Files:**
- Modify: `src/Clearloft.Agent.Contracts/AgentProtocol.cs`, `src/Clearloft.Agent.Contracts/MemorySnapshotContract.cs`, `src/Clearloft.Agent.Contracts/AgentClient.cs`
- Test: `tests/Clearloft.Tests/AgentProtocolTests.cs`, `tests/Clearloft.Tests/MemorySnapshotContractTests.cs`

**Interfaces:**
- Produces:
  - `AgentCommands.SetFocus = "setFocus"`, `AgentCommands.RestartApp = "restartApp"`, `AgentCommands.EndAndRestartApp = "endAndRestartApp"`.
  - `AgentRequest(string Command, int ProtocolVersion = AgentProtocol.Version, string? AppId = null, bool? Enable = null)`.
  - `public enum FocusPhase { Off, MeasuringBefore, On }`
  - `public sealed record FocusEffect(long BeforeAvailableBytes, long BeforeCommitBytes, double? BeforeHardFaultsPerSecond, long? AfterAvailableBytes, long? AfterCommitBytes, double? AfterHardFaultsPerSecond);` — the `After…` values are null until the 60 s after the change have passed.
  - `public sealed record FocusStatus(FocusPhase Phase, int Changed, int NotChanged, IReadOnlyList<string> NotChangedApps, FocusEffect? Effect);` — `NotChangedApps`: distinct display names, at most 20.
  - `public enum AppActionPhase { Closing, Restarted, NotClosed, Ending, Failed, StartFailed }`
  - `public sealed record AppActionStatus(string AppId, string AppName, AppActionPhase Phase, int? StartedProcessId);`
  - `MemoryView` gains, as last optional parameters, `FocusStatus? Focus = null, AppActionStatus? Action = null`.
  - `AgentResponse` gains a last optional parameter `FocusStatus? Focus = null`.
  - `AgentClient.SendAsync(AgentRequest request, CancellationToken ct = default)`; the existing `SendAsync(string command, …)` calls it.
  - The JSON context registers the new records and both enums as camelCase strings (`CamelCaseEnumConverter<FocusPhase>`, `CamelCaseEnumConverter<AppActionPhase>`).

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task A_request_with_an_app_id_round_trips()          // AgentRequest("restartApp", AppId: "c:\\x\\é.exe") → same after framing
[Fact] public async Task A_view_with_focus_and_action_round_trips()      // MemoryView with FocusStatus(On, 12, 2, ["Steam"], effect with After… null) and AppActionStatus(NotClosed) → equal fields after framing
[Fact] public void Focus_and_action_phases_are_written_as_camel_case()   // JSON contains "\"measuringBefore\"" and "\"notClosed\""
[Fact] public async Task An_old_view_without_focus_reads_as_null()       // JSON of a part-3 MemoryView (no focus/action) → Focus null, Action null
```

- [ ] **Step 2: Run to verify they fail** — `dotnet test --project tests/Clearloft.Tests/Clearloft.Tests.csproj --filter-class Clearloft.Tests.AgentProtocolTests` (and `MemorySnapshotContractTests`).
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass**, then the full suite and the agent AOT publish (0 warnings).
- [ ] **Step 5: Commit** — `Add focus mode and app actions to the agent protocol`.

---

### Task 2: Process identity and the Windows process controller

**Files:**
- Modify: `src/Clearloft.Memory/MemoryModel.cs`, `src/Clearloft.Memory/Windows/WindowsMemoryReader.cs`, `src/Clearloft.Memory/Windows/NativeMethods.cs`
- Create: `src/Clearloft.Memory/ProcessControl.cs`, `src/Clearloft.Memory/Windows/WindowsProcessController.cs`
- Test: `tests/Clearloft.Tests/WindowsProcessControllerTests.cs`, `tests/Clearloft.Tests/WindowsMemoryReaderTests.cs`

**Interfaces:**
- Produces:
  - `ProcessMemory` gains a last optional parameter `long CreateTime = 0` (the NT create time, filled by the Windows reader).
  - `public readonly record struct ProcessKey(int Id, long CreateTime);` and `ProcessMemory.Key` (`=> new(Id, CreateTime)`).
  - `public interface IProcessController { bool TryGetMemoryPriority(ProcessKey key, out int priority); bool TrySetMemoryPriority(ProcessKey key, int priority); bool TryTrimWorkingSet(ProcessKey key); }` — each returns false when the process cannot be opened, has exited, or its create time differs (a reused PID).
  - `public sealed class WindowsProcessController : IProcessController` — `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_INFORMATION | PROCESS_SET_QUOTA)`, create time checked with `GetProcessTimes` (FILETIME equals the NT create time), `GetProcessInformation` / `SetProcessInformation(ProcessMemoryPriority, MEMORY_PRIORITY_INFORMATION)`, trim with `SetProcessWorkingSetSizeEx(h, -1, -1, 0)`. Get needs only the query right: open with the smallest rights each call needs.

- [ ] **Step 1: Write the failing tests** (only on the test's own process and on a child it starts)

```csharp
[Fact] public void The_reader_fills_the_create_time()                    // own process in ReadProcesses → CreateTime != 0 and equals the GetProcessTimes value
[Fact] public void Reads_and_sets_the_memory_priority_of_a_child()       // start "ping -n 30 127.0.0.1" (CreateNoWindow) → get 5, set 2, get 2; kill that PID in finally
[Fact] public void A_wrong_create_time_is_refused()                       // child key with CreateTime + 1 → all three methods false
[Fact] public void An_exited_process_is_refused()                         // child killed and waited → false
[Fact] public void Trims_the_working_set_of_a_child()                     // TryTrimWorkingSet → true
```

- [ ] **Step 2–4:** fail, implement, pass, full suite, AOT publish 0 warnings.
- [ ] **Step 5: Commit** — `Read process create times and set memory priorities`.

---

### Task 3: Focus mode logic and its journal

**Files:**
- Create: `src/Clearloft.Memory/Focus/FocusMode.cs`, `src/Clearloft.Memory/Focus/FocusExclusions.cs`, `src/Clearloft.Memory/Focus/FocusJournal.cs`
- Test: `tests/Clearloft.Tests/FocusModeTests.cs`, `tests/Clearloft.Tests/FocusJournalTests.cs`

**Interfaces:**
- Consumes: Task 2 (`ProcessKey`, `IProcessController`), `AppGroup`, `AppGrouper`.
- Produces:
  - `public static class FocusExclusions { public static readonly IReadOnlySet<string> ImageNames; public static bool IsExcluded(ProcessMemory p, int currentSessionId, string windowsDirectory, IReadOnlySet<string> extraNames); }` — values from Global Constraints.
  - `public sealed record FocusJournalEntry(int Id, long CreateTime, int Priority);`
  - `public interface IFocusJournalStore { IReadOnlyList<FocusJournalEntry> Load(); void Save(IReadOnlyList<FocusJournalEntry> entries); void Delete(); bool Exists { get; } }` and `public sealed class FocusJournalFile(string folder) : IFocusJournalStore` (`focus.json`, source-generated JSON, atomic save; a broken file loads as empty).
  - `public sealed class FocusMode(IProcessController processes, IFocusJournalStore journal, TimeProvider time, FocusExclusionContext context)` where `public sealed record FocusExclusionContext(int SessionId, string WindowsDirectory, IReadOnlySet<string> ExtraNames, string? OnlyImageName = null);` (`OnlyImageName`: when set, every other image name counts as excluded; used by the Task 4 diagnostic scope)
    - `const int LowPriority = 2`, `static readonly TimeSpan IdleTime = 5 min`, `CheckInterval = 1 min`, `const double IdleCpuSeconds = 1.0`.
    - `bool IsOn { get; }`, `int Changed`, `int NotChanged`, `IReadOnlyList<string> NotChangedApps`.
    - `void Enable(IReadOnlyList<AppGroup> apps, int foregroundProcessId)` — active set = the foreground process's group plus its descendants (by `ParentId`); every other non-excluded process: record its priority (first time only), set `LowPriority`; failures count as not changed. Saves the journal once.
    - `void OnForeground(int processId, IReadOnlyList<AppGroup> apps)` — no-op when off. The new active set goes back to the recorded priorities; the old active set gets `LowPriority` (recording first if needed). No trims.
    - `void Tick(IReadOnlyList<AppGroup> apps)` — no-op when off or less than `CheckInterval` since the last check; per changed process outside the active set, tracks CPU time; trims a process idle for `IdleTime` once; forgets exited processes.
    - `void Disable()` — restores every recorded priority, deletes the journal, clears the state.
    - `static int RestoreJournal(IFocusJournalStore journal, IProcessController processes)` — for a journal found at start: restores entries whose key still matches, deletes the file, returns the number restored.

- [ ] **Step 1: Write the failing tests** (fake controller records calls; fake journal in memory; `FakeTimeProvider` from `FakeMemoryReader.cs`)

```csharp
[Fact] public void Enable_lowers_background_apps_and_keeps_the_active_app()     // groups A (foreground), B, C → B, C set 2; A untouched
[Fact] public void Children_of_the_active_app_stay_untouched()                    // child of A with another path → untouched
[Fact] public void Excluded_processes_are_never_changed()                         // explorer.exe, a path under C:\Windows, another session, extra name "game.exe" → untouched
[Fact] public void A_process_that_cannot_be_set_counts_as_not_changed()           // controller refuses B → NotChanged 1, NotChangedApps ["B"]
[Fact] public void Switching_restores_the_new_app_and_lowers_the_old_one()        // OnForeground(B) → B back to its recorded priority, A set 2, no trims
[Fact] public void The_original_priority_is_recorded_once()                       // A→B→A→B quickly → journal holds A's and B's first values only
[Fact] public void An_app_started_later_joins_when_it_loses_the_foreground()      // new D not touched by Tick; OnForeground(D) then OnForeground(A) → D set 2
[Fact] public void Idle_processes_are_trimmed_once_after_five_minutes()           // B CPU flat: trims at t+5 min, not at t+6 min; B CPU grows 2 s then flat 5 min → trimmed again
[Fact] public void Tick_checks_at_most_once_a_minute()                           // two Ticks 10 s apart → one round of reads
[Fact] public void Disable_restores_everything_and_deletes_the_journal()          // all recorded priorities set back; journal Exists false
[Fact] public void Restore_at_start_skips_a_reused_process_id()                   // FocusJournalTests: entry with other create time → not set; file deleted; returns count of matches
[Fact] public void A_broken_journal_file_loads_as_empty()                         // FocusJournalTests: "{" → Load() empty, no throw
[Fact] public void Save_replaces_the_file_atomically()                            // FocusJournalTests: no .tmp left, content round-trips
```

- [ ] **Step 2–4:** fail, implement, pass, full suite.
- [ ] **Step 5: Commit** — `Add focus mode and its crash journal`.

---

### Task 4: Focus mode in the agent, with the before/after measure

**Files:**
- Create: `src/Clearloft.Agent/FocusSession.cs`, `src/Clearloft.Memory/Windows/HardFaultMeter.cs`
- Modify: `src/Clearloft.Agent/AgentHost.cs`, `src/Clearloft.Agent/AgentState.cs`, `src/Clearloft.Agent/AgentSettings.cs`, `src/Clearloft.Agent/NativeMethods.cs`, `src/Clearloft.Agent.Contracts/MemoryViewBuilder.cs`
- Test: `tests/Clearloft.Tests/FocusSessionTests.cs`, `tests/Clearloft.Tests/AgentHostTests.cs`

**Interfaces:**
- Consumes: Tasks 1–3.
- Produces:
  - `AgentSettings.FocusExclusions` (`string[]?`, camelCase `focusExclusions`; missing = none).
  - `public sealed class HardFaultMeter : IDisposable` — its own PDH query with only `\Memory\Pages Input/sec` (English name); `Start()` collects once; `double? Stop()` collects again and returns the average rate since `Start`, then closes the query.
  - `internal interface IFocusMeter { void Start(); double? Stop(); }` (the agent wraps `HardFaultMeter`; tests fake it).
  - `internal sealed class FocusSession(FocusMode mode, IFocusMeter meter, TimeProvider time)`:
    - `void RequestOn(SystemMemory now)` — phase `MeasuringBefore`, starts the meter, keeps available/commit; `void RequestOff()` — disables at once, phase `Off`, effect cleared.
    - `void Tick(IReadOnlyList<AppGroup> apps, SystemMemory system, int foregroundProcessId)` — after **10 s** of `MeasuringBefore`: stops the meter (before rate), calls `mode.Enable(apps, foregroundProcessId)`, restarts the meter, phase `On`; **60 s** later: the after rate and `system`'s available/commit go into the effect; in `On` it calls `mode.Tick(apps)`.
    - `bool NeedsFastTicks` — true while `MeasuringBefore` or while the effect waits for its after values.
    - `FocusStatus Status { get; }` (a new immutable instance after each change).
  - `AgentState`: `MenuFocus = 7` (a check item after Notifications); `setFocus` with `Enable` enqueues the change for the window thread (a `ConcurrentQueue<AgentRequest>` plus an injected `Action workQueued` that posts `WM_APP + 4`) and returns `Ok` with the current `Focus` status; `setFocus` without `Enable` returns `Ok: false`.
  - Host:
    - At start, before the first sample: `FocusMode.RestoreJournal` (logs the count with `AgentCrashLog` only when > 0).
    - While `NeedsFastTicks`: a 1 s timer (`FocusTimerId = 6`) calls `FocusSession.Tick` with the last snapshot's apps and a fresh `ReadSystem()`, so the 10 s and 60 s hold in the 60 s mode too; it is killed when `NeedsFastTicks` turns false. Otherwise, while the phase is not `Off`, the sample timer calls `FocusSession.Tick` after each sample.
    - While the phase is not `Off`: a WinEvent hook (`SetWinEventHook(EVENT_SYSTEM_FOREGROUND, …, WINEVENT_OUTOFCONTEXT)`, an `[UnmanagedCallersOnly]` callback, `GetWindowThreadProcessId`) calls `mode.OnForeground` with the last snapshot's apps. The hook exists only while focus mode is on.
    - `Shutdown` disables focus mode before it stops the server (Exit, `exit` request, `WM_ENDSESSION`).
    - The published `MemoryView` and every response carry `FocusStatus`. In the 60 s mode the host publishes nothing new, so the `setFocus` response and the next snapshot request carry the status.
  - Diagnostic scope, for measurements only: when `CLEARLOFT_AGENT_FOCUS_SCOPE` holds an image name at start, focus mode changes only processes with that image name (documented next to `CLEARLOFT_AGENT_DIAG`).

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Turning_on_measures_ten_seconds_before_the_change()   // RequestOn; Tick at +9 s → MeasuringBefore, Enable not called; +10 s → On, Enable called
[Fact] public void The_effect_is_complete_a_minute_after_the_change()     // +10 s before rate 40; +70 s after rate 12 → Effect has both rates and both memory pairs
[Fact] public void Turning_off_while_measuring_changes_nothing()           // RequestOn then RequestOff at +5 s → Enable never called, phase Off
[Fact] public void A_set_focus_request_is_queued_and_answered_at_once()     // AgentHostTests: Handle(setFocus, Enable true) → Ok, workQueued called, queue holds it
[Fact] public void A_set_focus_request_without_a_value_is_refused()         // Ok false
[Fact] public void The_tray_menu_shows_focus_mode()                         // BuildMenu(..., focus: true) → item 7 checked, after Notifications
[Fact] public void Shutdown_turns_focus_mode_off()                          // FocusSession on, then the host's shutdown step → fake controller restored, journal deleted (extract the step into a testable method)
```

- [ ] **Step 2–4:** fail, implement, pass, full suite, AOT publish 0 warnings.
- [ ] **Step 5: Manual check** — publish to `artifacts/agent-test`; copy a small console program to `%TEMP%\ClearloftFocusProbe.exe` (for example `ping.exe`, run with `-n 600 127.0.0.1`) and start 3 of them (record the PIDs); start the agent with `CLEARLOFT_AGENT_FOCUS_SCOPE=ClearloftFocusProbe.exe`; send `setFocus` true; after 12 s confirm with `GetProcessInformation` that the probes are at priority 2 and `focus.json` exists; end the agent by its PID (a crash); start it again and confirm the probes are back at 5 and `focus.json` is gone; `exit`; end the probes by PID.
- [ ] **Step 6: Commit** — `Run focus mode in the agent and measure its effect`.

---

### Task 5: Restarting an app

**Files:**
- Create: `src/Clearloft.Memory/Restart/AppRestarter.cs`, `src/Clearloft.Memory/Restart/IAppControl.cs`, `src/Clearloft.Memory/Windows/WindowsAppControl.cs`, `src/Clearloft.Memory/Windows/ApplicationActivation.cs`
- Modify: `src/Clearloft.Agent/AgentHost.cs`, `src/Clearloft.Agent/AgentState.cs`
- Test: `tests/Clearloft.Tests/AppRestarterTests.cs`, `tests/Clearloft.Tests/AgentHostTests.cs`

**Interfaces:**
- Consumes: Task 1, Task 2 (`ProcessKey`), Task 3 (`FocusExclusions`).
- Produces:
  - `public interface IAppControl { int CloseWindows(ProcessKey key); bool IsRunning(ProcessKey key); bool End(ProcessKey key); string? PackagedAppId(ProcessKey key); int? StartDesktop(string path); int? StartPackaged(string appUserModelId); }` — `CloseWindows` posts `WM_CLOSE` to the visible, unowned top-level windows of that process and returns how many; `Start…` return the new PID or null.
  - `WindowsAppControl`: `EnumWindows` + `GetWindowThreadProcessId` + `IsWindowVisible` + `GetWindow(GW_OWNER)`; `PostMessage(WM_CLOSE)`; `OpenProcess(PROCESS_TERMINATE | PROCESS_QUERY_LIMITED_INFORMATION)` with the create-time check, `TerminateProcess(h, 1)`; `GetApplicationUserModelId`; `CreateProcessW` with the exe's folder as working directory and no arguments; `ApplicationActivation`: `IApplicationActivationManager` (CLSID `45BA127D-10A8-46EA-8AB7-56EA9078943C`, IID `2E941141-7F97-4756-BA1D-9DECDE894A3D`) through `[GeneratedComInterface]` and `CoCreateInstance`, `ActivateApplication(aumid, null, AO_NONE, out pid)`.
  - `public sealed class AppRestarter(IAppControl control, TimeProvider time, FocusExclusionContext context)`:
    - `static readonly TimeSpan CloseWait = 10 s`, `PollInterval = 500 ms`.
    - `AppActionStatus? Status { get; }`, `bool IsBusy { get; }`.
    - `bool Restart(AppGroup app)` — refuses (false) while busy or when any process of the group is excluded; captures the processes' keys, the packaged app id of the first process that has one, else the path; closes windows; phase `Closing`, or `NotClosed` at once when no window was found.
    - `void Tick()` — in `Closing` and `Ending`: when no captured process runs, start (packaged id first, else path) → `Restarted` with the PID, or `StartFailed`. After `CloseWait`: `Closing` → `NotClosed`; `Ending` → `Failed`.
    - `bool EndAndRestart(string appId)` — only when the status is `NotClosed` for that id: ends the captured processes that still run, phase `Ending`, `Failed` if one cannot be ended.
  - `AgentState`: `restartApp` and `endAndRestartApp` with `AppId` are queued like `setFocus`; a missing `AppId` returns `Ok: false`. The host looks the id up in its last snapshot's apps; an unknown id gives status `Failed`. While busy, a 500 ms timer (`ActionTimerId = 5`) calls `Tick` and republishes the view.

- [ ] **Step 1: Write the failing tests** (fake `IAppControl` with scripted exits)

```csharp
[Fact] public void A_polite_close_then_start_reports_restarted()          // CloseWindows 1; processes exit at +2 s → StartDesktop(path) called once → Restarted, PID set
[Fact] public void A_packaged_app_starts_through_its_app_id()               // PackagedAppId "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App" → StartPackaged, never StartDesktop
[Fact] public void An_app_that_does_not_close_in_ten_seconds_is_not_ended()  // still running at +10 s → NotClosed, End never called
[Fact] public void An_app_without_windows_is_not_closed_at_once()           // CloseWindows 0 → NotClosed immediately
[Fact] public void End_and_restart_needs_a_not_closed_status_first()        // EndAndRestart before Restart → false, End never called
[Fact] public void End_and_restart_ends_then_starts()                       // NotClosed, EndAndRestart → End per running key, then Restarted
[Fact] public void A_process_that_cannot_be_ended_fails()                   // End false → Failed, no start
[Fact] public void Excluded_apps_are_refused()                              // group under C:\Windows, or clearloft.exe → Restart false
[Fact] public void A_second_restart_while_busy_is_refused()                 // Restart A, Restart B → false
[Fact] public void A_restart_request_without_an_app_id_is_refused()         // AgentHostTests: Ok false
```

- [ ] **Step 2–4:** fail, implement, pass, full suite, AOT publish 0 warnings.
- [ ] **Step 5: Manual check** — copy a small Win32 GUI program to a unique path under `%TEMP%` (check that the copy starts and closes on `WM_CLOSE`; record its PID); with the agent from `artifacts/agent-test` running and a snapshot taken, send `restartApp` with that group id; confirm `Restarted` with a new PID; end that PID. Never use an app the user may have open. The packaged path is checked by hand by the user (Task 7).
- [ ] **Step 6: Commit** — `Restart a leaking app from the agent`.

---

### Task 6: Focus mode and Restart in the Memory view

**Files:**
- Create: `src/Clearloft.Agent.Contracts/MemoryActions.cs`
- Modify: `src/Clearloft.App/ViewModels/MemoryViewModel.cs`, `src/Clearloft.App/ViewModels/AppMemoryItemViewModel.cs`, `src/Clearloft.App/Views/MemoryView.xaml(.cs)`, `src/Clearloft.App/App.xaml.cs`, `src/Clearloft.Localization/Strings*.resx`
- Test: `tests/Clearloft.Tests/MemoryActionsTests.cs`

**Interfaces:**
- Consumes: Task 1; `IDialogService.ConfirmAsync(title, message, confirmText, acknowledgement)`.
- Produces:
  - `public interface IMemoryActions { Task<FocusStatus?> SetFocusAsync(bool on, CancellationToken ct); Task<bool> RestartAsync(string appId, CancellationToken ct); Task<bool> EndAndRestartAsync(string appId, CancellationToken ct); }` and `public sealed class MemoryActions(AgentClient client) : IMemoryActions` (false or null when the agent does not answer `Ok`).
  - View model: `FocusOn` (two-way through a command, not a setter that sends), `CanUseActions` (= the last result came from the agent), `FocusStatusText`, `FocusBeforeText`, `FocusAfterText`, `NotChangedText`, and for the selected app `CanRestart`, `ActionText`, `CanEndAndRestart`; commands `ToggleFocusCommand`, `RestartCommand`, `EndAndRestartCommand`. The state shown comes from each polled `MemoryView` (`Focus`, `Action`); an answer to a command only refreshes at once.
  - View: a `ToggleSwitch` "Focus mode" at the right of the header (disabled with `Memory_FocusNeedsAgent` as its description when `CanUseActions` is false); a focus card under the summary while the phase is not `Off`; under the app list, for the selected app: **Restart**, the action text, and **End and restart** only while `NotClosed`. Restart asks `ConfirmAsync(Memory_RestartTitle, Memory_RestartText, Memory_Restart)`; End and restart asks `ConfirmAsync(Memory_EndTitle, Memory_EndText, Memory_EndAndRestart, Memory_EndAck)`.
  - Strings (all keys new; `{0}` app name unless noted):

| Key | en | es | pt |
|---|---|---|---|
| `Tray_FocusMode` | Focus mode | Modo concentración | Modo foco |
| `Memory_Focus` | Focus mode | Modo concentración | Modo foco |
| `Memory_FocusHint` | Lowers the memory priority of background apps and trims the idle ones. Turn it off to undo it. | Baja la prioridad de memoria de las aplicaciones en segundo plano y recorta las inactivas. Desactívalo para deshacerlo. | Baixa a prioridade de memória das apps em segundo plano e reduz as inativas. Desliga-o para anular. |
| `Memory_FocusNeedsAgent` | Focus mode and Restart need the Clearloft helper in the notification area. | El modo concentración y Reiniciar necesitan el asistente de Clearloft en el área de notificación. | O modo foco e Reiniciar precisam do assistente do Clearloft na área de notificação. |
| `Memory_FocusMeasuring` | Measuring for 10 seconds before the change… | Midiendo durante 10 segundos antes del cambio… | A medir durante 10 segundos antes da alteração… |
| `Memory_FocusOn` | {0} processes changed, {1} not changed. | {0} procesos cambiados, {1} sin cambiar. | {0} processos alterados, {1} não alterados. |
| `Memory_FocusNotChanged` | Not changed (administrator or protected): {0} | Sin cambiar (administrador o protegidos): {0} | Não alterados (administrador ou protegidos): {0} |
| `Memory_FocusBefore` | Before: {0} available, {1} committed, {2} pages read from disk per second | Antes: {0} disponible, {1} comprometida, {2} páginas leídas del disco por segundo | Antes: {0} disponível, {1} comprometida, {2} páginas lidas do disco por segundo |
| `Memory_FocusAfter` | After 1 minute: {0} available, {1} committed, {2} pages read from disk per second | Después de 1 minuto: {0} disponible, {1} comprometida, {2} páginas leídas del disco por segundo | Após 1 minuto: {0} disponível, {1} comprometida, {2} páginas lidas do disco por segundo |
| `Memory_FocusAfterPending` | After: measuring for 1 minute… | Después: midiendo durante 1 minuto… | Depois: a medir durante 1 minuto… |
| `Memory_Restart` | Restart | Reiniciar | Reiniciar |
| `Memory_RestartTitle` | Restart {0}? | ¿Reiniciar {0}? | Reiniciar {0}? |
| `Memory_RestartText` | Clearloft asks {0} to close, then starts it again. The app may ask you to save your work. Command-line options are not kept. | Clearloft pide a {0} que se cierre y luego lo vuelve a abrir. La aplicación puede pedirte que guardes tu trabajo. Las opciones de la línea de comandos no se mantienen. | O Clearloft pede a {0} que feche e depois volta a abri-la. A app pode pedir-te para guardares o teu trabalho. As opções da linha de comandos não são mantidas. |
| `Memory_RestartClosing` | Waiting for {0} to close… | Esperando a que {0} se cierre… | À espera que {0} feche… |
| `Memory_RestartDone` | {0} started again. | {0} se ha vuelto a abrir. | {0} foi aberta de novo. |
| `Memory_RestartNotClosed` | {0} did not close. It may be waiting for you, or it has no window. | {0} no se ha cerrado. Puede que esté esperándote o que no tenga ventana. | {0} não fechou. Pode estar à tua espera ou não ter janela. |
| `Memory_EndAndRestart` | End and restart | Finalizar y reiniciar | Terminar e reiniciar |
| `Memory_EndTitle` | End {0}? | ¿Finalizar {0}? | Terminar {0}? |
| `Memory_EndText` | Ending an app loses the work it has not saved. Clearloft then starts it again. | Al finalizar una aplicación se pierde el trabajo que no haya guardado. Después, Clearloft la vuelve a abrir. | Terminar uma app perde o trabalho que ela não guardou. Depois, o Clearloft volta a abri-la. |
| `Memory_EndAck` | I saved my work, or I accept losing it. | He guardado mi trabajo o acepto perderlo. | Guardei o meu trabalho ou aceito perdê-lo. |
| `Memory_RestartFailed` | Clearloft could not restart {0}. It may run as administrator. | Clearloft no ha podido reiniciar {0}. Puede que se ejecute como administrador. | O Clearloft não conseguiu reiniciar {0}. Pode estar a correr como administrador. |
| `Memory_RestartStartFailed` | {0} closed, but Clearloft could not start it again. | {0} se ha cerrado, pero Clearloft no ha podido volver a abrirlo. | {0} fechou, mas o Clearloft não a conseguiu abrir de novo. |

- [ ] **Step 1: Write the failing tests** (`MemoryActionsTests`, against a real `AgentServer` on a unique pipe name, as `AgentPipeTests` does)

```csharp
[Fact] public async Task Set_focus_sends_the_value_and_returns_the_status()   // handler sees Command setFocus, Enable true → returns status On
[Fact] public async Task Restart_sends_the_app_id()                            // handler sees AppId "c:\\a\\b.exe" → true
[Fact] public async Task A_missing_agent_gives_false_and_null()                // no server → RestartAsync false, SetFocusAsync null
```

- [ ] **Step 2–4:** fail, implement, pass, full suite, Release build 0 warnings (`LocalizationTests` checks the three tables have the same keys).
- [ ] **Step 5: Manual check** — the UIA probe approach of part 3 Task 7, against a dev build, with the agent from `artifacts/agent-test` started with `CLEARLOFT_AGENT_FOCUS_SCOPE` set to a probe image name: the switch turns on, the card shows the measuring text then the counts; the Restart button appears for the selected app (do not click it on a real app).
- [ ] **Step 6: Commit** — `Show focus mode and Restart in the Memory view`.

---

### Task 7: Memory budget, docs and the hand checks

- [ ] **Step 1: Measure** as in part 3 (portable test build below 0.2.0 in `%TEMP%`, real GitHub source, `CLEARLOFT_AGENT_DIAG_SEED=1`), plus a run with focus mode on (diagnostic scope on 3 probe processes) for 30 min in the 60 s mode. Expected ≤ 20 MB in every run; record the numbers.
- [ ] **Step 2: Docs** — `README.md` Memory section: focus mode (what it changes, that it is undone on turn-off, exit and after a crash, the measure) and Restart. `CHANGELOG.md` under Unreleased → Added: "**Focus mode.** Lowers the memory priority of background apps and trims the idle ones, follows the app you switch to, and undoes everything when turned off, at exit and after a crash. The Memory view shows the available memory, the committed memory and the pages read from disk before and a minute after." and "**Restart a leaking app.** The Memory view asks the app to close and starts it again; if it does not close, it offers to end it, with a warning."
- [ ] **Step 3: Write the hand checks for the user in the PR body** (not done by the subagent): focus mode on a PC under memory pressure (a browser with many tabs plus a game), with the before/after numbers copied into the PR; a restart of a packaged app (for example Notepad); an update with focus mode on.
- [ ] **Step 4: Commit**, push the branch, open the PR.

---

## Outcome and items carried to part 5

Built as planned, with these changes from the reviews (all in this branch):
- Focus mode writes `focus.json` before it changes any priority (record, save, set), so a crash never loses an original priority.
- The foreground hook stays installed for the agent's whole life. The tracker ignores the agent itself (the tray menu) and the shell (taskbar, Start), so opening the menu does not lower the user's app.
- `CloseWindows` keeps the process handle open while it posts `WM_CLOSE`, so a reused process id never gets the message.
- The Memory view offers **Restart** only for apps the agent may restart (`AppMemoryView.CanRestart`; a missing field reads as true).
- An app that exits before its windows are counted goes on to start again, instead of to **End and restart**.
- A failed start writes its HRESULT or Win32 error to the agent's log. A guard stops a second start while the first one runs.
- The idle check has a 5 s tolerance, so it runs once a minute in the 60-second mode, not every 2 minutes.

Measured on a portable `0.1.5-test7` copy with the real GitHub source and a seeded 24-hour history: no view 17.75 MB at 10 minutes and 17.64 MB at 30 minutes; 2-second mode 19.34 MB at 10 minutes; focus mode on (3 probes) 18.08 MB at 10 minutes and 19.05 MB at 30 minutes. All under the 20 MB limit.

For part 5 to pick up:
- Startup apps.
- The hand checks in the PR: focus mode under memory pressure, a restart of a packaged app (Notepad), an update with focus mode on.
- Not verified: the COM apartment of the agent's window thread when it calls `IApplicationActivationManager`; the call blocks that thread while the app starts.
- UWP apps hosted by `ApplicationFrameHost` never close from `WM_CLOSE` to their frame, so they always go to **End and restart**.
- In focus mode, memory grew about 1 MB from 10 to 30 minutes; check it in a longer run.
- Smaller items deferred from the reviews: a `setFocus` reply shows the state before the queued change; `SendActionAsync` drops its result; the last action status never expires; a partial End leaves the app half ended and not started again; restarted apps inherit the agent's environment; the tracked foreground can be stale at Enable; a failed Enable hides its cause; a failed `SetWinEventHook` falls back to the live foreground; the exit check uses the exit time instead of `STILL_ACTIVE`; `AppRestarter.Start` retries every 500 ms if the control throws; a few test gaps (MaxNotChangedApps, the Tick rate, the view model, `CloseWindows`).
