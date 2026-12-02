# Memory, part 5: apps that start with Windows — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A **Start with Windows** list in the Memory view: every app that starts at sign-in, with its memory use now and its publisher, and a switch that turns it off or on again the way Task Manager does (the `StartupApproved` values), so both tools agree and every change can be undone.

**Architecture:** The reading and the `StartupApproved` encoding live in `Clearloft.Memory` as pure classes behind one system interface (`IStartupSources`), tested with fakes. The agent lists the entries while the Memory view is open, joins each entry to the app group that runs it, and publishes the list inside the `MemoryView` that the window already polls. Changes to the current user's entries go through the pipe by entry id; changes to entries for all users need administrator rights, so only an elevated window makes them, with the same library (the spec's exception).

**Tech Stack:** .NET 11, NativeAOT agent (`[GeneratedComInterface]` for COM), WinUI 3 (Windows App SDK 2.7), CommunityToolkit.Mvvm, `System.Text.Json` source generation, xUnit v3.

**Spec:** `docs/superpowers/specs/2026-12-01-memory-design.md` ("Startup apps", "Talking to the agent", "The window", "Constraints"). Part 4 outcome and carried items: last section of `docs/superpowers/plans/2026-12-02-memory-part4-focus-restart.md`.

## Scope (decided in this plan)

- **In:** the sources the spec names — the `Run` values of the current user and of the local machine (64-bit and 32-bit views), the user and the common Startup folders, and scheduled tasks with a logon trigger; the memory and publisher of each entry; turning an entry off and on.
- **Out:** Windows services (spec non-goal); the `RunOnce` keys (they run once, so turning them off means nothing); a confirmation dialog before a change (every change can be undone with the same switch). **Out, part 6:** installer and update handling.
- **Scheduled tasks are read-only.** The list shows them with "Change it in Task Scheduler". *(Ruling: the spec allows it; turning a task off changes the task itself, not a `StartupApproved` value, so Task Manager would not show the change.)*
- **Entries for all users** (local machine `Run`, common Startup folder) show their switch only when the window runs as administrator; then the window changes them itself through `Clearloft.Memory`. Otherwise they show "Needs administrator". *(Ruling: the agent is never elevated, and the spec names this exception.)*
- **Clearloft's own entry** (the current user `Run` value `Clearloft`) is not listed. *(Ruling: it has its own **Start with Windows** item in the helper's menu, and a second switch for it would disagree with that item.)*
- **Without the helper**, the list shows the note that it needs the helper. *(Ruling: the memory join needs the agent's full process list, and the window must not change the user's entries itself.)*
- A change never deletes or edits a `Run` value, a shortcut or a task. It writes only the `StartupApproved` value of that entry.
- The protocol stays at `Version = 1`: no release has shipped an agent yet. *(Ruling, as in parts 3 and 4.)*

## Global Constraints

- The agent is never elevated. The window changes only all-users entries, and only when it runs as administrator. Every other change happens in the agent.
- Pipe requests name only entry ids from the agent's last list. The agent never writes a name, a path or a value received from the pipe.
- Agent memory: private bytes ≤ 20 MB in both modes (60 s after 30 min, 2 s after 10 min), also with the Memory view open on the startup list (Task 5 measures).
- Agent rules from parts 2–4 stay: NativeAOT with 0 publish warnings; `AgentState.Handle` never blocks and reads only published immutable state (or enqueues); all agent state on the window thread.
- The agent lists the entries at most once every **30 s** while the view is open (`StartupList.RefreshInterval`), right after a change, and never while the view is closed. It joins memory at every sample.
- `StartupApproved` encoding (Task Manager's): a value of **12 bytes**; the entry is **disabled** when the first byte is odd (`0x03`, `0x07`), enabled otherwise (`0x02`, `0x06`); a missing or shorter value means **enabled**. Disable writes `03 00 00 00` followed by the current time as a FILETIME (8 bytes, little-endian). Enable writes `02` followed by 11 zero bytes.
- `StartupApproved` keys, under `Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved` of the same hive as the entry: `Run` for the `Run` values of the 64-bit view, `Run32` for the 32-bit view (`WOW6432Node`, local machine only), `StartupFolder` for the Startup folder files. The value name is the `Run` value name, or the file name in the Startup folder (with its extension).
- Entry ids (lower case): `run:user:<name>`, `run:machine:<name>`, `run32:machine:<name>`, `folder:user:<file name>`, `folder:common:<file name>`, `task:<task path>`.
- Strings exactly as in the Task 4 table, in en, es and pt (pt-PT with "tu", as the existing strings).
- Machine safety for every task: never write a real `StartupApproved` value, `Run` value, shortcut or task. Tests use fakes; Windows classes are tested only on a key under `HKCU\Software\Clearloft.Tests\<guid>` that the test creates and deletes, and on files in a temp folder. Never run Setup.exe or an uninstaller; never change the user's `settings.json`; restore `agent.json` and the HKCU Run value `Clearloft` to the state you found.

## Review Focus

1. **A `Run` value whose path has spaces and no quotes, with arguments or environment variables** (`C:\Program Files\Vendor\app.exe --min`, `%LOCALAPPDATA%\X\x.exe`): the entry gets the right executable path, so its memory and publisher show. Tests in Task 1.
2. **A `StartupApproved` value that is missing, shorter than 12 bytes, or starts with `0x06` or `0x07`:** missing, short and `0x06` read as on; `0x07` reads as off; nothing throws. Tests in Task 1.
3. **The entry disappears between the list and the click** (the app uninstalled itself, or the user removed it in Task Manager): the change is refused and nothing is written; the next list drops it. Tests in Tasks 1 and 3.
4. **A shortcut in the Startup folder whose target is missing, or a file that is not a shortcut:** the entry is listed with its file name, without a path, memory or publisher, and its switch still works. Tests in Tasks 1 and 2.
5. **The same name in two sources** (a `Run` value and a shortcut both called "Discord"): two entries, two ids, and each switch changes only its own source. Test in Task 1.

---

### Task 1: The startup catalog

**Files:**
- Create: `src/Clearloft.Memory/Startup/StartupModel.cs`, `src/Clearloft.Memory/Startup/StartupCatalog.cs`, `src/Clearloft.Memory/Startup/StartupApproved.cs`, `src/Clearloft.Memory/Startup/CommandLinePath.cs`
- Test: `tests/Clearloft.Tests/StartupCatalogTests.cs`, `tests/Clearloft.Tests/StartupApprovedTests.cs`, `tests/Clearloft.Tests/CommandLinePathTests.cs`

**Interfaces:**
- Produces:
  - `public enum StartupScope { User, Machine }` and `public enum StartupSource { Run, Run32, StartupFolder, ScheduledTask }`.
  - `public sealed record StartupEntry(string Id, string Name, StartupScope Scope, StartupSource Source, string? ExecutablePath, string? Publisher, bool Enabled)` — `Name`: the `Run` value name, the file name without extension, or the task name.
  - `public sealed record StartupLocation(StartupScope Scope, StartupSource Source, string ValueName)` — where the `StartupApproved` value of an entry lives.
  - `public interface IStartupSources { IReadOnlyList<(string Name, string Command)> RunValues(StartupScope scope, StartupSource source); IReadOnlyList<(string FileName, string? TargetPath)> StartupFolder(StartupScope scope); IReadOnlyList<(string Path, string Name, string? ExecutablePath, bool Enabled)> LogonTasks(); byte[]? ReadApproved(StartupLocation location); void WriteApproved(StartupLocation location, byte[] value); string? Publisher(string executablePath); }`
  - `public static class StartupApproved { const int Length = 12; static bool IsEnabled(byte[]? value); static byte[] Enabled(); static byte[] Disabled(DateTime utcNow); }`
  - `public static class CommandLinePath { static string? Executable(string command, Func<string, bool> fileExists); }` — expands environment variables; a quoted first token is the path; otherwise the shortest prefix ending in `.exe` (ignoring case) that `fileExists` accepts, then the first token.
  - `public sealed class StartupCatalog(IStartupSources sources, TimeProvider time) { IReadOnlyList<StartupEntry> Read(); bool TrySetEnabled(string id, bool enabled, bool canChangeMachine); }` — `Read` reads current user `Run`, machine `Run`, machine `Run32`, user folder, common folder, then tasks; skips the current user `Run` value `Clearloft`; a source that throws gives no entries and does not stop the others. `TrySetEnabled` reads the sources again, finds the id, refuses an unknown id, a task, or a machine entry when `canChangeMachine` is false, and writes only that entry's `StartupApproved` value.

- [ ] **Step 1: Write the failing tests**

```csharp
// CommandLinePathTests
[Fact] public void A_quoted_path_with_arguments_gives_the_path()          // "\"C:\\Program Files\\A\\a.exe\" --min" → C:\Program Files\A\a.exe
[Fact] public void An_unquoted_path_with_spaces_is_found_by_its_exe()     // C:\Program Files\Vendor\app.exe --min, fileExists true for that path → that path
[Fact] public void Environment_variables_are_expanded()                    // %LOCALAPPDATA%\X\x.exe → Environment.GetFolderPath(LocalApplicationData)\X\x.exe
[Fact] public void A_command_with_no_exe_gives_the_first_token()           // "rundll32 shell32.dll,Control_RunDLL" → "rundll32"
[Fact] public void An_empty_command_gives_null()

// StartupApprovedTests
[Fact] public void A_missing_or_short_value_is_enabled()                   // null, [], [0x03] → true
[Fact] public void An_odd_first_byte_is_disabled()                         // 0x03 and 0x07 with 12 bytes → false; 0x02, 0x06 → true
[Fact] public void Disabled_writes_03_and_the_time()                       // 12 bytes, 03 00 00 00, then FILETIME of the given time, little-endian
[Fact] public void Enabled_writes_02_and_zeros()

// StartupCatalogTests (a FakeStartupSources with lists and an approved dictionary)
[Fact] public void Every_source_gives_its_entries_with_their_ids()         // run:user:discord, run:machine:x, run32:machine:y, folder:user:a.lnk, folder:common:b.lnk, task:\vendor\updater
[Fact] public void The_Clearloft_value_is_not_listed()
[Fact] public void A_disabled_value_reads_as_off()
[Fact] public void A_failing_source_does_not_hide_the_others()             // StartupFolder(User) throws → the Run entries still listed
[Fact] public void A_missing_shortcut_target_lists_the_file_without_a_path()
[Fact] public void The_same_name_in_two_sources_gives_two_entries()        // run:user:discord and folder:user:discord.lnk; disabling one writes only its location
[Fact] public void Turning_off_writes_only_that_value()                    // Run/User/"Discord" gets Disabled(now); no other write
[Fact] public void Turning_on_writes_the_enabled_value()
[Fact] public void An_unknown_id_is_refused_and_writes_nothing()
[Fact] public void A_task_is_refused()
[Fact] public void A_machine_entry_needs_permission()                      // canChangeMachine false → false, no write; true → written
[Fact] public void The_publisher_comes_from_the_executable()               // Publisher called with the resolved path
```

- [ ] **Step 2–4:** fail, implement, pass, full suite, Release build 0 warnings.
- [ ] **Step 5: Commit** — `Read and change the apps that start with Windows`.

---

### Task 2: The Windows sources

**Files:**
- Create: `src/Clearloft.Memory/Windows/WindowsStartupSources.cs`, `src/Clearloft.Memory/Windows/ShellLink.cs`, `src/Clearloft.Memory/Windows/LogonTasks.cs`
- Modify: `src/Clearloft.Memory/Windows/NativeMethods.cs` (if needed)
- Test: `tests/Clearloft.Tests/WindowsStartupSourcesTests.cs`

**Interfaces:**
- Consumes: `IStartupSources`, `StartupLocation`, `StartupScope`, `StartupSource` (Task 1).
- Produces: `public sealed class WindowsStartupSources : IStartupSources` with a constructor `WindowsStartupSources(RegistryKey? userRoot = null, RegistryKey? machineRoot = null, string? userFolder = null, string? commonFolder = null)` — the defaults are `HKCU`, `HKLM`, `Environment.SpecialFolder.Startup` and `CommonStartup`; tests pass a test key and temp folders.
  - `Run` values: `Software\Microsoft\Windows\CurrentVersion\Run`, string and expand-string values only; `Run32`: the same path in the 32-bit view (`RegistryView.Registry32`) of the machine root.
  - Startup folder: every file except `desktop.ini`; a `.lnk` target comes from `IShellLinkW` + `IPersistFile` through `[GeneratedComInterface]` and `StrategyBasedComWrappers` (the `ApplicationActivation` pattern of part 4); any failure gives a null target.
  - `LogonTasks`: the Task Scheduler (`ITaskService`, `CoCreateInstance` of `Schedule.Service`), every folder recursively, tasks with a logon trigger (`TASK_TRIGGER_LOGON = 9`) whose principal is the current user or a group; the executable is the first exec action's path, expanded. Read-only: never registers, changes or runs a task. Any COM failure gives an empty list and one `HResult` in `LastError`.
  - `Publisher`: `FileVersionInfo.GetVersionInfo(path).CompanyName`, blank → null, any exception → null.
  - `ReadApproved` / `WriteApproved`: `REG_BINARY` values under the `StartupApproved` keys of the Global Constraints, in the entry's hive.

- [ ] **Step 1: Write the failing tests** (on `HKCU\Software\Clearloft.Tests\<guid>` as both roots, deleted in `Dispose`, and temp folders)

```csharp
[Fact] public void Run_values_are_read_with_their_commands()               // a string and an expand-string value; a DWORD value is skipped
[Fact] public void Approved_values_are_written_and_read_back()             // WriteApproved(Run/User/"A", Disabled) → ReadApproved gives the same bytes, under ...\StartupApproved\Run
[Fact] public void A_shortcut_gives_its_target()                           // a .lnk made in the test with IShellLinkW to a temp .exe file → that path
[Fact] public void A_file_that_is_not_a_shortcut_has_no_target()           // a.txt → TargetPath null; desktop.ini skipped
[Fact] public void The_publisher_of_a_system_file_is_read()                // %SystemRoot%\System32\notepad.exe → "Microsoft Corporation" (read only)
[Fact] public void Logon_tasks_can_be_read()                                // returns without throwing; read only, asserts nothing about the machine's tasks
```

- [ ] **Step 2–4:** fail, implement, pass, full suite, Release build and agent AOT publish 0 warnings.
- [ ] **Step 5: Manual check** — a console run of `StartupCatalog.Read()` on the real machine (read only) lists the same apps as Task Manager's **Startup apps** page, with the same on/off states. Write the comparison in the report; do not change anything.
- [ ] **Step 6: Commit** — `Read the startup sources from Windows`.

---

### Task 3: Startup apps in the agent and the protocol

**Files:**
- Create: `src/Clearloft.Agent/AgentHost.Startup.cs`, `src/Clearloft.Memory/Startup/StartupList.cs`
- Modify: `src/Clearloft.Agent.Contracts/AgentProtocol.cs`, `src/Clearloft.Agent.Contracts/MemorySnapshotContract.cs`, `src/Clearloft.Agent.Contracts/MemoryActions.cs`, `src/Clearloft.Agent/AgentState.cs`, `src/Clearloft.Agent/AgentHost.cs`, `src/Clearloft.Agent/AgentHost.Focus.cs` (`OnWorkQueued`)
- Test: `tests/Clearloft.Tests/AgentProtocolTests.cs`, `tests/Clearloft.Tests/MemorySnapshotContractTests.cs`, `tests/Clearloft.Tests/StartupListTests.cs`, `tests/Clearloft.Tests/AgentHostTests.cs`, `tests/Clearloft.Tests/MemoryActionsTests.cs`

**Interfaces:**
- Consumes: `StartupCatalog`, `StartupEntry` (Task 1); `WindowsStartupSources` (Task 2); `AppGroup` (its `Id` is the lower-case executable path).
- Produces:
  - `AgentCommands.SetStartupApp = "setStartupApp"` (needs `AppId` = entry id and `Enable`), `AgentCommands.RefreshStartup = "refreshStartup"`.
  - `public sealed record StartupAppView(string Id, string Name, StartupScope Scope, StartupSource Source, string? Publisher, bool Enabled, long? PrivateBytes)` — `PrivateBytes` is null when the app does not run. `StartupScope` and `StartupSource` get a `CamelCaseEnumConverter`, and the new types a `[JsonSerializable]` line.
  - `MemoryView` gains, as its last optional parameter, `IReadOnlyList<StartupAppView>? Startup = null` (null: not listed yet).
  - `public sealed class StartupList(StartupCatalog catalog, TimeProvider time) { static readonly TimeSpan RefreshInterval = 30 s; IReadOnlyList<StartupAppView>? Views(IReadOnlyList<AppGroup> apps); void Invalidate(); bool TrySetEnabled(string id, bool enabled); }` — `Views` reads the catalog when it never read or `RefreshInterval` has passed or after `Invalidate`, then joins: an entry's `PrivateBytes` is the sum of the app group whose `Id` equals its lower-case `ExecutablePath`. Sorted: running apps by memory, highest first, then the others by name. `TrySetEnabled` passes `canChangeMachine: false`, then invalidates.
  - `IMemoryActions` gains `Task<bool> SetStartupAppAsync(string id, bool enabled, CancellationToken ct)` and `Task<bool> RefreshStartupAsync(CancellationToken ct)`.
  - Agent: `AgentState.Handle` validates `setStartupApp` (non-blank `AppId` and an `Enable`, else `Ok: false`) and enqueues it and `refreshStartup`; `OnWorkQueued` calls `SetStartupApp(id, enable)` / `RefreshStartup()` in `AgentHost.Startup.cs`, which re-publish the current view `with { Startup = … }` (the `RunAction` pattern of part 4). `Sample()` adds `Startup = _startupList.Views(snapshot.Apps)` only in view mode; while the view is closed the list is not read and holds no entries (`Invalidate` drops them when view mode ends).
  - A failed `setStartupApp` (refused or a write error) writes one `AgentCrashLog.WriteNote` and the next view carries the unchanged state.

- [ ] **Step 1: Write the failing tests**

```csharp
// AgentProtocolTests / MemorySnapshotContractTests
[Fact] public void A_startup_request_round_trips()                          // setStartupApp, AppId "run:user:discord", Enable false
[Fact] public void The_startup_list_round_trips_in_camel_case()             // "scope":"machine","source":"startupFolder"; a missing "startup" reads as null

// StartupListTests (StartupCatalog over FakeStartupSources, FakeTimeProvider)
[Fact] public void An_entry_gets_the_memory_of_its_running_app()            // entry path C:\A\a.exe, group id c:\a\a.exe with 2 processes → their sum
[Fact] public void An_entry_that_does_not_run_has_no_memory()
[Fact] public void The_catalog_is_read_at_most_every_30_seconds()           // two Views 10 s apart → one read; after 30 s → a second read
[Fact] public void A_change_reads_the_catalog_again()
[Fact] public void A_machine_entry_is_refused_in_the_agent()
[Fact] public void Running_apps_come_first_by_memory()

// AgentHostTests
[Fact] public void Set_startup_app_is_queued()
[Fact] public void Set_startup_app_without_an_id_or_a_value_is_refused()
[Fact] public void Refresh_startup_is_queued()

// MemoryActionsTests
[Fact] public void Set_startup_app_sends_the_id_and_the_value()
```

- [ ] **Step 2–4:** fail, implement, pass, full suite, agent AOT publish 0 warnings.
- [ ] **Step 5: Manual check** — the agent from a test build, with no view open, does not read the catalog (no `StartupApproved` reads in a Process Monitor trace, or a diagnostic counter); with a `memorySnapshot` poll every 2 s, the reply carries the list. Read only: send no `setStartupApp`.
- [ ] **Step 6: Commit** — `List the apps that start with Windows in the agent`.

---

### Task 4: The Start with Windows list in the Memory view

**Files:**
- Create: `src/Clearloft.App/ViewModels/StartupAppItemViewModel.cs`
- Modify: `src/Clearloft.App/ViewModels/MemoryViewModel.cs`, `src/Clearloft.App/Views/MemoryView.xaml`, `src/Clearloft.App/Views/MemoryView.xaml.cs`, `src/Clearloft.App/App.xaml.cs`, `src/Clearloft.Localization/Strings.resx`, `Strings.es.resx`, `Strings.pt.resx`
- Test: `tests/Clearloft.Tests/StartupAppItemViewModelTests.cs`, `tests/Clearloft.Tests/LocalizationTests.cs` (existing)

**Interfaces:**
- Consumes: `MemoryView.Startup`, `StartupAppView` (Task 3); `IMemoryActions.SetStartupAppAsync` / `RefreshStartupAsync` (Task 3); `StartupCatalog` + `WindowsStartupSources` (Tasks 1–2); `IShellService.IsElevated` and the existing **Restart as administrator** command.
- Produces:
  - A `SelectorBar` at the top of the apps area of the Memory view with two items: **Apps** (`Memory_Apps`, the existing list) and **Start with Windows** (`Memory_StartupTab`). The selection is kept for the session, not saved.
  - The startup list: columns Name (with the publisher below it in secondary text), **Memory now**, and a `ToggleSwitch` with no on/off text. A running app shows its private bytes (`ByteSize.Format`); an app that does not run shows `Memory_StartupNotRunning`. An all-users entry shows `Memory_StartupAllUsers` next to its name. A scheduled task shows `Memory_StartupTask` instead of the switch. An all-users entry, when the window is not elevated, shows `Memory_StartupNeedsAdmin` instead of the switch, and the list shows `Memory_StartupNeedsAdminHint` once at the top.
  - `StartupAppItemViewModel(StartupAppView view, bool isElevated)` with `Id`, `Name`, `PublisherText`, `MemoryText`, `IsOn`, `CanToggle`, `ShowsNeedsAdmin`, `ShowsTask`, `IsAllUsers`, and `Update(view)` in place (the `AppMemoryItemViewModel` pattern, so a toggle does not jump while the list refreshes).
  - `MemoryViewModel` takes `IShellService` and a `Func<StartupCatalog>` (registered in `App.xaml.cs` as `() => new StartupCatalog(new WindowsStartupSources(), TimeProvider.System)`). A toggle of a user entry calls `SetStartupAppAsync`; a toggle of an all-users entry in an elevated window calls `catalog.TrySetEnabled(id, on, canChangeMachine: true)` off the UI thread, then `RefreshStartupAsync`. While a change is sent, that switch is disabled. If the change fails, the switch goes back and `Memory_StartupChangeFailed` shows in an `InfoBar`.
  - With no agent (`CanUseActions` false), the tab shows `Memory_StartupNeedsAgent`. With an agent and an empty list, `Memory_StartupEmpty`. With an agent and `Startup` null, nothing (the list comes with the next poll).

Strings (`Memory_Apps` is reused for the first tab):

| Key | en | es | pt |
|---|---|---|---|
| `Memory_StartupTab` | Start with Windows | Inicio con Windows | Arranque com o Windows |
| `Memory_Col_MemoryNow` | Memory now | Memoria ahora | Memória agora |
| `Memory_Col_Starts` | Starts | Se inicia | Arranca |
| `Memory_StartupNotRunning` | Not running | No se está ejecutando | Não está em execução |
| `Memory_StartupAllUsers` | All users | Todos los usuarios | Todos os utilizadores |
| `Memory_StartupNeedsAdmin` | Needs administrator | Requiere administrador | Precisa de administrador |
| `Memory_StartupNeedsAdminHint` | To change the apps that start for all users, restart Clearloft as administrator. | Para cambiar las aplicaciones que se inician para todos los usuarios, reinicia Clearloft como administrador. | Para mudares as aplicações que arrancam para todos os utilizadores, reinicia o Clearloft como administrador. |
| `Memory_StartupTask` | Scheduled task: change it in Task Scheduler. | Tarea programada: cámbiala en el Programador de tareas. | Tarefa agendada: muda-a no Agendador de Tarefas. |
| `Memory_StartupEmpty` | No apps start with Windows. | Ninguna aplicación se inicia con Windows. | Nenhuma aplicação arranca com o Windows. |
| `Memory_StartupNeedsAgent` | The list of apps that start with Windows needs the Clearloft helper in the notification area. | La lista de aplicaciones que se inician con Windows necesita el asistente de Clearloft en el área de notificación. | A lista de aplicações que arrancam com o Windows precisa do assistente do Clearloft na área de notificação. |
| `Memory_StartupChangeFailed` | Clearloft could not change {0}. | Clearloft no pudo cambiar {0}. | O Clearloft não conseguiu mudar {0}. |
| `Memory_StartupToggleName` | Start {0} with Windows | Iniciar {0} con Windows | Arrancar {0} com o Windows |

(`Memory_StartupToggleName` is the switch's accessible name.)

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void A_running_app_shows_its_memory()                         // PrivateBytes 420 MB → ByteSize.Format text
[Fact] public void An_app_that_does_not_run_says_so()                        // Memory_StartupNotRunning
[Fact] public void A_task_has_no_switch()                                    // CanToggle false, ShowsTask true
[Fact] public void An_all_users_entry_needs_an_elevated_window()             // isElevated false → CanToggle false, ShowsNeedsAdmin true; true → CanToggle true
[Fact] public void Update_keeps_the_item_and_changes_its_state()             // same instance, IsOn follows the view
```

- [ ] **Step 2–4:** fail, implement, pass, full suite, Release build 0 warnings (`LocalizationTests` checks the three tables).
- [ ] **Step 5: Manual check** — the UIA probe approach of parts 3 and 4, against a dev build and the agent from `artifacts/agent-test`: the **Start with Windows** tab lists the same apps as Task Manager, with memory for the running ones; the switches for all-users entries are replaced by "Needs administrator". Do not toggle any real entry.
- [ ] **Step 6: Commit** — `Show the apps that start with Windows in the Memory view`.

---

### Task 5: Memory budget, docs and the hand checks

- [ ] **Step 1: Measure** as in part 4 (portable test build below 0.2.0 in `%TEMP%`, real GitHub source, `CLEARLOFT_AGENT_DIAG_SEED=1`): no view for 30 min; the 2 s mode for 10 min with the **Start with Windows** tab open. Expected ≤ 20 MB in every run; record the numbers.
- [ ] **Step 2: Docs** — `README.md` Memory section: the **Start with Windows** tab (the sources, that it uses the same setting as Task Manager, that a change can be undone with the same switch, all-users entries and administrator, scheduled tasks are read-only, services are not listed). `CHANGELOG.md` under Unreleased → Added: "**Apps that start with Windows.** The Memory view lists the apps that start when you sign in, with the memory they use now and their publisher, and turns them off or on again with the same setting as Task Manager."
- [ ] **Step 3: Write the hand checks for the user in the PR body** (not done by the subagent): turn off one of the user's own startup apps in Clearloft, check that Task Manager shows it as Disabled, turn it on again in Task Manager and check that Clearloft follows; sign out and in to see that a turned-off app does not start; turn off an all-users entry from an elevated window.
- [ ] **Step 4: Commit**, push the branch, open the PR.

---

## Outcome and items carried to part 6

Built as planned, with these changes from the reviews (all in this branch):
- `StartupList` lives in `Clearloft.Agent.Contracts`, next to `MemoryViewBuilder`, to avoid a reference cycle.
- The task list skips the `\Microsoft\` folders and tasks with no executable, as Task Manager does. A failed task folder is skipped; the other tasks stay listed. A `.exe` in a Startup folder is its own target; a shortcut whose target is gone has no path.
- The agent refuses an id that is not in its last published list, and refuses every id while it holds no list.
- The elevated window writes only an entry that its own catalog read gives as all users and not a task.
- The rows change order only when the catalog is read again, so a click cannot land on another app's switch.
- A switch keeps the requested value for 5 s while the agent applies the change; if the list still shows the old value after that, the switch goes back and the view says the change failed.
- The hint above the list has a **Restart as administrator** button.
- Memory: the logon tasks and the publishers are cached for the view session (tasks again every 5 minutes, after a change and on refresh), the list exists only in view mode, and the agent collects and compacts after a catalog read.

Measured on portable copies with the real GitHub source and a seeded 24-hour history. A/B on the same PC: no view, main 17.18 MB and this branch 17.12 MB at 10 minutes. 2-second mode with the startup list: 19.39 MB at 10 minutes, peak 19.85 MB (main: 18.32 MB, peak 18.96 MB). One catalog read takes about 5 ms warm, 38 ms with the task walk, about 105 ms cold.

For part 6 to pick up:
- Installer and update handling (the spec's part 6), and the hand checks of parts 4 and 5 (in the PRs).
- The memory margin in the 2-second mode is thin (peak 19.85 MB, one run).
- The window opens on the Disk view after **Restart as administrator**; it should come back to the Memory view on the same tab.
- Smaller items deferred from the reviews: `refreshStartup` and `setStartupApp` floods are not coalesced (each refresh costs a task walk and a collection); the two COM helpers pick different apartments; a UNC or offline path blocks the agent's window thread on `File.Exists` and the version info; the memory join misses 8.3 paths; an app that starts between reads keeps its "not running" place for up to 30 s; a second change that fails to send during a hold hides the first failure; the hold expiry is checked only on a poll; tests for `ChangeStartupAsync`, the admin hint rule and the empty states; the long-path retry in `ShellLink`; a `Reader` created outside try/finally in `LogonTasks`.
