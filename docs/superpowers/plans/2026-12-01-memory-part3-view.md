# Memory, part 3: the Memory view — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A **Disk | Memory** switch in the window and a Memory view that shows the memory composition, commit, kernel pools, the apps that use the most memory with a 24-hour trend, leak suspects and system warnings — fed by the tray agent every 2 seconds while the view is open — plus leak notices from the agent that open the view on that app. The agent stays under 20 MB in the 2-second mode.

**Architecture:** The agent answers a new `memorySnapshot` pipe request with a compact, ready-to-show snapshot (top apps, a 48-point trend each, suspects, warnings). A request marks the view as open (a lease); while the lease lasts the agent samples every 2 s and reads the PDH list counters, otherwise it samples every 60 s with PDH closed. The window's `MemoryViewModel` polls the agent every 2 s while the view is visible; if the agent does not answer, it reads live numbers itself (no history). The view is its own `UserControl` so `MainWindow.xaml` does not grow.

**Tech Stack:** .NET 11, WinUI 3 (Windows App SDK 2.7), CommunityToolkit.Mvvm, NativeAOT agent, `System.Text.Json` source generation, xUnit v3.

**Spec:** `docs/superpowers/specs/2026-12-01-memory-design.md` ("What the agent measures", "Leak detection", "The window", "Talking to the agent"). Part 2 outcome and carried items: last section of `docs/superpowers/plans/2026-12-01-memory-part2-agent.md`.

## Scope (decided in this plan)

- **In:** the switch, the Memory view, the snapshot request, the 2 s mode with its memory work, leak notices and their click, a local fallback when the agent is absent.
- **Out, moved to the next part (with focus mode):** the **Restart** and **End** buttons for a leaking app. They need a long-running agent action with progress and a confirmation flow; the view shows the leak and the advice without them in this part. *(Ruling: keeps this part reviewable; the spec's layout sketch shows the button, so the next part adds it.)*
- The protocol stays at `Version = 1`: no release has shipped an agent yet, so adding commands and fields is safe. *(Ruling.)*

## Global Constraints

- Agent memory: private bytes ≤ 20 MB in the 2 s mode after 10 minutes and in the 60 s mode after 30 minutes, target 15 MB (Task 8 measures).
- Agent rules from part 2 stay: never elevated, NativeAOT with 0 publish warnings, `Handle` never blocks (reads only immutable published state), all agent state on the window thread.
- View lease: a `memorySnapshot` request keeps the 2 s mode for **6 seconds**; the window polls every **2 seconds** while the view is visible, and stops when it is hidden or the window is minimised.
- Snapshot: at most **50** apps (largest private bytes first), trend of **48** points (30-minute buckets over 24 h, oldest first, the last private-bytes value of each bucket, missing buckets as `-1`).
- Leak notices: on (`AgentFeatures.LeakNotices = true`), at most one per app id per **24 hours** (in memory; an agent restart resets it), only while notifications are allowed (`AgentSettings.Notifications`, new, default true, a tray menu check item).
- A notice click starts `Clearloft.exe --memory "<appId>"`; the single-instance redirect passes the arguments to the open window.
- UI: follow the existing styles (`CardBackgroundFillColorDefaultBrush`, `CaptionTextBlockStyle`, `SubtitleTextBlockStyle`, `ByteSize.Format`, `x:Bind` with `loc:Loc.Get`). Bound properties change only on the UI thread.
- Strings exactly as in the Task 6 and Task 7 tables, in en, es and pt.
- Machine safety for every task: never end processes by image name (only PIDs you started), never run Setup.exe or an uninstaller, never stop explorer.exe, never change the user's `settings.json`; restore `agent.json` and the HKCU Run value `Clearloft` to the state you found.

## Review Focus

1. **The agent is not running** (dev build, user chose Exit, elevated window): the view still shows live numbers from the window's own reader and says history needs the helper. Test in Task 5 (view model with a fake source).
2. **The view is hidden or the window minimised:** polling stops within one interval, and the agent falls back to 60 s and closes PDH after the 6 s lease. Tests in Tasks 3 and 5.
3. **A redirected `--memory` start while the window is open:** the open window switches to Memory and selects the app; an app id that is no longer in the list just opens the view. Test of the parser in Task 4; manual check in Task 7.
4. **The snapshot near the frame limit:** 50 apps × 48 points must stay far below 1 MiB, and names or paths with quotes and non-ASCII characters must round-trip. Test in Task 1.
5. **Two leak suspects at once, or the same app flagged again within 24 h:** one notice per app per day. Test in Task 6.

---

### Task 1: Snapshot contract and trend downsampling

**Files:**
- Modify: `src/Clearloft.Agent.Contracts/Clearloft.Agent.Contracts.csproj` (reference `Clearloft.Memory`), `src/Clearloft.Agent.Contracts/AgentProtocol.cs`
- Create: `src/Clearloft.Agent.Contracts/MemorySnapshotContract.cs`, `src/Clearloft.Memory/TrendSampler.cs`
- Test: `tests/Clearloft.Tests/MemorySnapshotContractTests.cs`

**Interfaces:**
- Produces:
  - `AgentCommands.MemorySnapshot = "memorySnapshot"`
  - `AgentResponse` gains a last optional parameter `MemoryView? Memory = null`.
  - `public sealed record MemoryView(DateTime AtUtc, SystemMemory System, IReadOnlyList<AppMemoryView> Apps, int UnreadableProcesses, IReadOnlyList<MemoryWarning> Warnings, bool HasHistory);`
  - `public sealed record AppMemoryView(string Id, string Name, string? Path, int ProcessCount, long PrivateBytes, long WorkingSetBytes, LeakTrend? Leak, long[] Trend);`
  - `public static class TrendSampler { public const int Points = 48; public static long[] Downsample(IReadOnlyList<MemorySample> series, DateTime nowUtc, int points = Points, TimeSpan? span = null); }` (namespace `Clearloft.Memory`; span default 24 h; bucket i covers `[now - span + i·span/points, now - span + (i+1)·span/points)`; value = the last sample's bytes in the bucket, or -1)
  - The JSON context registers `MemoryView`, `AppMemoryView`, `SystemMemory`, `MemoryWarning`, `MemoryWarningKind` (as string), `LeakTrend`, `long[]`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Downsamples_a_full_day_into_48_buckets()        // 1440 samples, 1/min, bytes = minute index → 48 values, value[i] = 30·i + 29
[Fact] public void Marks_empty_buckets_with_minus_one()            // samples only in the last 2 h → first 44 values -1, last 4 not -1
[Fact] public void Ignores_samples_older_than_the_span()           // sample at now - 25 h → all -1
[Fact] public async Task A_full_snapshot_round_trips_and_stays_small() // 50 apps × 48 points, names with "\"", "é", "中" → equal after framing round trip; frame < 64 KiB
[Fact] public void Warning_kinds_are_written_as_strings()          // serialized MemoryView contains "\"commitNearLimit\"" (camelCase string enum)
```

- [ ] **Step 2: Run to verify they fail** — `dotnet test --project tests/Clearloft.Tests/Clearloft.Tests.csproj --filter-class Clearloft.Tests.MemorySnapshotContractTests`.
- [ ] **Step 3: Implement** (records compare `long[]` by reference: in the round-trip test compare fields and `Assert.Equal(expected.Trend, actual.Trend)` per app).
- [ ] **Step 4: Run to verify they pass**, then the full suite.
- [ ] **Step 5: Commit** — `Add the memory snapshot to the agent protocol`.

---

### Task 2: Building the snapshot, and fewer allocations per sample

**Files:**
- Create: `src/Clearloft.Agent/MemoryViewBuilder.cs`
- Modify: `src/Clearloft.Memory/Windows/WindowsMemoryReader.cs`, `src/Clearloft.Memory/AppGrouper.cs`
- Test: `tests/Clearloft.Tests/MemoryViewBuilderTests.cs`, `tests/Clearloft.Tests/WindowsMemoryReaderTests.cs`

**Interfaces:**
- Consumes: Task 1; `MemorySnapshot`, `MemoryHistory`, `AppGroup` (part 1).
- Produces:
  - `internal static class MemoryViewBuilder { public const int MaxApps = 50; public static MemoryView Build(MemorySnapshot snapshot, MemoryHistory history, bool hasHistory); }` — apps in the snapshot's order (already largest first), at most 50; `Leak` from the snapshot's suspects by id; `Trend = TrendSampler.Downsample(history.Series(id), snapshot.AtUtc)`; `Name` = `AppGroup.DisplayName`; `Path` = `ExecutablePath`.
  - Reader and grouper: cache the image name and the lower-cased group id per `(Id, CreateTime)` so a steady-state `ReadProcesses` + `AppGrouper.Group` allocates no new strings for known processes. Expose `internal int NameAllocations { get; }` on the reader (strings created by the last read) for the test.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Keeps_the_50_largest_apps_in_order()          // 60 apps → 50, first is the largest
[Fact] public void Attaches_the_leak_trend_of_a_suspect()        // snapshot with suspect for "a" → Apps["a"].Leak not null, others null
[Fact] public void Trend_comes_from_the_history()                // history with 3 h of samples for "a" → last 6 buckets not -1
[Fact] public void A_second_read_creates_almost_no_name_strings() // WindowsMemoryReaderTests: second ReadProcesses → NameAllocations < 10 % of the process count
```

- [ ] **Step 2–4:** fail, implement, pass, full suite.
- [ ] **Step 5: Commit** — `Build the memory snapshot and reuse process name strings`.

---

### Task 3: View lease, 2-second sampling and on-demand PDH in the agent

**Files:**
- Create: `src/Clearloft.Agent/ViewLease.cs`
- Modify: `src/Clearloft.Agent/AgentState.cs`, `src/Clearloft.Agent/AgentHost.cs`, `src/Clearloft.Memory/Windows/WindowsMemoryReader.cs`, `src/Clearloft.Memory/Windows/PdhCounters.cs`
- Test: `tests/Clearloft.Tests/AgentHostTests.cs`

**Interfaces:**
- Produces:
  - `internal sealed class ViewLease(TimeProvider time) { public static readonly TimeSpan Length = TimeSpan.FromSeconds(6); public void Renew(); public bool IsActive { get; } }` — thread-safe (`Renew` runs on the pipe thread: store ticks with `Interlocked`/`Volatile`).
  - `AgentState.Handle(memorySnapshot)`: renews the lease, returns `AgentResponse(true, Version, agentVersion, …, Memory: the last published MemoryView)` — `Memory` may be null before the first view sample; it calls an injected `Action viewRequested` (which posts a window message so the host switches to 2 s at once). Never blocks.
  - `AgentState.PublishMemory(MemoryView view)` (window thread, `Volatile.Write`).
  - `WindowsMemoryReader.IncludeListCounters { get; set; }` — when false, the PDH query is closed (and `StandbyBytes`, `ModifiedBytes`, `FreeBytes`, `HardFaultsPerSecond` are null); when set to true, it is opened again (the first rate after reopening is null).
  - Host: while `ViewLease.IsActive`, the sample timer runs every 2 s, `IncludeListCounters = true`, and after each sample the host builds and publishes the `MemoryView`; when the lease has ended, it switches back to 60 s (or the `CLEARLOFT_AGENT_SAMPLE_SECONDS` override), sets `IncludeListCounters = false` and stops building views. Start state: 60 s, PDH closed.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void The_lease_lasts_six_seconds()                   // Renew at t0 → active at t0+5.9 s, inactive at t0+6 s
[Fact] public void A_snapshot_request_renews_the_lease_and_returns_the_view() // published view → response.Memory same; lease active; viewRequested called once
[Fact] public void A_snapshot_before_the_first_view_returns_no_memory()      // Ok true, Memory null
[Fact] public void List_counters_are_null_while_closed()          // WindowsMemoryReaderTests: IncludeListCounters = false → StandbyBytes null; true → after two reads not null
```

- [ ] **Step 2–4:** fail, implement, pass, full suite; AOT publish with 0 warnings.
- [ ] **Step 5: Manual check** — publish the agent to `artifacts/agent-test`, start it (record the PID), send `memorySnapshot` every 2 s for 30 s from a small script, confirm the response carries apps and that `Memory.System.StandbyBytes` is not null after the second request; stop sending, wait 10 s, confirm the next single request first returns `StandbyBytes` null. Exit the agent with an `exit` request.
- [ ] **Step 6: Commit** — `Sample every 2 seconds while the Memory view is open`.

---

### Task 4: Launch arguments and the activation redirect

**Files:**
- Create: `src/Clearloft.Agent.Contracts/LaunchArguments.cs`
- Modify: `src/Clearloft.App/SingleInstance.cs`, `src/Clearloft.App/App.xaml.cs`, `src/Clearloft.App/ViewModels/MainViewModel.cs`
- Test: `tests/Clearloft.Tests/LaunchArgumentsTests.cs`

**Interfaces:**
- Produces:
  - `public static class LaunchArguments { public const string Memory = "--memory"; public static string ForMemory(string appId); public static string? MemoryAppId(IReadOnlyList<string> arguments); public static IReadOnlyList<string> Split(string commandLine); }` — `ForMemory` returns `--memory "<id>"` with inner quotes escaped the Windows way; `Split` follows the `CommandLineToArgvW` rules (implement in C#, no P/Invoke, so it is testable); `MemoryAppId` returns the value after `--memory` or null.
  - `SingleInstance.BringToFrontOnActivation(Window window, Action<IReadOnlyList<string>> onArguments)` — for a redirected launch, reads `ILaunchActivatedEventArgs.Arguments` from `AppActivationArguments.Data`, splits it with `LaunchArguments.Split`, and calls `onArguments` on the UI thread after bringing the window to the front.
  - `MainViewModel`: `public event Action<string>? MemoryRequested;` and `public void RequestMemory(string appId)` (raises it). Task 7's window handles the event.
  - `App`: at first launch, passes `Environment.GetCommandLineArgs()` through the same handler; the handler calls `MainViewModel.RequestMemory(appId)` when `MemoryAppId` is not null.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Round_trips_an_app_id_with_spaces_and_quotes() // id c:\program files\a "b"\x.exe → Split(ForMemory(id)) → MemoryAppId == id
[Fact] public void Splits_like_windows()                          // a "b c" d\"e → ["a","b c","d\"e"]; trailing backslashes before a quote halve
[Fact] public void No_memory_argument_gives_null()               // ["--scan","C:\\"] → null
```

- [ ] **Step 2–4:** fail, implement, pass, full suite; `dotnet build Clearloft.slnx -c Release` 0 warnings.
- [ ] **Step 5: Commit** — `Pass launch arguments to the open window`.

---

### Task 5: Memory view model and its data source

**Files:**
- Create: `src/Clearloft.App/ViewModels/MemoryViewModel.cs`, `src/Clearloft.App/ViewModels/AppMemoryItemViewModel.cs`, `src/Clearloft.Agent.Contracts/MemoryViewSource.cs`
- Modify: `src/Clearloft.App/App.xaml.cs` (DI)
- Test: `tests/Clearloft.Tests/MemoryViewSourceTests.cs`

**Interfaces:**
- Produces:
  - `public interface IMemoryViewSource { Task<MemoryViewResult> GetAsync(CancellationToken ct); }` and `public sealed record MemoryViewResult(MemoryView View, bool FromAgent);`
  - `public sealed class MemoryViewSource(AgentClient client, Func<IMemoryReader> localReader, TimeProvider time) : IMemoryViewSource, IDisposable` (in Contracts, so it is testable without WinUI) — asks the agent; when the reply is missing, not Ok, or carries no `Memory`, it samples a local `MemoryMonitor` (created on first use, reused) and returns a view with `HasHistory = false`, `FromAgent = false`, the 50 largest apps and empty trends (all -1).
  - `MemoryViewModel` (App): `ObservableCollection<AppMemoryItemViewModel> Apps` (updated in place by id: no flicker, selection kept), observable texts for the header lines and warnings, `bool ShowsLiveOnly`, `string? SelectedAppId`, `void SetVisible(bool visible)` (starts/stops a `DispatcherQueueTimer` at 2 s; first refresh at once), `void Select(string appId)`. The timer callback awaits `GetAsync` without `ConfigureAwait(false)`, so updates run on the UI thread. One refresh at a time (skip a tick if the last is still running).
  - `AppMemoryItemViewModel`: `Id`, `Name`, `ProcessText`, `PrivateText`, `WorkingSetText`, `LeakText` (empty when no leak), `bool HasLeak`, `PointCollection TrendPoints` (for a 96×24 polyline; -1 values skipped), `Update(AppMemoryView view)`.

- [ ] **Step 1: Write the failing tests** (`MemoryViewSourceTests`, with a fake pipe server from `AgentPipeTests` helpers or a fake `AgentClient` seam — give `MemoryViewSource` an internal constructor taking `Func<CancellationToken, Task<AgentResponse?>>`)

```csharp
[Fact] public async Task Uses_the_agents_view_when_it_answers()     // reply Ok with Memory → FromAgent true, same view
[Fact] public async Task Falls_back_to_live_numbers_without_an_agent() // reply null → FromAgent false, HasHistory false, Apps not empty (FakeMemoryReader), trends all -1
[Fact] public async Task Falls_back_when_the_agent_has_no_view_yet()   // reply Ok, Memory null → FromAgent false
[Fact] public async Task Reuses_one_local_monitor()                    // two fallbacks → the reader factory called once
```

- [ ] **Step 2–4:** fail, implement, pass, full suite; Release build 0 warnings.
- [ ] **Step 5: Commit** — `Add the memory view model and its data source`.

---

### Task 6: Leak notices from the agent

**Files:**
- Create: `src/Clearloft.Agent/LeakNoticeThrottle.cs`
- Modify: `src/Clearloft.Agent/AgentFeatures.cs`, `src/Clearloft.Agent/AgentSettings.cs` (`Notifications`, default true), `src/Clearloft.Agent/AgentState.cs` (menu item), `src/Clearloft.Agent/AgentHost.cs`, the three `Strings*.resx`
- Test: `tests/Clearloft.Tests/AgentHostTests.cs`

**Interfaces:**
- Produces:
  - `internal sealed class LeakNoticeThrottle(TimeProvider time) { public static readonly TimeSpan Quiet = TimeSpan.FromHours(24); public bool ShouldNotify(string appId); public void MarkShown(string appId); }`
  - Menu: a new check item "Notifications" (`AgentState.MenuNotifications = 6`) between "Check for updates" and the update item; toggles `AgentSettings.Notifications`. Update notices also respect it.
  - Host: after each sample that recomputed suspects, for each suspect not throttled: show `Notice_LeakTitle`/`Notice_LeakText`; when `ShowNotice` returns true, `MarkShown`. Remember the id of the last leak notice; `NIN_BALLOONUSERCLICK` for a leak notice starts `Clearloft.exe` with `LaunchArguments.ForMemory(id)`; for an update notice, as today.
  - One notice at a time: when two suspects are new in the same sample, show the larger growth first; the other waits for the next analysis (10 min).

**Strings (en / es / pt):**

| Key | en | es | pt |
|---|---|---|---|
| `Tray_Notifications` | Notifications | Notificaciones | Notificações |
| `Notice_LeakTitle` | {0} keeps using more memory | {0} usa cada vez más memoria | O {0} usa cada vez mais memória |
| `Notice_LeakText` | +{0} in {1} h. Click to see it in Clearloft. | +{0} en {1} h. Haz clic para verlo en Clearloft. | +{0} em {1} h. Clica para ver no Clearloft. |

(`{0}` = `ByteSize.Format(growth)`, `{1}` = whole hours since `SinceUtc`, at least 1.)

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void One_leak_notice_per_app_per_day()      // MarkShown("a") at t0 → ShouldNotify("a") false at t0+23 h, true at t0+24 h; "b" true
[Fact] public void The_menu_has_the_notifications_item()  // BuildMenu(...) contains MenuNotifications with its checked state, in the stated position
[Fact] public void The_leak_strings_exist_in_every_language()
```

- [ ] **Step 2–4:** fail, implement, pass, full suite; AOT publish 0 warnings.
- [ ] **Step 5: Commit** — `Notify about memory leaks`.

---

### Task 7: The Disk | Memory switch and the Memory view

**Files:**
- Create: `src/Clearloft.App/Views/MemoryView.xaml`, `src/Clearloft.App/Views/MemoryView.xaml.cs`
- Modify: `src/Clearloft.App/MainWindow.xaml`, `src/Clearloft.App/MainWindow.xaml.cs`, the three `Strings*.resx`

**Layout (exact structure; spacing and sizes follow the existing views):**
- `MainWindow.xaml`: the content row (`Grid.Row="1"`) gets an `Auto` row at the top with a `SelectorBar x:Name="ModeSelector"` (items `DiskMode` selected, `MemoryMode`), left-aligned with the drives column padding. Below it, the existing two-column grid becomes `x:Name="DiskContent"` (unchanged inside), and a new `views:MemoryView x:Name="MemoryContent"` sits in the same cell, `Visibility="Collapsed"`. Switching calls `MemoryViewModel.SetVisible(...)`. Minimising the window calls `SetVisible(false)`; restoring calls it again if Memory is selected.
- `MemoryView.xaml` (bound to `MemoryViewModel`), top to bottom in one `ScrollViewer`-free `Grid`:
  1. A header card: line 1 `Memory_InUse`; a composition bar (a horizontal `Grid` of four `Rectangle`s with column widths proportional to in use / modified / standby / free, colours from theme brushes `SystemFillColorCriticalBrush`, `SystemFillColorCautionBrush`, `AccentFillColorDefaultBrush`, `ControlStrongFillColorDefaultBrush`) with a legend row; line 2 `Memory_Commit`; line 3 `Memory_Pools`; and `Memory_Compressed` when known. When the list counters are null (live-only or first sample), the bar shows in use / free only.
  2. `InfoBar`s: one per warning (`Memory_DriverLeak` Severity Warning, `Memory_CommitNearLimit` Severity Warning), `Memory_LiveOnly` (Informational) when `ShowsLiveOnly`, `Memory_Unreadable` (Informational) when the count > 0.
  3. The apps list (`ListView`, `SelectionMode="Single"`, `SelectedItem` bound to the selected app): columns name + process count, private, working set, trend (a `Polyline` 96×24 with `TrendPoints`), and the leak text in the caution colour under the name when `HasLeak`. A header row with `Memory_Col_*`.
- `MainWindow.xaml.cs`: handle `MainViewModel.MemoryRequested` (Task 4): select `MemoryMode`, then `MemoryViewModel.Select(appId)` and scroll it into view.

**Strings (en / es / pt):**

| Key | en | es | pt |
|---|---|---|---|
| `Mode_Disk` | Disk | Disco | Disco |
| `Mode_Memory` | Memory | Memoria | Memória |
| `Memory_InUse` | {0} of {1} in use | {0} de {1} en uso | {0} de {1} em uso |
| `Memory_Commit` | Committed {0} of {1} | Comprometida {0} de {1} | Comprometida {0} de {1} |
| `Memory_Pools` | Kernel pools: paged {0}, non-paged {1} | Grupos del kernel: paginado {0}, no paginado {1} | Pools do kernel: paginado {0}, não paginado {1} |
| `Memory_Compressed` | Compressed {0} | Comprimida {0} | Comprimida {0} |
| `Memory_Legend_InUse` | In use | En uso | Em uso |
| `Memory_Legend_Modified` | Modified | Modificada | Modificada |
| `Memory_Legend_Standby` | Standby | En espera | Em espera |
| `Memory_Legend_Free` | Free | Libre | Livre |
| `Memory_Apps` | Apps | Aplicaciones | Aplicações |
| `Memory_Col_Private` | Private | Privada | Privada |
| `Memory_Col_WorkingSet` | Working set | Conjunto de trabajo | Conjunto de trabalho |
| `Memory_Col_Trend` | Last 24 h | Últimas 24 h | Últimas 24 h |
| `Memory_OneProcess` | 1 process | 1 proceso | 1 processo |
| `Memory_Processes` | {0} processes | {0} procesos | {0} processos |
| `Memory_Growing` | Growing for {0} h, +{1} | Crece desde hace {0} h, +{1} | A crescer há {0} h, +{1} |
| `Memory_DriverLeak` | The kernel's non-paged pool uses {0}, more than usual. A driver may be leaking memory: update your drivers and restart Windows. | El grupo no paginado del kernel usa {0}, más de lo normal. Puede que un controlador esté perdiendo memoria: actualiza los controladores y reinicia Windows. | O pool não paginado do kernel usa {0}, mais do que o normal. Um controlador pode estar a perder memória: atualiza os controladores e reinicia o Windows. |
| `Memory_CommitNearLimit` | Committed memory is at {0} of its {1} limit. Close some apps, or let Windows manage the page file size. | La memoria comprometida está en {0} de su límite de {1}. Cierra algunas aplicaciones o deja que Windows administre el tamaño del archivo de paginación. | A memória comprometida está em {0} do limite de {1}. Fecha algumas aplicações ou deixa o Windows gerir o tamanho do ficheiro de paginação. |
| `Memory_Unreadable` | {0} processes could not be read. | No se pudieron leer {0} procesos. | Não foi possível ler {0} processos. |
| `Memory_LiveOnly` | History and leak detection need the Clearloft helper in the notification area. Showing live numbers only. | El historial y la detección de fugas necesitan el asistente de Clearloft en el área de notificación. Solo se muestran los valores actuales. | O histórico e a deteção de fugas precisam do assistente do Clearloft na área de notificação. Só são mostrados os valores atuais. |

- [ ] **Step 1: Add the strings** and a test `The_memory_view_strings_exist_in_every_language` in `tests/Clearloft.Tests/LocalizationTests.cs`.
- [ ] **Step 2: Build the view and the switch.** Release build 0 warnings.
- [ ] **Step 3: Manual check, no clicks by an agent:** start the built app (record the PID), use `--memory "<an app id>"` on a second start to switch the open window (the single-instance redirect), and confirm with a screenshot taken by the user or a UI Automation probe (`System.Windows.Automation` from PowerShell: the `MemoryMode` item is selected and the apps list has items). Close by PID.
- [ ] **Step 4: Commit** — `Add the Memory view`.

---

### Task 8: Memory budget, docs and screenshots

- [ ] **Step 1: Measure** a portable test build (as in part 2 Task 9, `%TEMP%`, real GitHub source): the agent's private bytes after 30 min with no view, and after 10 min while a script sends `memorySnapshot` every 2 s. Expected ≤ 20 MB in both; record the numbers. If the 2 s mode is over the limit, report the numbers and the biggest contributors; do not start a large optimisation.
- [ ] **Step 2: Docs** — `README.md`: a "Memory" section (what the view shows, that it needs the helper for history and leak detection, that nothing is cleaned yet). `CHANGELOG.md` under Unreleased → Added: "**Memory view.** A Disk | Memory switch. The Memory view shows memory in use, committed memory, kernel pools and the apps that use the most memory, with a 24-hour trend; it flags apps whose memory keeps growing and warns about a growing kernel pool or committed memory near its limit. The helper in the notification area notifies about a leak once a day per app."
- [ ] **Step 3: Screenshots** — extend `tools/screenshots/Capture-Screenshots.ps1` only if it can capture the Memory view without clicks (for example a `--memory` start); otherwise leave a note in the PR that the README screenshot is still to do.
- [ ] **Step 4: Commit**, push the branch, open the PR.

## Outcome and items carried to part 4

Built as planned, with these changes from the reviews (all in this branch):
- The agent builds the view from the history in place: trends and leak analysis read the rings without copying them, and a cache keyed by the history version keeps the 48-point trends between 2-second polls.
- The agent compacts its memory once a minute while a view is open (after each history record) and every 10 minutes otherwise. It reuses its history rings and its pipe instances, and writes each reply frame from one buffer.
- The server waits for the client to close its end before it disconnects a reused pipe instance, so a reply is never cut off.
- A window that polls an agent that has no sample yet waits for it (a short retry) instead of showing the live-only banner. A stale reply also gets one retry.
- Apps flagged as leaking appear in the view even when they are outside the top 50.
- A repeated poll failure is logged once per visible session, not every 2 seconds.
- Redirected activations drop the program path, so `--memory <id>` from the tray reaches the running window.
- Minimise is detected through `Window.VisibilityChanged`, so the 2-second mode stops when the window is minimised.
- The spec records the measured memory floor (about 16–18 MB: runtime, PDH and 24 hours of history). The 15 MB target is out of reach with this design; the limit stays 20 MB.

Measured on a portable copy with the real GitHub source and a seeded 24-hour history (`CLEARLOFT_AGENT_DIAG_SEED=1`): no view 18.86 MB at 10 minutes and 18.09 MB at 30 minutes; 2-second mode 19.40 MB at 10 minutes (18.85 MB without the seed). In the first 2 minutes after a start the 2-second mode can reach about 20.5 MB (update check and first PDH reads).

For part 4 to pick up:
- The **Restart** and **End** buttons for a leaking app, and focus mode (both moved out of this part).
- Startup apps.
- The README Memory screenshot: the capture script cannot show the view without real process names.
- Verified by hand with a local 0.1.5-test6 installer: uninstalling with the agent running closes the agent, removes the app folder and removes the `Clearloft` Run value. Not verified: Velopack's handling of processes in the app folder during an update; check it before the release that ships the agent.
- Memory: private bytes climb about 0.15 MB a minute between the 10-minute compactions with no view; the update check keeps about 2.2 MB of native memory.
- An agent that answers but never publishes a view keeps the view empty with no banner; `IsStale` is no longer read by the window.
- Smaller items deferred from the reviews: a "Loading" state (the view is empty until the first reply); Ctrl+click deselect in the app list; tests for the grouper cache, host timer switching, `PendingMemoryAppId`, `UpdateApps`/`BuildPoints` and the `StartApp`-to-`CommandLine` link; `--memory ""` requests an empty id; a dispose race at exit in the view model.
