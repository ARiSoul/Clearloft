<p align="center">
  <img src="assets/icon/clearloft-256.png" width="112" alt="Clearloft logo" />
</p>

<h1 align="center">Clearloft</h1>

<p align="center">
  <strong>See where your disk space and memory go, and safely clear what you don't need.</strong><br />
  A fast, lightweight disk and memory analyzer for Windows, built with .NET 11 and WinUI 3.
</p>

<p align="center">
  <a href="https://github.com/ARiSoul/Clearloft/actions/workflows/ci.yml"><img src="https://github.com/ARiSoul/Clearloft/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <img src="https://img.shields.io/badge/.NET-11-512BD4" alt=".NET 11" />
  <img src="https://img.shields.io/badge/UI-WinUI%203-0078D4" alt="WinUI 3" />
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D4" alt="Windows 10 and 11" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-green" alt="MIT license" /></a>
</p>

<p align="center">
  <img src="docs/screenshots/folders.png" width="900" alt="Clearloft showing a folder tree sorted by space on disk, with drives on the left" />
</p>

---

## Install

Download `Clearloft-win-Setup.exe` from the [latest release](https://github.com/ARiSoul/Clearloft/releases/latest) and run it. It installs for your user only (no administrator rights needed), adds Clearloft to the Start menu and the desktop, and keeps it up to date: when a new release is out, Clearloft offers to update and restart.

Prefer no installation? Download `Clearloft-win-Portable.zip`, unzip it anywhere and run `Clearloft.exe`.

> [!NOTE]
> The installer is not code-signed yet, so Windows SmartScreen may warn you the first time. Choose **More info**, then **Run anyway**.

## Features

- **Fast scanning, two ways.**
  - **As administrator, on a whole NTFS drive:** Clearloft reads the Master File Table directly, in large sequential blocks. It sees every folder (no "access denied") and counts hard links once, so folders such as `WinSxS` show their real size. A 680 GB system drive with 2.5 million files scans in 5 to 8 seconds.
  - **Otherwise:** it reads folders in parallel with `GetFileInformationByHandleEx`, one call per 64 KB buffer of entries.
  - If the MFT read fails for any reason, Clearloft falls back to the folder scan on its own. The status line shows "MFT" when it used the MFT.
- **Real space on disk.** Shows both the logical size and the space a file really takes on disk (compression, sparse files and cloud placeholders included).
- **Light on memory.** The tree stores folders only, with each folder's name and totals, never full paths or individual files. Repeated folder names share one string, and the memory a scan leaves behind goes back to Windows. After scanning a 680 GB system drive with 2.5 million files, the app uses about 230 MB, of which about 140 MB is the empty app itself.
- **Folder tree, map and largest files.** A virtualized tree of folders sorted by space on disk, a treemap that shows every folder as a rectangle sized by its space, and a list of the largest files.
- **Refresh and follow.** Read a drive or one folder again without losing your place, or follow a folder and watch its space on disk change (see [Refresh and follow](#refresh-and-follow)).
- **Actions on any item.** Right-click a folder or file to show it in File Explorer, copy its path, move it to the Recycle Bin or delete it permanently.
- **Cleanup suggestions.** A rule catalog finds caches, temporary files and build output, and tells you how risky each group is:

  | Risk | Meaning | Examples |
  |---|---|---|
  | **Safe** | Rebuilt on demand by its owner | `%TEMP%`, browser caches, npm/pip/NuGet HTTP caches, `node_modules`, `bin`/`obj`, `target`, `__pycache__` |
  | **Review** | Often safe, but look first | Downloads, global NuGet packages, Gradle caches, `Windows.old`, Docker data, large files not changed in over a year |
  | **Protected** | Never delete by hand: Clearloft explains the right tool | `WinSxS`, `C:\Windows\Installer`, `Program Files`, `System32` |

- **Two ways to clean.** Move the selection to the **Recycle Bin**, or **delete it permanently** to free the space at once. Permanent deletion asks you to tick "I understand that this cannot be undone" first.
- **Safe by design.**
  - Clearloft never deletes anything on its own. You choose each folder.
  - Each item is removed on its own. A file in use is skipped, never blocks the rest, and is reported at the end.
  - You see the progress and can cancel at any time.
  - A last safety check refuses drive roots, Windows and your main user folders, whatever the rules say. Cleanup rules can never touch Program Files.
  - Protected folders cannot be selected at all.
  - It never follows junctions or symbolic links, and never opens files during a scan, so OneDrive placeholders are not downloaded. Folders with other reparse points, such as OneDrive, are read like any folder.
  - After a cleanup, Clearloft scans the folder again, so every total stays right.
- **Memory view.** Shows memory in use, committed memory, the kernel pools and the apps that use the most memory, with a 24-hour trend. It flags apps whose memory keeps growing, and an info button next to each number explains what it means (see [Memory](#memory)).
- **Focus mode and Restart.** Focus mode lowers the memory priority of background apps while you work, and undoes it when you turn it off. **Restart** closes and starts again an app whose memory keeps growing.
- **Apps that start with Windows.** Lists them with their memory and publisher, and turns them off or on again with the same setting as Task Manager.
- **Search, filters and sorting.** Every list has a search box and sorts by any column (see [Search, filters and sorting](#search-filters-and-sorting)).
- **English, Spanish and Portuguese.** Follows the Windows display language, or the language you choose in the app.
- **Light or dark.** Follows the Windows color mode, or the theme you choose under **Theme** at the bottom left. The change applies at once.
- **Private.** Clearloft sends no telemetry. Its only network access is the check of this repository's GitHub releases, for installed copies: at startup, and every 6 hours from the helper in the notification area.
- **Modern UI.** Windows 11 look with Mica, light and dark themes.

## Screenshots

| Map | Cleanup | Largest files |
|---|---|---|
| <a href="docs/screenshots/map.png"><img src="docs/screenshots/map.png" alt="Treemap of a folder, coloured from green to dark red by share of space" /></a> | <a href="docs/screenshots/cleanup.png"><img src="docs/screenshots/cleanup.png" alt="Cleanup suggestions grouped by risk, with safe items selected" /></a> | <a href="docs/screenshots/largest-files.png"><img src="docs/screenshots/largest-files.png" alt="The largest files, with their folders and sizes" /></a> |
| Every folder as a rectangle sized by its space on disk. Green is small, dark red is large. | Caches and build output, grouped by risk. Choose what goes, then recycle or delete. | The biggest files, wherever they are. Right-click for actions. |

The screenshots show a made-up demo folder. See [CONTRIBUTING.md](CONTRIBUTING.md#update-the-screenshots) to capture them again.

## Requirements

- Windows 10 version 1809 or later, or Windows 11 (x64 or ARM64)
- To build: [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)
- Optional: administrator rights, for complete and faster scans of whole NTFS drives
- Nothing else: the installer brings its own .NET and Windows App SDK

## Build from source

```powershell
git clone https://github.com/ARiSoul/Clearloft.git
cd Clearloft
.\run.ps1
```

`run.ps1` builds only what changed (Release) and starts the app:

```powershell
.\run.ps1                 # build and start
.\run.ps1 -NoBuild        # start the last build
.\run.ps1 -Admin          # start as administrator
.\run.ps1 -Scan C:\       # start and scan a folder
```

Or use the .NET CLI directly:

```powershell
dotnet build Clearloft.slnx
dotnet run --project src/Clearloft.App
dotnet test --solution Clearloft.slnx
```

> [!NOTE]
> Clone into a short path, such as `C:\src\Clearloft`. The WinUI XAML compiler fails when build paths are longer than 260 characters.

To build the installer yourself:

```powershell
.\build-installer.ps1 -Version 0.1.0   # writes artifacts\releases\Clearloft-win-Setup.exe
```

The tray agent is compiled with NativeAOT, so `-Runtime win-arm64` also needs the Visual Studio C++ build tools for ARM64 (NativeAOT cross-compiles with them). CI builds only x64.

## How to use

1. Click a drive on the left, or choose **Scan folder…** to scan one folder.
2. Open the **Folders** tab to explore the folder tree. Click a chevron, or double-click a row, to expand it.
3. Open **Map** to see the folder as a treemap. The colour shows each rectangle's share of the folder shown, on a logarithmic scale: light green for the smallest, yellow at about 1%, dark red for the largest. Point at a rectangle to see its path and size, click a folder to zoom in, and use the path bar or the up arrow to go back.
4. Open **Largest files** to see the largest files.
5. Right-click any folder or file, in any tab, for its actions. Use the search box above a list to filter it (see [Search, filters and sorting](#search-filters-and-sorting)).
6. Open **Cleanup** to see the suggestions. Select folders, or choose **Select safe items**.
7. Choose **Delete permanently** to free the space at once, or **Move to Recycle Bin** to keep a way back.

> [!TIP]
> For a complete picture of a system drive, choose **Restart as administrator**. Clearloft opens again on the same folder, reads protected folders, and uses the faster MFT scan for whole NTFS drives. Without administrator rights, some system folders show as *no access* and are not counted.

> [!TIP]
> Caches such as `node_modules` hold many thousands of small files. Moving them to the Recycle Bin is slow, and the space stays used until you empty it. Delete them permanently instead: their owners create them again.

Items you pick by hand may be inside Program Files: Clearloft warns you that the program can stop working. To remove a whole program, uninstall it in Windows Settings.

### Refresh and follow

Use these to see a change in space without a new scan. A new scan, from a drive or **Scan folder…**, empties the lists and closes the open folders.

- **Refresh:** choose **Refresh** at the top, or press **F5** in the Disk view. Clearloft reads everything again. It keeps the open folders, the selection, the scroll position, the sort, the search text and the folder shown in **Map**. The old results stay on screen until the new ones are ready. If you cancel, or the refresh fails, you keep the old results.
- **Refresh this folder:** right-click a folder in **Folders** or **Map**, then choose **Refresh this folder**. Clearloft reads only that folder and corrects the totals of the folders above it. **Largest files** and **Cleanup** keep the result of the last full scan. When the folder changed, they show a note that says so. Choose **Refresh** to update them.
- **Follow this folder:** right-click a folder, then choose **Follow this folder**. Clearloft reads the folder again every few seconds. A bar above the tabs shows the space on disk and how much less or more it is since the first read. Choose **Stop** to end it. The follow pauses while the window is minimised or the **Memory** view shows. It also pauses during a scan, a refresh or a file operation. It reads again when the pause ends. You can follow one folder at a time. A new scan ends the follow; **Refresh** keeps it. You cannot follow a whole drive, but you can follow a folder that you scanned: choose it from the menu of the **Refresh** button.

Example: your photos are in OneDrive, and you choose **Free up space** in File Explorer. Follow the folder and watch **On disk** go down. **Size** stays the same, because the files stay in the cloud with their full size.

> [!NOTE]
> After a fast MFT scan, **Refresh this folder** and **Follow this folder** use the folder scan, which counts every hard link. Folders such as `WinSxS` then show more than before. The folder scan also cannot open some folders that the MFT scan sees. A folder that holds a subfolder without access can then show less than before: this space was not freed. Choose **Refresh** to read the whole drive again and correct them.

### Search, filters and sorting

Click a column header to sort a list. Click it again to reverse the order. Press **Esc** in a search box to clear it. Matching ignores case and accents, and the list highlights the match.

- **Folders:** the search starts at 3 characters, 300 ms after the last key. It shows the 500 largest matching folders on the scanned drive. Click a result to reveal it in the tree. The tree sorts by any column inside every parent, and the "N files" row stays last. Files are not in the tree: search them in **Largest files**.
- **Largest files:** filters by name and folder among the 200 largest files.
- **Memory:** the apps list filters by name and path among the 50 largest apps plus the leak suspects. **Growing only** shows only the apps whose memory keeps growing.
- **Start with Windows:** filters by name and publisher. **Running only** and **On only** narrow the list.

The Name column of the Folders list keeps at least 160 px. In a narrow window, the "% of parent" bar hides first.

### Runs in the notification area

An installed Clearloft starts a small helper, `Clearloft.Agent.exe`, in the notification area. In this version it checks for updates every 6 hours and shows a notice when one is ready. It also records the memory history for the Memory view, notifies about an app whose memory keeps growing (once a day per app) and runs focus mode (**Focus mode** in its menu). Turn off its notices with **Notifications** in its menu. **Start with Windows** is off by default: turn it on from the helper's menu. Choose **Exit** from the same menu to close the helper. Uninstalling Clearloft stops the helper and removes its settings.

### Memory

Choose **Memory** in the **Disk | Memory** switch at the top of the window. The Memory view shows:

- Memory in use, committed memory, the kernel pools (paged and non-paged) and compressed memory.
- The apps that use the most memory, by private bytes, with their working set and the number of processes.
- For each app, a trend of the last 24 hours, and a flag on apps whose memory keeps growing.
- A warning when the non-paged kernel pool grows (a driver may be leaking), or when committed memory is near its limit.

<p align="center">
  <img src="docs/screenshots/memory.png" width="800" alt="The Memory view with its card collapsed: memory in use, the memory bar with percentages, and the apps that use the most memory" />
</p>

The numbers refresh every 2 seconds while the view is open. History, trends and leak detection come from the helper in the notification area. Without the helper, the view shows live numbers only.

Click the info button (ⓘ) next to a number to see what it means. **Learn more** opens the page "How memory works", which explains every number, focus mode, **Restart**, and why Clearloft has no "free memory" button.

To give the lists more room, drag the divider between the numbers and the lists up. Double-click the divider to give the numbers their natural height again. The button at the top right of the card collapses it to the main numbers, the memory bar and a short legend with percentages. Clearloft remembers both choices.

The Memory view does not clean or free memory by itself. Two actions change other apps, and only when you ask: **Focus mode** and **Restart**. Both need the helper in the notification area.

**Focus mode** helps the app you use now when memory is short. Turn it on with the **Focus mode** switch in the Memory view, or from the helper's menu in the notification area. While it is on:

- Every app in the background gets a low memory priority, so Windows takes memory from them first.
- An app that stays idle (less than 1 second of CPU time in 5 minutes) has its working set emptied once. It is emptied again only after it was active and became idle again.
- When you switch to another app, that app gets its own priority back, and the app you left goes to the background.
- Windows, the shell, apps of other users and Clearloft itself are never changed. Clearloft cannot change apps that run as administrator: the view lists them.

Turn focus mode off to undo it: every app gets back its own memory priority. The helper also undoes it when it exits. It saves the original priorities in `focus.json` first, so after a crash it undoes them at the next start. To show the effect, the view measures available memory, committed memory and the pages read from disk for 10 seconds before the change, and again one minute after it.

**Restart** is for an app whose memory keeps growing. Select the app and choose **Restart**. Clearloft asks the app to close, as if you closed its windows, so it can ask you to save your work. When the app has closed, Clearloft starts it again. If it does not close within 10 seconds, Clearloft offers **End and restart**: it ends the app and then starts it again. Ending an app loses the work it has not saved, so Clearloft warns you first and asks you to confirm. The new copy starts without the command-line options of the old one. Packaged apps, such as the new Notepad, start again as from the Start menu. Some Microsoft Store apps show their window through a Windows host process (`ApplicationFrameHost`), and Clearloft cannot ask those to close. For them, Clearloft goes straight to **End and restart**. Clearloft does not offer **Restart** for Windows, the shell, Clearloft itself or apps of other users.

The **Start with Windows** tab lists the apps that start when you sign in, with the memory they use now and their publisher. It reads these places:

- The `Run` values in the registry, for your user and for all users (64-bit and 32-bit).
- Your Startup folder and the common Startup folder.
- The scheduled tasks that start at sign-in.

Use the switch in the **Starts** column to turn an app off or on again. Clearloft changes only the setting that Task Manager uses (the `StartupApproved` value of the app), so Task Manager shows the same state, and you can change it in either tool. Clearloft never deletes or edits the entry itself, so you can undo every change with the same switch. The tab needs the helper in the notification area.

- Apps that start for all users show **Needs administrator**. To change them, choose **Restart as administrator** in the note above the list.
- Scheduled tasks are read-only. Change them in Task Scheduler.
- Windows services are not listed.
- Store apps that start through their own setting are not listed.
- Clearloft itself is not listed: use **Start with Windows** in the helper's menu.

### Where Clearloft keeps its files

| What | Where |
|---|---|
| Settings (language, theme, Memory view layout) | `%LOCALAPPDATA%\Clearloft\settings.json` |
| Crash reports | `%LOCALAPPDATA%\Clearloft\logs` |
| Original memory priorities, while focus mode is on | `%LOCALAPPDATA%\Clearloft\focus.json` |
| Cleanup rules | `rules.json`, next to `Clearloft.exe` |
| The installed app | `%LOCALAPPDATA%\Clearloft` (remove it in Windows Settings > Apps) |

## Languages

Clearloft is available in English, Spanish and Portuguese. By default it follows the Windows display language, and uses English for any other language. To change it, pick a language under **Language** at the bottom left, then restart the app.

- Interface texts: `src/Clearloft.Localization/Strings.resx` (English) and `Strings.<culture>.resx`.
- Cleanup rule texts: the `name`, `description` and `advice` fields in `rules.json`, as `{ "en": "…", "es": "…", "pt": "…" }`.
- A test checks that every text exists in every language, with the same placeholders.

To add a language, see [CONTRIBUTING.md](CONTRIBUTING.md#add-a-language).

## Architecture

```
Clearloft.slnx
├─ src/
│  ├─ Clearloft.Core          Domain model (folder tree, scan results) and interfaces. No dependencies.
│  ├─ Clearloft.Scanning      Folder scanner, NTFS MFT scanner (Mft/), automatic choice, drive list.
│  ├─ Clearloft.Cleanup       Rule catalog, analyzer, safety planner, Recycle Bin and permanent deletion.
│  ├─ Clearloft.Localization  Interface texts (English, Spanish, Portuguese) and language selection.
│  ├─ Clearloft.Memory        System and per-app memory, 24-hour history, leak detection, focus mode, startup apps.
│  ├─ Clearloft.Updates       Update check with Velopack, and its schedule.
│  ├─ Clearloft.Agent.Contracts  Messages and client of the helper's named pipe.
│  ├─ Clearloft.Agent         The helper in the notification area (NativeAOT, about 20 MB).
│  └─ Clearloft.App           WinUI 3 app: views, view models (MVVM), composition root.
├─ tests/
│  └─ Clearloft.Tests         xUnit v3 tests on real temporary folders, fake trees and synthetic NTFS records.
└─ assets/icon/               Icon sources (SVG) and the script that builds the .ico.
```

- Dependencies point inward: `App → Cleanup, Scanning, Localization → Core`.
- The app and the helper talk through a named pipe for the current user (`Clearloft.Agent.<SID>`). The helper owns the memory history, focus mode and the changes to startup apps; the app asks it for them.
- Scans run on background threads, report progress through `IProgress<T>`, and stop with a `CancellationToken`.
- The view models do not reference XAML types. Dependency injection wires everything in `App.xaml.cs`.

### Scanning

- `AutoDiskScanner` picks `MftDiskScanner` for a whole NTFS drive when the app runs as administrator, and `Win32DiskScanner` for everything else, or when the MFT read fails.
- **Folder scan:** workers take folders from a shared queue, read each one with one call per 64 KB of entries, and queue its subfolders. Each folder node is written only by the worker that reads it, so the tree needs no locks.
- **MFT scan:** one sequential read of the whole MFT builds a flat index (parent, flags and sizes per record). The tree builder then turns it into folders, counting each file once under its first long name. Only the records of the largest files are read a second time, to get their names, so file names are never kept in memory. A fragmented MFT (with an attribute list) is supported.

### Treemap

- `Squarify` (in `Core`) is the squarified layout of Bruls, Huizing and van Wijk: areas proportional to the space on disk, rectangles kept close to squares.
- `TreemapBuilder` nests folders breadth first, with a header band for names, and stops at 20,000 rectangles or when a rectangle is too small to see.
- `TreemapControl` draws each rectangle as a Composition sprite, so thousands of them stay smooth, and hit-tests the pointer against the layout.

### Cleanup

- `CleanupAnalyzer` applies the rules in `rules.json` to the scanned tree.
- `CleanupPlanner` turns a selection into exact paths and refuses anything unsafe. It is the last check before any deletion.
- `CleanupExecutor` removes the paths one by one, to the Recycle Bin or permanently, with progress and cancel.

## Cleanup rules

The rules live in [`src/Clearloft.Cleanup/rules.json`](src/Clearloft.Cleanup/rules.json). The file ships next to the executable, so you can edit it without rebuilding. Clearloft reads it again at every analysis.

```jsonc
{
  "id": "node-modules",
  "name": { "en": "Node.js project dependencies", "es": "Dependencias de proyectos Node.js", "pt": "Dependências de projetos Node.js" },
  "description": "Packages installed per project. npm install creates them again.",  // a plain string works too
  "risk": "Safe",                       // Safe | Review | Protected
  "action": "RecycleFolder",            // RecycleContents | RecycleFolder | Manual
  "folderNames": [ "node_modules" ],    // or "paths": [ "%LOCALAPPDATA%\\npm-cache" ]
  "requiresAll": [ "package.json" ],    // files that must exist next to the folder
  "requiresAny": [ "package-lock.json", "yarn.lock", "pnpm-lock.yaml" ]
}
```

- `paths` expand environment variables. A `*` segment matches any one folder.
- `folderNames` rules never look inside `folderRulesExcludeUnder` (Windows, Program Files, AppData, …), because installed apps ship their own `node_modules` and `bin` folders.
- An `oldFiles` rule finds **files** instead of folders: at least `minSizeMB`, not modified for `olderThanDays`, outside `folderRulesExcludeUnder` and its own `excludeUnder`, and not matching `excludeNames`. The shipped rule uses 100 MB and one year, and leaves out OneDrive folders, where removing a file also removes it from the cloud.

  ```jsonc
  "action": "RecycleFile",
  "oldFiles": { "minSizeMB": 100, "olderThanDays": 365, "excludeNames": [ "pagefile.sys", "$*" ], "excludeUnder": [ "%OneDrive%" ] }
  ```
- The loader rejects unsafe rules: for example, a protected rule that is not `Manual`, or a generic name such as `bin` without a project-file requirement.

## Roadmap

Done:

- [x] Folder scan, folder tree, largest files and cleanup suggestions
- [x] Recycle Bin and permanent deletion, with progress and cancel
- [x] Actions on any folder or file
- [x] English, Spanish and Portuguese UI
- [x] "Restart as administrator"
- [x] About 30% less memory after a scan
- [x] MFT scanner for NTFS, with hard links counted once
- [x] Treemap view
- [x] Installer and automatic updates with [Velopack](https://velopack.io)
- [x] Rule for old, unused large files
- [x] Memory view, with a 24-hour history and leak detection
- [x] Focus mode and Restart for a leaking app
- [x] Apps that start with Windows
- [x] Search, filters and sorting in every list
- [x] In-app explanation of how memory works
- [x] Refresh a folder or a drive, and follow a folder

Next:

- [ ] Code signing, so SmartScreen does not warn
- [ ] Packaged (Store) apps in the startup list

See [CHANGELOG.md](CHANGELOG.md) for the details of each change.

## Contributing

Issues and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md) for how to build, test, add cleanup rules and add a language.

## License

[MIT](LICENSE)
