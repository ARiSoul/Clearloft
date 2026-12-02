# Memory: diagnosis and optimizer — design

Date: 2026-12-01. Status: draft for approval.

## Intent

Clearloft shows where disk space goes and what is safe to remove. This design extends the same idea
to RAM: show where memory goes, find memory that apps or drivers hold and do not give back, and
offer real, reversible optimizations.

The user asked for it because some apps (and sometimes other causes) seem to keep RAM busy and never
release it. Classic "RAM cleaners" are not the answer: they empty every process and the file cache,
which raises the "free RAM" number and then makes the PC slower while everything reads its pages
back from disk.

The app must stay what it is today: fast, light and honest. A memory optimizer that itself keeps
80 MB in the background, or that shows a better number without a real gain, is a failure.

## Goals

1. **Diagnosis.** Show the memory composition, the apps that use the most memory, apps whose memory
   keeps growing (leaks), and kernel pools that are abnormally large (driver leaks).
2. **Optimizer.** A reversible *focus mode*, and a list of the apps that start with Windows, with the
   option to turn them off.
3. **Watch over time.** Clearloft stays in the notification area (system tray), keeps a history of
   memory use, and notifies the user about a leak.
4. **Measure the effect.** Show what an action changed, in numbers that matter (commit charge, hard
   page faults), not only "free RAM".
5. **Find updates while it runs.** Because the agent is always running, it also looks for a new
   Clearloft release from time to time and tells the user. Today the app looks only once, when the
   window opens, which would almost never happen.

## Non-goals (first version)

- Emptying every process, or the whole standby list, on a timer.
- Changing memory compression, SysMain (Superfetch) or the page file settings. The app may *advise*
  about a small page file (commit near the limit), but does not change it.
- Windows services in the startup list. Turning off a service can break Windows; it is a later step.
- Restarting a leaking app automatically. The app notifies and offers a restart button; the user
  clicks it. (An opt-in automatic restart may come later.)
- Per-tag kernel pool analysis (what poolmon shows). The first version reports pool totals only.
- Downloading or installing an update without the user. The agent only tells; the user starts the
  update. (An opt-in "Download automatically" may come later.)
- A push notice from GitHub. GitHub cannot notify a program on a PC; it would need a server of our
  own that is always on. Checking from time to time is enough.

## Anti-goals

- The background part using more than about 15 MB private memory, or more than a trace of CPU,
  when idle. Measured floor (part 3): the agent cannot reach 15 MB with this design. The runtime,
  the PDH query and a full 24-hour history take about 16–18 MB after a compaction, so the hard
  limit of 20 MB applies in both modes (60-second and 2-second); 15 MB stays a target only.
- Any action that is not reversible or that the user did not start (except the notifications).
- Any change that survives a crash of Clearloft without a way to undo it.
- Making a number look better without a measurable gain.

## Approaches considered

**A. The same process stays in the tray.** Clearloft.exe hides its window and keeps running.
Simplest: one program. But WinUI stays loaded (about 60–100 MB even with the window hidden), and
administrator rights need a UAC prompt each time.

**B. A separate light agent (chosen).** A small `Clearloft.Agent.exe`, without WinUI and compiled
with NativeAOT, owns the tray icon, the sampling, the leak history, focus mode and the notifications.
The WinUI window asks the agent for data when it opens. The per-user Run key starts the agent at sign-in.
Cost: two programs that talk to each other, and the installer and updates must stop and start the
agent. (An earlier idea, an elevated agent started by the task without a UAC prompt, was dropped:
see Constraints.)

**C. A Windows service.** Rejected: a service cannot show a tray icon, so it still needs an agent in
the user session, and it needs an administrator install that Velopack does not do.

The user chose **B**, because the app must stay light: the part that always runs is the part that
counts.

## Decisions made with the user

- Memory is a new area of Clearloft, next to the disk features.
- Clearloft stays in the notification area (tray) to watch memory over time.
- The background part is a separate light agent (approach B).
- Focus mode: lower the memory priority of background apps and empty the working sets of idle apps.
  Everything is reversible.
- The agent runs without administrator rights (see Constraints for why).
- Startup apps: list them with their memory use; turning one off can be undone at any time.
- A leaking app: Clearloft proposes a restart; the user decides.
- Updates: the agent checks for a new release at start, every 6 hours and after the PC wakes from
  sleep, and shows a tray notice. A click opens Clearloft with the existing update bar. The user
  decides when to update. (Decided 2026-12-01.)

## Constraints

- Windows 10 1809+ and Windows 11, x64 and ARM64, unpackaged, installed with Velopack 1.2.161
  (`build-installer.ps1`, `--mainExe Clearloft.exe`).
- .NET 11, `TreatWarningsAsErrors`, central package management, xUnit v3 on Microsoft Testing
  Platform. New packages only from nuget.org.
- Three UI languages (en, es, pt) through `Clearloft.Localization`. The agent's tray menu and
  notifications are localized too, and follow the same language setting.
- **The agent never runs with administrator rights.** Velopack installs per user, in a folder the
  user (and any process of the user) can write. An elevated scheduled task pointing there would let
  any program replace the agent or plant a DLL next to it and run elevated at the next sign-in, with
  no prompt: a silent UAC bypass. So the agent always runs at the user's normal level.
- Without administrator rights, the user's own non-elevated apps can be read
  (`PROCESS_QUERY_LIMITED_INFORMATION`), given a memory priority
  (`SetProcessInformation(ProcessMemoryPriority)`) and trimmed (`EmptyWorkingSet` /
  `SetProcessWorkingSetSizeEx(-1, -1)`, `PROCESS_SET_QUOTA`). The user's own *elevated* processes,
  protected processes, other users' processes and services cannot be changed (integrity levels);
  the agent skips them and the view marks them as "not changed". Reading their memory may also fail;
  they then show without numbers or are grouped as "Other".
- Changing local machine startup entries needs administrator rights. The window does it only when
  the window itself runs as administrator (the existing "Restart as administrator" button).
- The WinUI process must call UI-bound code on the UI thread (`Progress<T>` created on the UI thread,
  or the dispatcher). This caused the `0xc000027b` crash in 0.1.1.

## The design

### Projects

| Project | Kind | Contents |
|---|---|---|
| `src/Clearloft.Memory` | class library, AOT-compatible (`IsAotCompatible`) | Win32 reading of memory and processes, the sample history, leak detection, focus mode logic, startup apps, the agent protocol (messages and JSON source-generated context). No UI. |
| `src/Clearloft.Agent` | WinExe, NativeAOT | Entry point, Win32 message loop, tray icon (`Shell_NotifyIcon`), tray menu, notifications (balloon through `NIF_INFO`, shown as a toast by Windows), named pipe server, scheduled-task registration. |
| `src/Clearloft.App` | existing WinUI app | New Memory area, agent client, starts the agent when it is not running. |
| `tests/Clearloft.Tests` | existing | Tests for `Clearloft.Memory` with fake system readers. |

`Clearloft.Memory` puts every system call behind small interfaces (for example `IMemoryReader`,
`IProcessController`, `IStartupStore`, `IClock`), the same way `ICleanupEnvironment` works today, so
leak detection, focus mode and startup changes are tested without touching the real system.

### What the agent measures

- **System:** physical memory total and available, commit charge and commit limit, kernel paged and
  non-paged pool totals, and, where Windows allows it, the sizes of the standby, modified and free
  lists and the compressed memory (the "Memory Compression" process). Hard page faults per second.
- **Per process:** private bytes (commit), working set, the executable path, the session, whether it
  has a visible window, CPU time (to tell idle apps), and the memory priority.
- **Per app:** processes grouped by executable path (all `chrome.exe` processes together), with the
  totals. The group is what the UI shows and what leak detection follows.
- **Rate:** one sample every 60 s while the Memory view is closed; one every 2 s while it is open.

### Leak detection

- The agent keeps, per app group, a ring buffer of samples: 24 hours at one per minute, for the
  top ~50 apps by private bytes plus any app already flagged. Memory: about 51 × 1440 × 16 bytes,
  about 1.2 MB. History is in memory only; it starts again when the agent starts.
- An app is a **leak suspect** when its private bytes grow steadily: over at least 2 hours, the
  linear trend is positive, it explains most of the variance (R² high), and the total growth is both
  large in absolute terms (for example ≥ 500 MB) and relative (for example ≥ 50 %). The exact
  thresholds are the builder's, tuned on real data and kept as named constants.
- A **driver leak suspect**: the non-paged pool is above an absolute limit (for example 1 GB) or keeps
  growing over hours while no process explains it. The advice is to update drivers and restart
  Windows.
- **Commit near the limit**: commit charge above ~90 % of the commit limit. The advice explains the
  page file.
- A notification goes out once per suspect per day, at most. Notifications can be turned off.
- Notifications are tray balloons (`NIF_INFO`), which Windows shows as toasts. A click while the
  toast is on screen (`NIN_BALLOONUSERCLICK`) opens the Memory view on that app. A click later, from
  the notification centre, does nothing in the first version: real toast activation needs an app ID,
  a Start-menu shortcut and a COM activator. The Memory view always lists the current suspects, so
  nothing is lost.

### Focus mode

Turning it on (from the tray menu or the Memory view):

1. The agent records the current memory priority of each process it changes, in memory and in a
   small file (`%LOCALAPPDATA%\Clearloft\focus.json`), so it can undo the change after a crash.
2. For every process of the current user that is not the active app (and its child processes), not a
   Windows system process, and not on an exclusion list (shell, audio, input, the agent itself,
   anti-virus), the agent sets `MEMORY_PRIORITY_LOW`. The memory priority is the priority of the
   process's pages on the standby list: when those pages leave its working set, Windows reuses them
   before the pages of the active app. It does not by itself make Windows trim those processes.
3. For processes in that set that are idle (no visible foreground window and no CPU time growth for
   the last N minutes), the agent empties the working set. This is where most of the effect comes
   from: their pages move to the standby list at low priority, so the active app keeps its own
   pages and cache.
4. The active app follows the foreground window (`SetWinEventHook(EVENT_SYSTEM_FOREGROUND)`). *(My
   call: it is what "focus" means when the user switches between a game and a chat.)*
   - The app the user switches **to** goes back to its recorded (original) priority at once.
   - The app the user switches **away from** goes back to `MEMORY_PRIORITY_LOW` at once. It is
     trimmed again only after it has been idle for N minutes, never right away.
   - An app started while focus mode is on is left at its default priority until it first loses
     the foreground; it then joins the set like the others.
   - The agent records a process's original priority the first time it changes it, and only then.
   - The agent checks idleness at most once a minute, so it touches each process rarely.

There is no standby list purge. `MemoryPurgeLowPriorityStandbyList` only removes priority-0 pages,
which are rare (the trimmed pages of focus mode are priority 2), and purging the whole list turns
cheap soft faults into hard faults from disk. Both work against the intent.

Turning it off restores every recorded priority and deletes `focus.json`. When the agent starts and
finds `focus.json`, it restores those priorities (for processes still running) before anything else.
Processes the agent cannot open (elevated, protected, other users) are skipped and listed as
"not changed".

The view shows, before and after, the available memory, the commit charge and the system-wide hard
page faults (`Memory\Pages Input/sec`) over the next minute, so the user sees whether it helped.
Windows has no per-process hard-fault counter without administrator rights, so the measure is
system-wide.

### Startup apps

- Sources: the `Run` keys (current user and local machine), the user and common Startup folders, and
  the scheduled tasks with a logon trigger. Services are left out (see Non-goals).
- Enabling and disabling uses the same mechanism as Task Manager (the `StartupApproved` registry
  values), so both tools agree and the change can be undone. Local machine entries need
  administrator rights. Scheduled tasks are shown but changing them is the builder's call (read-only
  is acceptable for the first version).
- Each entry shows the memory its process uses now, when it is running, and the publisher from the
  file's version information.

### Restarting a leaking app

The Memory view offers "Restart" for an app group: the agent asks its windows to close (`WM_CLOSE`),
waits a short time, and starts the app again. If the app does not close, the view says so and
offers to end it, with a warning about unsaved work. Ending a process is never automatic.

- Desktop apps start again from their executable path, at the user's normal level (the agent is
  never elevated). The original command-line arguments are not kept; the view says so.
- Packaged apps (for example the new Teams or WhatsApp) start again through their app ID:
  `GetApplicationUserModelId` on the process, then `IApplicationActivationManager.ActivateApplication`
  (plain COM, no Windows App SDK).
- The agent restarts only an app group it is tracking, by its group ID. It never starts a path
  received from the pipe.

### The agent

- One instance per user session (a named mutex). It starts:
  - at sign-in, when "Start with Windows" is on (default off; a check item in the tray menu). This
    uses the per-user `Run` registry key, which needs no administrator rights and which Task
    Manager can also turn off. *(Changed in the part 2 plan: a scheduled task was only needed for
    the dropped elevated mode.)*
  - from Clearloft.exe when it starts (installed copies) and the agent is not running.
  - never from an elevated Clearloft.exe: the agent would inherit the administrator token. An
    elevated window checks for updates itself, and an agent started elevated exits at once.
- The agent always runs at the user's normal level (see Constraints).
- Tray icon: the Clearloft icon. Menu: Open Clearloft, Focus mode (on/off), Notifications (on/off), Update to x.y.z (only while an update waits),
  Exit. Double-click opens Clearloft.
- Exit really exits (and restores focus mode). Clearloft.exe starts the agent again the next time it
  opens (installed copies, not elevated).
- Settings: its own file, `%LOCALAPPDATA%\Clearloft\agent.json` (start with Windows,
  notifications, update checks, focus exclusions), so the two programs never write the same file. The UI language
  comes from the existing `settings.json` (read only).
- Crashes go to the same crash log folder as the app.

### Talking to the agent

- A named pipe per user session, for example `\\.\pipe\Clearloft.Agent.<user SID>`, with an ACL for
  that user only (it must also work when the window runs as administrator and the agent does not).
- Trust model: the agent runs at the user's normal level, so a request on the pipe can do nothing a
  program of that user could not already do. Even so, requests name only things the agent already
  knows (app group IDs, startup entry IDs), never free paths or command lines.
- Messages: small JSON requests and replies with a source-generated `JsonSerializerContext`
  (AOT-safe), plus a subscription for live samples while the Memory view is open. The protocol has a
  version number; when Clearloft.exe sees an older agent, it asks it to exit and starts the new one.
- The window never does a system change itself: it asks the agent. The window may read a one-off
  snapshot itself (through `Clearloft.Memory`) only to show something while the agent is starting.

### The window

The top of the window gets a switch between **Disk** and **Memory**. Disk is everything that exists
today, unchanged. Memory has these parts (layout is the builder's, in the style of the existing
views):

```
[ Disk | Memory ]                                       Focus mode [ off ]
Memory 13.8 of 16 GB in use        ████████████▓▓▓▓░░░   in use / modified / standby / free
Commit 18.2 of 24.0 GB             Kernel pools: paged 0.6 GB, non-paged 0.3 GB

Apps                     Private   Working set   Trend (24 h)
  Chrome (34)            3.1 GB    2.4 GB        ───────
  Teams                  1.9 GB    0.6 GB        ↗ growing for 6 h   [ Restart ]
  ...

Start with Windows       Memory now   Publisher       [on/off]
  Discord                420 MB       Discord Inc.    on
  ...
```

Items that need administrator rights show it, with the existing administrator button where an
action needs it.

### Installer and updates

- `build-installer.ps1` publishes the agent (NativeAOT, same runtime) into the same publish folder,
  so `Clearloft.Agent.exe` ships next to `Clearloft.exe` in one Velopack package. CI builds it too.
- Before an update or uninstall, the agent must not hold files in the install folder. The builder
  must check what Velopack 1.2.161 does with other processes running from the app folder, and if
  needed stop the agent through the pipe before `ApplyUpdatesAndRestart`, and in the Velopack
  uninstall hook (`VelopackApp.Build().OnBeforeUninstallFastCallback`). On uninstall the agent first
  restores focus mode; then the hook removes the Run value and `agent.json`.
- After an update, Clearloft.exe restarts and starts the new agent (protocol version check above).

### Update checks

- **When:** the agent checks for a newer release when it starts, then every 6 hours, and again
  after the PC resumes from sleep (`WM_POWERBROADCAST` / `PBT_APMRESUMEAUTOMATIC`) if the last check
  is more than 6 hours old. A failed check (no network) waits for the next one; it never shows an
  error.
- **How:** with Velopack, from the same GitHub Releases source as the app today (`GithubSource`, and
  the `CLEARLOFT_UPDATE_SOURCE` override for local testing). One check is one small request; at four
  a day it is far below GitHub's limit of 60 requests an hour without an account. The builder must
  check that the Velopack library works in a NativeAOT build. If it does not, the agent reads
  `releases.win.json` from the latest release's download URL with `HttpClient` and a
  source-generated JSON context, and compares versions itself.
- **Only for an installed copy**, as today: a copy run from a build folder never checks.
- **Notice:** when a version is found that the user has not been told about yet, the agent shows a
  tray notice once ("Clearloft 0.2.0 is available"), with the same balloon mechanism as the leak
  notices. A click while the notice is on screen opens Clearloft with the existing update bar
  ("Update and restart", "What's new"). The tray menu also gets an "Update to 0.2.0" item while an
  update is waiting; it does the same.
- **The window:** when the agent is running, the window asks the agent for the last check result
  instead of checking itself, so there is one check, not two. When the agent is not running, the
  window checks once at start, as today.
- **Applying the update** stays in the window (`DownloadAndRestartAsync`), with the agent stopped
  first, as described in "Installer and updates". The agent never downloads or applies an update
  itself.
- **Setting:** "Check for updates" (on by default) in `agent.json`, shown in the window's settings.
  Off means no network access at all from the agent.
- **Privacy:** this stays the only network access Clearloft makes. The request carries no user data.

### Success measures

- Agent idle: private bytes ≤ 15 MB, average CPU ≤ 0.1 %, measured the same way as the 0.1.x memory
  work. Measured in part 3: 15 MB is not reachable with this design (runtime, PDH and a full 24-hour
  history take about 16–18 MB after a compaction). The limit is 20 MB private bytes, in the 60-second
  mode after 30 minutes and in the 2-second mode after 10 minutes, with a full history.
- Focus mode on a PC under memory pressure (for example a browser with many tabs plus a game):
  fewer system-wide hard page faults per second (`Memory\Pages Input/sec`) while the active app runs;
  measured once by hand and written in the PR.
- Leak detection flags a synthetic leaking test process within its window, and does not flag a
  process with a stable or sawtooth (garbage-collected) pattern; covered by unit tests on sample
  series.

## Left to the builder

- The exact Win32 / NT APIs for each counter, with fallbacks when one is denied (for example PDH
  counters for the standby list without administrator rights).
- The leak thresholds, the idle time N for focus mode, and the exclusion list, as named constants.
- The window layout inside the Memory area, following the existing views and styles.
- The pipe message shapes.
- Whether "Start with Windows" defaults to on at first use or is a first-run choice.
- Whether scheduled tasks in the startup list are read-only in the first version.
- Splitting the work into several PRs (suggested: 1. `Clearloft.Memory` with diagnosis and tests;
  2. the agent, pipe, tray and update checks; 3. the Memory view; 4. focus mode; 5. startup apps; 6. installer and
  update handling).
