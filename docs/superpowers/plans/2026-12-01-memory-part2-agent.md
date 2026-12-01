# Memory, part 2: the tray agent — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A light, never-elevated `Clearloft.Agent.exe` (NativeAOT) that lives in the notification area, samples memory with `Clearloft.Memory` once a minute, checks for Clearloft updates and shows a notice, and talks to the window over a named pipe. The window starts it, asks it for the update result, and stops it before an update or an uninstall.

**Architecture:** Three new projects. `Clearloft.Agent.Contracts` (library, AOT-safe) holds the pipe protocol, the server and the client, and the "start with Windows" registration, so both programs and the tests share them. `Clearloft.Updates` (library) holds the Velopack update source and the update-check schedule, shared by the app and the agent. `Clearloft.Agent` (WinExe, `PublishAot`) is the host: single instance, hidden window, tray icon and menu, timers, notices. All agent state is owned by the window-message thread; the pipe thread only reads an immutable status and posts commands.

**Tech Stack:** .NET 11, C# latest, NativeAOT, `LibraryImport` Win32 (Shell_NotifyIcon, window and menu APIs), `System.IO.Pipes` with `PipeOptions.CurrentUserOnly`, `System.Text.Json` source generation, Velopack 1.2.161, xUnit v3.

**Spec:** `docs/superpowers/specs/2026-12-01-memory-design.md` (sections "The agent", "Talking to the agent", "Installer and updates", "Update checks", "Success measures"). Part 1 outcome and carried items: `docs/superpowers/plans/2026-12-01-memory-part1-diagnosis-library.md` (last section).

## Global Constraints

- The agent never runs with administrator rights and never registers anything "with highest privileges".
- The agent is NativeAOT: no reflection-based JSON, no `System.Diagnostics.Process` in the agent's steady state, no WinUI, no Windows App SDK. `IsAotCompatible` on every library it uses; a Release `dotnet publish -r win-x64 -p:PublishAot=true` of the agent gives 0 warnings.
- Memory budget: idle private bytes target ≤ 15 MB, hard limit ≤ 20 MB, measured after the agent has run with the sampling timer (Task 9). A spike on 2026-12-01 measured 17.4 MB with `GCgen0size` 1 MB and 23.5 MB without it, so the GC settings in Task 6 are required.
- Pipe name: `Clearloft.Agent.` + the current user's SID (`WindowsIdentity.GetCurrent().User!.Value`). Both ends use `PipeOptions.CurrentUserOnly`.
- Protocol: one request per connection; a frame is a 4-byte little-endian length then UTF-8 JSON; frames over 1 MiB are rejected. `AgentProtocol.Version = 1`.
- Single instance: named mutex `Local\Clearloft.Agent`.
- "Start with Windows": the value `Clearloft` under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, data = the quoted full path of `Clearloft.Agent.exe`. Default off. *(Ruling: the spec said a scheduled task; with the elevated mode dropped, the per-user Run key does the same with no admin rights, and Task Manager can turn it off.)*
- Update checks: at agent start, every 6 h, and on resume from sleep when the last check is more than 6 h old. Only for an installed copy. A failed check is silent. One notice per new version (remembered in `agent.json`). The agent never downloads or applies an update.
- Leak notices are built but **off** in part 2 (`AgentFeatures.LeakNotices = false`): there is no Memory view to open yet (part 3).
- Agent settings: `%LOCALAPPDATA%\Clearloft\agent.json`: `startWithWindows` (false), `checkForUpdates` (true), `lastNotifiedVersion` (null), `lastUpdateCheckUtc` (null). The UI language comes from `%LOCALAPPDATA%\Clearloft\settings.json` (`language`), read only.
- Crash logs go to `%LOCALAPPDATA%\Clearloft\logs` with the prefix `agent-crash-`.
- Strings in the three languages exactly as in Task 6.

## Review Focus

1. **Explorer restarts** (the taskbar is re-created): the tray icon must come back. The agent re-adds it on the `TaskbarCreated` registered message. Manual check in Task 6.
2. **The agent is not running, or hangs**, when the window asks: the client returns null within its timeout (500 ms to connect, 2 s for the reply) and the window falls back to checking updates itself. Test in Task 2.
3. **A second agent is started** (from the Run key and from the window at the same time): the second exits at once without a tray icon. Manual check in Task 6, and the mutex helper is tested in Task 6.
4. **A malformed or huge frame** on the pipe: the server drops that connection and keeps serving. Test in Task 2.
5. **An update while the agent runs**: the window asks it to exit and waits for the mutex to be free (up to 5 s) before `ApplyUpdatesAndRestart`. Test of the wait helper in Task 8; end-to-end check in Task 9.

---

### Task 1: Protocol and framing

**Files:**
- Create: `src/Clearloft.Agent.Contracts/Clearloft.Agent.Contracts.csproj` (`net11.0-windows`, `IsAotCompatible`, `InternalsVisibleTo Clearloft.Tests`)
- Create: `src/Clearloft.Agent.Contracts/AgentProtocol.cs`
- Modify: `Clearloft.slnx`, `tests/Clearloft.Tests/Clearloft.Tests.csproj`
- Test: `tests/Clearloft.Tests/AgentProtocolTests.cs`

**Interfaces:**
- Produces (namespace `Clearloft.Agent.Contracts`):
  - `public static class AgentProtocol { public const int Version = 1; public const int MaxFrameBytes = 1 << 20; public static string PipeName(); public static string PipeName(string userSid); }` → `"Clearloft.Agent." + sid`
  - `public static class AgentCommands { public const string Hello = "hello"; public const string UpdateStatus = "updateStatus"; public const string Exit = "exit"; }`
  - `public sealed record AgentRequest(string Command, int ProtocolVersion = AgentProtocol.Version);`
  - `public sealed record AgentResponse(bool Ok, int ProtocolVersion, string AgentVersion, string? AvailableVersion = null, DateTime? LastUpdateCheckUtc = null, string? Error = null);`
  - `[JsonSerializable(typeof(AgentRequest))] [JsonSerializable(typeof(AgentResponse))] internal sealed partial class AgentJsonContext : JsonSerializerContext` (camelCase)
  - `public static class AgentFraming { public static Task WriteAsync<T>(Stream s, T value, JsonTypeInfo<T> info, CancellationToken ct); public static Task<T?> ReadAsync<T>(Stream s, JsonTypeInfo<T> info, CancellationToken ct); }` — `ReadAsync` throws `InvalidDataException` for a length < 0 or > `MaxFrameBytes`, and `EndOfStreamException` for a short frame.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task A_request_round_trips_through_a_frame()     // write AgentRequest("hello") to a MemoryStream, rewind, read → equal
[Fact] public async Task A_response_round_trips_with_nulls()         // AgentResponse(true, 1, "0.2.0") → equal, AvailableVersion null
[Fact] public async Task Rejects_a_frame_larger_than_the_limit()     // stream with length prefix MaxFrameBytes + 1 → InvalidDataException
[Fact] public async Task Rejects_a_truncated_frame()                 // prefix 100, then 10 bytes → EndOfStreamException
[Fact] public void The_pipe_name_carries_the_user_sid()              // PipeName("S-1-5-21-1") == "Clearloft.Agent.S-1-5-21-1"
[Fact] public void The_json_uses_camel_case()                        // serialized AgentRequest contains "\"command\":\"hello\""
```

- [ ] **Step 2: Run to verify they fail** — `dotnet test --project tests/Clearloft.Tests/Clearloft.Tests.csproj --filter-class Clearloft.Tests.AgentProtocolTests`, Expected: build error.
- [ ] **Step 3: Implement** — `BinaryPrimitives` for the length; `JsonSerializer.SerializeToUtf8Bytes(value, info)`; read the body with `ReadExactlyAsync`.
- [ ] **Step 4: Run to verify they pass** — Expected: 6 passed.
- [ ] **Step 5: Commit** — `Add the agent protocol and framing`.

---

### Task 2: Pipe server and client

**Files:**
- Create: `src/Clearloft.Agent.Contracts/AgentServer.cs`, `src/Clearloft.Agent.Contracts/AgentClient.cs`
- Test: `tests/Clearloft.Tests/AgentPipeTests.cs`

**Interfaces:**
- Consumes: Task 1.
- Produces:
  - `public interface IAgentRequestHandler { AgentResponse Handle(AgentRequest request); }` (called on a pipe thread; must not block)
  - `public sealed class AgentServer(string pipeName, IAgentRequestHandler handler) : IAsyncDisposable { public void Start(); }` — up to 4 concurrent connections (`NamedPipeServerStream.MaxAllowedServerInstances` not needed; use 4), `PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly`, one request then one response per connection; a malformed frame or a request with another `ProtocolVersion` gets `AgentResponse(false, Version, agentVersion?, Error: "...")` when possible, else the connection is dropped; the accept loop never stops on a client error. `DisposeAsync` stops the loop.
  - `public sealed class AgentClient(string pipeName) { public static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(500); public static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(2); public Task<AgentResponse?> SendAsync(string command, CancellationToken ct = default); }` — returns null when no server answers in time or the pipe breaks; never throws for those cases.

- [ ] **Step 1: Write the failing tests** — each test uses a unique pipe name (`"Clearloft.Tests." + Guid.NewGuid()`).

```csharp
[Fact] public async Task The_client_gets_the_handlers_answer()        // handler returns AgentResponse(true,1,"9.9.9","1.0.0") for "updateStatus" → client gets it
[Fact] public async Task The_client_returns_null_when_no_agent_runs() // no server → null, in < 1.5 s
[Fact] public async Task The_client_returns_null_when_the_agent_hangs() // server accepts but handler blocks 10 s → null in < 3 s
[Fact] public async Task The_server_survives_a_malformed_frame()       // raw NamedPipeClientStream writes prefix 0x7FFFFFFF, closes; then a normal client still gets an answer
[Fact] public async Task The_server_answers_several_clients_in_turn()  // 20 sequential SendAsync → 20 answers
```

- [ ] **Step 2: Run to verify they fail** — `--filter-class Clearloft.Tests.AgentPipeTests`, Expected: build error.
- [ ] **Step 3: Implement `AgentServer` and `AgentClient`** — the hang test: the server reads the request, calls the handler on the pipe thread; the client applies `ReplyTimeout` with a linked `CancellationTokenSource`.
- [ ] **Step 4: Run to verify they pass** — Expected: 5 passed.
- [ ] **Step 5: Commit** — `Add the agent pipe server and client`.

---

### Task 3: Start with Windows and the single-instance helpers

**Files:**
- Create: `src/Clearloft.Agent.Contracts/AgentStartup.cs`, `src/Clearloft.Agent.Contracts/AgentInstance.cs`
- Test: `tests/Clearloft.Tests/AgentStartupTests.cs`

**Interfaces:**
- Produces:
  - `public interface IRunKey { string? Get(string name); void Set(string name, string value); void Delete(string name); }` and `public sealed class CurrentUserRunKey : IRunKey` (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, via `Microsoft.Win32.Registry`)
  - `public sealed class AgentStartup(IRunKey runKey, string agentPath) { public const string ValueName = "Clearloft"; public bool IsEnabled { get; } public void Enable(); public void Disable(); }` — `IsEnabled` is true only when the value equals `"\"" + agentPath + "\""` (case-insensitive); `Enable` writes that; `Disable` deletes it only when it points to this agent path (a value for another path is left alone; no error if absent).
  - `public static class AgentInstance { public const string MutexName = @"Local\Clearloft.Agent"; public static bool IsRunning(); public static Task<bool> WaitForExitAsync(TimeSpan timeout, CancellationToken ct = default); }` — `IsRunning` opens the mutex (`Mutex.TryOpenExisting`); `WaitForExitAsync` polls every 100 ms until the mutex no longer exists or the timeout passes.

- [ ] **Step 1: Write the failing tests** (a `FakeRunKey` dictionary in the test file)

```csharp
[Fact] public void Enable_writes_the_quoted_agent_path()         // Get("Clearloft") == "\"C:\\Apps\\Clearloft\\current\\Clearloft.Agent.exe\""
[Fact] public void Is_enabled_only_for_this_agent_path()          // value with another path → IsEnabled false
[Fact] public void Disable_removes_the_value_and_tolerates_absence() // Disable twice → no throw, Get == null
[Fact] public void Disable_leaves_a_value_for_another_path()       // value "\"D:\Other\Clearloft.Agent.exe\"" → still there after Disable
[Fact] public async Task Wait_for_exit_returns_true_once_the_mutex_is_gone() // a test-owned Mutex with a unique name via an internal overload taking the name; released after 300 ms → true within 2 s
[Fact] public async Task Wait_for_exit_returns_false_on_timeout()  // mutex kept → false after ~300 ms timeout
```

Give `IsRunning` and `WaitForExitAsync` internal overloads that take the mutex name, for the tests.

- [ ] **Step 2: Run to verify they fail** — `--filter-class Clearloft.Tests.AgentStartupTests`.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass** — Expected: 6 passed.
- [ ] **Step 5: Commit** — `Add start with Windows and the agent instance helpers`.

---

### Task 4: Shared update source and the check schedule

**Files:**
- Create: `src/Clearloft.Updates/Clearloft.Updates.csproj` (`net11.0-windows`, `IsAotCompatible`, `PackageReference Velopack`, `InternalsVisibleTo Clearloft.Tests`)
- Create: `src/Clearloft.Updates/UpdateSources.cs`, `src/Clearloft.Updates/UpdateCheckSchedule.cs`, `src/Clearloft.Updates/UpdateChecker.cs`
- Modify: `src/Clearloft.App/Services/UpdateService.cs` (use `UpdateSources.Create()`; remove its private `CreateSource` and the two constants), `src/Clearloft.App/Clearloft.App.csproj` (reference), `Clearloft.slnx`, test csproj
- Test: `tests/Clearloft.Tests/UpdateScheduleTests.cs`

**Interfaces:**
- Produces (namespace `Clearloft.Updates`):
  - `public static class UpdateSources { public const string RepositoryUrl = "https://github.com/ARiSoul/Clearloft"; public const string OverrideVariable = "CLEARLOFT_UPDATE_SOURCE"; public static IUpdateSource Create(); }` (same behaviour as today's `VelopackUpdateService.CreateSource`)
  - `public interface IUpdateChecker { bool IsInstalled { get; } string CurrentVersion { get; } Task<string?> CheckAsync(CancellationToken ct); }` and `public sealed class VelopackUpdateChecker : IUpdateChecker` (an `UpdateManager(UpdateSources.Create())`; `CheckAsync` returns null when not installed or none)
  - `public sealed class UpdateCheckSchedule(TimeProvider time) { public static readonly TimeSpan Interval = TimeSpan.FromHours(6); public DateTime? LastCheckUtc { get; set; } public bool IsDue(); public bool IsDueAfterResume(); public void MarkChecked(); }` — `IsDue`: never checked, or `now - last >= Interval`; `IsDueAfterResume`: the same rule (named for the call site); a `LastCheckUtc` in the future (clock moved back) counts as due.
  - `public static class UpdateNotices { public static bool ShouldNotify(string? availableVersion, string? lastNotifiedVersion); }` — true when available is not null and differs (ordinal, ignore case) from last notified.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Is_due_when_never_checked()
[Fact] public void Is_not_due_within_six_hours()          // MarkChecked at t0; t0+5h59m → false
[Fact] public void Is_due_after_six_hours()               // t0+6h → true
[Fact] public void Is_due_when_the_last_check_is_in_the_future() // LastCheckUtc = now + 1 day → true
[Fact] public void Notifies_once_per_version()            // ShouldNotify("0.2.0", null) true; ("0.2.0","0.2.0") false; ("0.3.0","0.2.0") true; (null,"0.2.0") false
```

Use the `FakeTimeProvider` already in `tests/Clearloft.Tests/FakeMemoryReader.cs`.

- [ ] **Step 2: Run to verify they fail** — `--filter-class Clearloft.Tests.UpdateScheduleTests`.
- [ ] **Step 3: Implement**, then switch `VelopackUpdateService` to `UpdateSources.Create()`.
- [ ] **Step 4: Run to verify they pass**, then the full suite: `dotnet test --solution Clearloft.slnx`, Expected: all pass.
- [ ] **Step 5: Commit** — `Share the update source and add the update-check schedule`.

---

### Task 5: Agent settings and the path cache in the memory reader

**Files:**
- Create: `src/Clearloft.Agent/Clearloft.Agent.csproj` (see Task 6 for its full properties; in this task: `OutputType WinExe`, `net11.0-windows`, `AllowUnsafeBlocks`, references to Contracts, Updates, Memory, Localization, `InternalsVisibleTo Clearloft.Tests`), `src/Clearloft.Agent/Program.cs` (a placeholder `Main` that returns 0, replaced in Task 6), `src/Clearloft.Agent/AgentSettings.cs`
- Modify: `src/Clearloft.Memory/Windows/WindowsMemoryReader.cs` (path cache)
- Modify: `Clearloft.slnx`, test csproj (reference `Clearloft.Agent`)
- Test: `tests/Clearloft.Tests/AgentSettingsTests.cs`, `tests/Clearloft.Tests/WindowsMemoryReaderTests.cs`

**Interfaces:**
- Produces:
  - `internal sealed record AgentSettings { public bool StartWithWindows { get; init; } public bool CheckForUpdates { get; init; } = true; public string? LastNotifiedVersion { get; init; } public DateTime? LastUpdateCheckUtc { get; init; } }`
  - `internal sealed class AgentSettingsStore(string folder) { public const string FileName = "agent.json"; public AgentSettings Load(); public void Save(AgentSettings settings); public string? ReadUiLanguage(); }` — same tolerance as the app's `JsonSettingsStore` (broken or locked file → defaults; failed save → ignored); source-generated JSON, camelCase, indented; `ReadUiLanguage` reads `language` from `settings.json` in the same folder (null when absent or broken). The default folder is `%LOCALAPPDATA%\Clearloft` (a static `Default` property).
  - `WindowsMemoryReader`: cache image paths in a `Dictionary<(int Id, long CreateTime), string?>`; on each `ReadProcesses`, look up before `OpenProcess`, and drop entries whose key is not in the current list. A process whose path could not be read is cached as null and not retried while it lives.

- [ ] **Step 1: Write the failing tests**

```csharp
// AgentSettingsTests (each with a temp folder)
[Fact] public void Missing_file_gives_the_defaults()       // StartWithWindows false, CheckForUpdates true, nulls
[Fact] public void Settings_round_trip()                   // Save then Load → equal
[Fact] public void A_broken_file_gives_the_defaults()      // write "{not json" → defaults
[Fact] public void Reads_the_ui_language_from_the_app_settings() // settings.json {"language":"pt"} → "pt"; absent → null
// WindowsMemoryReaderTests
[Fact] public void Reuses_cached_paths_on_the_next_read()  // two ReadProcesses; internal counter PathLookups after the 2nd read is < 10 % of the process count
```

Expose `internal int PathLookups { get; }` (the `OpenProcess` calls made by the last `ReadProcesses`).

- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass**, then the full suite.
- [ ] **Step 5: Commit** — `Add the agent settings and cache process paths`.

---

### Task 6: The agent host and tray

**Files:**
- Modify: `src/Clearloft.Agent/Clearloft.Agent.csproj`
- Create: `src/Clearloft.Agent/Program.cs`, `src/Clearloft.Agent/AgentHost.cs`, `src/Clearloft.Agent/TrayIcon.cs`, `src/Clearloft.Agent/NativeMethods.cs`, `src/Clearloft.Agent/AgentCrashLog.cs`, `src/Clearloft.Agent/AgentFeatures.cs`
- Modify: `src/Clearloft.Localization/Strings.resx`, `Strings.es.resx`, `Strings.pt.resx` (keys below)
- Test: `tests/Clearloft.Tests/AgentHostTests.cs`

**Interfaces:**
- Consumes: Tasks 1–5; `MemoryMonitor`, `WindowsMemoryReader` (part 1); `AppLanguages.Apply`, `Loc.Get/Format`.
- Produces:
  - `internal static class AgentFeatures { public const bool LeakNotices = false; }`
  - `internal sealed class AgentHost` — owns the hidden window, the tray icon, the `MemoryMonitor`, the `UpdateCheckSchedule`, the settings, and the `AgentServer`. It implements `IAgentRequestHandler`:
    - `hello` / `updateStatus` → `AgentResponse(true, Version, agentVersion, AvailableVersion: the last found version or null, LastUpdateCheckUtc)` from an immutable status record published with `Volatile.Write` by the window thread.
    - `exit` → returns `Ok` at once, then `PostMessage(WM_CLOSE)` to the hidden window.
  - `internal sealed class TrayIcon : IDisposable { public void Add(); public void Remove(); public void ShowNotice(string title, string text); public void ShowMenu(IReadOnlyList<TrayMenuItem> items); }` with `internal sealed record TrayMenuItem(int Id, string Text, bool Checked = false, bool Separator = false);`

**Host behaviour (exact):**
- `Main`: create the mutex `AgentInstance.MutexName`; if it already existed, exit with code 0. Apply the UI language from `AgentSettingsStore.ReadUiLanguage()` with `AppLanguages.Apply`. Catch every unhandled exception into `AgentCrashLog` (`%LOCALAPPDATA%\Clearloft\logs\agent-crash-<timestamp>.txt`, keep 20).
- A hidden **top-level** window (not `HWND_MESSAGE`, which gets no broadcasts) registered with `RegisterClassExW`, plus `RegisterWindowMessageW("TaskbarCreated")`: on that message, `TrayIcon.Add()` again.
- Tray icon: `Shell_NotifyIconW` with `NOTIFYICONDATAW` (`cbSize = sizeof`, `uVersion = NOTIFYICON_VERSION_4` via `NIM_SETVERSION`), icon loaded with `LoadImageW` from `Assets\Clearloft.ico` next to the exe (fallback `IDI_APPLICATION`), tooltip "Clearloft".
- Menu on right-click (`WM_CONTEXTMENU` with version 4), in this order: Open Clearloft · *(separator)* · Start with Windows (checked state = `AgentStartup.IsEnabled`) · Check for updates (checked = setting) · *(only when an update was found)* Update to {version} · *(separator)* · Exit. `SetForegroundWindow` before `TrackPopupMenuEx`, then `PostMessage(WM_NULL)` (documented menu-dismiss rule).
- Double-click or "Open Clearloft" or "Update to …" or a click on an update notice (`NIN_BALLOONUSERCLICK`): start `Clearloft.exe` from the agent's folder with `CreateProcessW` (or `ShellExecuteW`); `Process` is not used.
- Timers (`SetTimer` on the hidden window): sampling every 60 s (override: environment variable `CLEARLOFT_AGENT_SAMPLE_SECONDS`, used only when it is a positive integer; for the budget check in Task 9) calls `MemoryMonitor.Sample()` inside `try/catch` (a failed sample is logged once and skipped); update timer every 15 min asks `UpdateCheckSchedule.IsDue()`.
- Update check (only when `IUpdateChecker.IsInstalled` and the setting is on): run `CheckAsync` off the window thread, then post the result back; on success set `LastUpdateCheckUtc` and save; when `UpdateNotices.ShouldNotify(found, settings.LastNotifiedVersion)`, show the notice and save `LastNotifiedVersion`. Exceptions → silent (no notice, retry at the next due time).
- Resume: `RegisterSuspendResumeNotification(hwnd, DEVICE_NOTIFY_WINDOW_HANDLE)`; on `WM_POWERBROADCAST` / `PBT_APMRESUMEAUTOMATIC`, check if `IsDueAfterResume()`.
- Exit (menu, `exit` request or `WM_ENDSESSION`): dispose the server, remove the icon, destroy the window, release the mutex.
- GC settings in the csproj: `PublishAot` true, `InvariantGlobalization` false (the languages need cultures), `OptimizationPreference Size`, `<RuntimeHostConfigurationOption Include="System.GC.Gen0Size" Value="1048576" />` (verify it takes effect under NativeAOT; if not, use `GCgen0size` the way NativeAOT documents it, and record which in the report), `System.GC.ConserveMemory` 5, `System.GC.Concurrent` false.

**Strings (keys and exact copy, en / es / pt):**

| Key | en | es | pt |
|---|---|---|---|
| `Tray_Open` | Open Clearloft | Abrir Clearloft | Abrir o Clearloft |
| `Tray_StartWithWindows` | Start with Windows | Iniciar con Windows | Iniciar com o Windows |
| `Tray_CheckForUpdates` | Check for updates | Buscar actualizaciones | Procurar atualizações |
| `Tray_UpdateTo` | Update to {0} | Actualizar a {0} | Atualizar para {0} |
| `Tray_Exit` | Exit | Salir | Sair |
| `Notice_UpdateTitle` | Clearloft {0} is available | Clearloft {0} está disponible | O Clearloft {0} está disponível |
| `Notice_UpdateText` | Click to see what's new and update. | Haz clic para ver las novedades y actualizar. | Clica para ver as novidades e atualizar. |

- [ ] **Step 1: Write the failing tests** — the testable part is the request handling and the menu model, not Win32:

```csharp
[Fact] public void Update_status_reports_the_last_found_version()   // host status with AvailableVersion "0.2.0" → updateStatus response Ok, AvailableVersion "0.2.0", ProtocolVersion 1
[Fact] public void Exit_is_acknowledged()                           // exit → Ok true (the window message is posted through an injectable Action)
[Fact] public void An_unknown_command_is_refused()                  // "nope" → Ok false, Error not null
[Fact] public void The_menu_shows_update_only_when_one_was_found()  // BuildMenu(status without update) has no Tray_UpdateTo item; with "0.2.0" it has "Update to 0.2.0" (en)
[Fact] public void The_new_strings_exist_in_every_language()        // each key above resolves (not "[key]") in en, es, pt
```

To make this testable, put the request handling and the menu model in `internal sealed class AgentState` (the status record, `IAgentRequestHandler.Handle`, `IReadOnlyList<TrayMenuItem> BuildMenu(bool startWithWindows, bool checkForUpdates)`, and an injected `Action requestExit`), and let `AgentHost` wire it to Win32. The tests target `AgentState`.

- [ ] **Step 2: Run to verify they fail** — `--filter-class Clearloft.Tests.AgentHostTests`.
- [ ] **Step 3: Implement `AgentState`, then the Win32 host.**
- [ ] **Step 4: Run to verify they pass**, then the full suite.
- [ ] **Step 5: Publish and check AOT** — `dotnet publish src/Clearloft.Agent/Clearloft.Agent.csproj -c Release -r win-x64 -o artifacts/agent-test`, Expected: 0 warnings.
- [ ] **Step 6: Manual checks** (write the results in the report):
  1. Start `artifacts/agent-test/Clearloft.Agent.exe` (copy `src/Clearloft.App/Assets/Clearloft.ico` to `artifacts/agent-test/Assets/` first): the icon appears; the menu shows the items in order, in the Windows language.
  2. Start it a second time: no second icon; the second process exits.
  3. Restart Explorer (`Stop-Process -Name explorer`; Windows restarts it): the icon comes back.
  4. "Start with Windows": the Run value appears and disappears (`reg query HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v Clearloft`).
  5. Exit from the menu: the icon goes away and the process ends.
- [ ] **Step 7: Commit** — `Add the tray agent`.

---

### Task 7: The window starts the agent and asks it for updates

**Files:**
- Create: `src/Clearloft.App/Services/AgentLauncher.cs`
- Modify: `src/Clearloft.App/Services/UpdateService.cs`, `src/Clearloft.App/App.xaml.cs` (DI + start), `src/Clearloft.App/Clearloft.App.csproj` (reference Contracts)
- Test: `tests/Clearloft.Tests/AgentPipeTests.cs` (one more test, see Step 1)

**Interfaces:**
- Consumes: `AgentClient`, `AgentInstance`, `AgentProtocol` (Tasks 1–3), `IUpdateChecker` (Task 4).
- Produces:
  - `public interface IAgentLauncher { Task EnsureRunningAsync(); Task<bool> StopAsync(); }` and `public sealed class AgentLauncher : IAgentLauncher` — `EnsureRunningAsync`: only for an installed copy (`IUpdateService.IsInstalled`) and when `Clearloft.Agent.exe` exists next to `Clearloft.exe`; if `AgentInstance.IsRunning()` is false, start it (`Process.Start` is fine in the window); if it runs but `hello` reports an older `ProtocolVersion`, send `exit`, wait (`AgentInstance.WaitForExitAsync(5 s)`), and start the new one. `StopAsync`: send `exit`, then `WaitForExitAsync(5 s)`; returns true when no agent remains.
  - `VelopackUpdateService.CheckAsync`: first `AgentClient.SendAsync(updateStatus)`; when the reply is Ok and `LastUpdateCheckUtc` is not null, return its `AvailableVersion` without a network call; otherwise check as today. `DownloadAndRestartAsync`: call `IAgentLauncher.StopAsync()` before `ApplyUpdatesAndRestart` (the download itself still calls `CheckForUpdatesAsync` when `_pending` is null).
  - `App.OnLaunched`: `_ = launcher.EnsureRunningAsync()` before `main.Updates.CheckAsync()`; wrap in try/catch → `CrashLog.Write`, never block the window.

- [ ] **Step 1: Write the failing test** — `The_client_reports_an_older_protocol_version` (server replies ProtocolVersion 0 → `SendAsync` returns the response with `ProtocolVersion == 0`, so the launcher can decide). The launcher itself is checked manually in Task 9.
- [ ] **Step 2–4:** run (fail), implement, run (pass), full suite.
- [ ] **Step 5: Commit** — `Start the agent from the window and ask it for updates`.

---

### Task 8: Uninstall, installer and CI

**Files:**
- Modify: `src/Clearloft.App/Program.cs` (Velopack hooks), `build-installer.ps1`, `.github/workflows/ci.yml`, `run.ps1` (no change unless needed), `README.md`, `CHANGELOG.md`
**Behaviour:**
- `Program.Main`: `VelopackApp.Build().OnBeforeUninstallFastCallback(_ => { stop the agent (AgentClient exit + AgentInstance.WaitForExitAsync(5 s), synchronously with GetAwaiter().GetResult()); new AgentStartup(new CurrentUserRunKey(), agentPath).Disable(); delete %LOCALAPPDATA%\Clearloft\agent.json }).Run();` — every step in try/catch: an uninstall must never fail because of the agent.
- `build-installer.ps1`: after publishing the app, publish `src/Clearloft.Agent/Clearloft.Agent.csproj` with `--configuration Release --runtime $Runtime -p:PublishAot=true --output $publishDir` (same folder), so `Clearloft.Agent.exe` is in the Velopack package. Fail the script on a non-zero exit code (existing `Invoke-Step`).
- `ci.yml`: a step after Test: `dotnet publish src/Clearloft.Agent/Clearloft.Agent.csproj -c Release -r win-x64 -p:PublishAot=true -o artifacts/agent` (proves the AOT build and its 0 warnings in CI; `TreatWarningsAsErrors` applies).
- `README.md`: a short "Runs in the notification area" paragraph (what the agent does in this version: update notices; memory history for the coming Memory view; Start with Windows is off by default; Exit from the tray menu). `CHANGELOG.md` under Unreleased → Added: "Clearloft keeps a small helper in the notification area (`Clearloft.Agent.exe`, about 15–20 MB). It checks for updates every 6 hours and shows a notice. Start with Windows can be turned on from its menu."

- [ ] **Step 1: Implement** the hook, the script and CI changes, and the docs. Run the full suite.
- [ ] **Step 2:** run `.\build-installer.ps1 -Version 0.2.0-test -SkipTests`; Expected: success, and `artifacts\publish\win-x64\Clearloft.Agent.exe` exists.
- [ ] **Step 3: Commit** — `Ship the agent in the installer and build it in CI`.

---

### Task 9: End-to-end checks and the memory budget

No new code unless a check fails (then fix in the owning task's files and say so).

- [ ] **Step 1: Update end to end** — install `0.2.0-test` from Task 8 (`artifacts\releases\Clearloft-win-Setup.exe`); build `0.2.1-test` into the same releases folder; set `CLEARLOFT_UPDATE_SOURCE` to that folder; start Clearloft. Expected: the agent starts; within its first check it shows the "Clearloft 0.2.1-test is available" notice; the window shows the update bar without its own network call; "Update and restart" stops the agent, updates, restarts the window, and the window starts the new agent (`hello` reports the new version).
- [ ] **Step 2: Uninstall** — uninstall from Windows Settings. Expected: no agent process, no `Clearloft` Run value, no `agent.json`.
- [ ] **Step 3: Memory budget** — measure the published agent's private bytes (Task Manager "Memory (private working set)" is not it: use `Get-Process Clearloft.Agent | Select PrivateMemorySize64`) at 5 and 30 minutes with the normal 60 s timer, and after 10 minutes with `CLEARLOFT_AGENT_SAMPLE_SECONDS=2`. Expected: ≤ 20 MB in every case; write the numbers in the PR description, and say whether the ≤ 15 MB target was met.
- [ ] **Step 4: Commit** any fixes; push the branch; open the PR to `main`.

---

## Outcome and items carried to part 3

Built as planned, with these changes from the reviews (all in this branch):
- "Start with Windows" uses the per-user Run key, not a scheduled task (no admin rights needed).
- An elevated window never starts the agent, and the agent exits at once if it is started elevated.
- `hello` and `exit` are served for any protocol version, so a future window can always stop an older agent.
- A freshly started agent reports no update-check result until its own check finishes; the window trusts the agent only when that check is less than 6 hours old.
- The update notice is remembered as shown only when Windows really showed it; otherwise it waits for the tray icon to come back.
- Memory: GC gen0 1 MiB (through `--runtimeopt`), compacting GC after each update check and hourly, NLS instead of ICU, leak analysis every 10 minutes.

Measured on a portable copy with the real GitHub source: 19.24 MB private at 10 minutes, 19.80 MB at 30 minutes. The 20 MB limit is met; the 15 MB target is not.

For part 3 (the Memory view) to pick up:
- Bring the agent under 20 MB with the 2 s sampling that the open view needs (measured 22.45 MB before the trims), and toward 15 MB. About 3 MB arrive with the first sample: look at PDH and the process list first; then cache group keys and names per (process id, create time).
- Measure once past 24 hours of history.
- Not verified on this machine (it would touch the real install): the "Update and restart" click with the agent running, the click on the update notice, and a real uninstall. Check them before the next release.
- Velopack's own handling of processes running from the app folder during an update was not verified; the window stops the agent first anyway.
- Smaller items deferred from the reviews: atomic save of `agent.json`; tests for malformed pipe requests and for the uninstall hook; splitting `AgentHost.cs` (about 500 lines); the 250 ms exit delay (the real fix is a reply write not tied to the server's stop token).
