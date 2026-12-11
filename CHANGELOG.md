# Changelog

All notable changes to Clearloft are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [0.1.9] - 2026-12-11

### Added

- **Theme.** Choose **Light** or **Dark** under **Theme** at the bottom left, or keep **Automatic (system)** to follow Windows. The change applies at once, also to dialogs and the title bar buttons.

## [0.1.8] - 2026-12-10

### Added

- **Refresh.** A **Refresh** button and **F5** in the Disk view read everything again and keep the open folders, selection, scroll position, sort, search and the Map folder. The old results stay until the new ones are ready.
- **Refresh this folder.** In the menu of a folder in **Folders** or **Map**: reads only that folder. **Largest files** and **Cleanup** keep the last full result and say so.
- **Follow this folder.** Reads a folder again every few seconds and shows how much space on disk it gained or freed. It pauses while the window is minimised or the Memory view shows.

### Changed

- A cleanup no longer closes the open folders.

### Fixed

- Deleting a file or folder whose name ends in a dot or a space (for example `twin.`) could delete another one with the same name without the dot (`twin`). Clearloft now deletes the exact item. The Recycle Bin cannot take such an item, so Clearloft leaves it and says to use **Delete permanently**.
- **Show in File Explorer** on such an item could select the other one. Clearloft now opens the folder that holds it.
- Clearloft could remove items through a share on this computer, such as `\\localhost\C$\Windows`, which the checks for protected folders did not see. It now refuses that.

## [0.1.7] - 2026-12-03

### Fixed

- The focus mode switch showed "On" and "Off" in the Windows display language, not in the language chosen in Clearloft.

## [0.1.6] - 2026-12-03

### Added

- **More room for the Memory view's lists.** A divider between the numbers and the lists sets their heights: drag it up to see more apps, double-click it to restore the natural height. A button collapses the top card to its main numbers, the memory bar and a short legend with percentages. Clearloft remembers both choices.

## [0.1.5] - 2026-12-02

### Added

- **How memory works.** An info button next to each number in the Memory view explains it in a few sentences, with a link to a page that explains them all, including why Clearloft has no "free memory" button.
- **Search, filters and sorting.** The folders, largest files, apps and startup lists have a search box and sort by any column; the folder search finds any folder on the scanned drive and highlights the match.
- **Apps that start with Windows.** The Memory view lists the apps that start when you sign in, with the memory they use now and their publisher, and turns them off or on again with the same setting as Task Manager.
- **Focus mode.** Lowers the memory priority of background apps and trims the idle ones, follows the app you switch to, and gives every app its own memory priority back when turned off, at exit and after a crash. The Memory view shows the available memory, the committed memory and the pages read from disk before and a minute after.
- **Restart a leaking app.** The Memory view asks the app to close and starts it again; if it does not close, it offers to end it, with a warning.
- **Memory view.** A Disk | Memory switch. The Memory view shows memory in use, committed memory, kernel pools and the apps that use the most memory, with a 24-hour trend; it flags apps whose memory keeps growing and warns about a growing kernel pool or committed memory near its limit. The helper in the notification area notifies about a leak once a day per app.
- Memory diagnosis library (`Clearloft.Memory`): system and per-app memory, a 24-hour history and leak detection.
- Clearloft keeps a small helper in the notification area (`Clearloft.Agent.exe`, about 18–20 MB). It checks for updates every 6 hours and shows a notice. Start with Windows can be turned on from its menu.

### Changed

- The window has a minimum size (960 × 720), so every list and column fits.
- Clearloft opens one window. Starting it again (from the tray menu, a shortcut or the command line) brings the open window to the front instead of opening another.

### Fixed

- The Name column of the folders list no longer disappears when the window is narrow.

## [0.1.4] - 2026-12-01

### Added

- **Large files not changed in over a year** (a new cleanup rule, risk *Review*). Files of 100 MB or more not modified for more than a year, with their dates, outside Windows, program folders, AppData and OneDrive. Both limits can be changed in `rules.json`, with the new `oldFiles` rule type.
- Both scanners collect the files of 32 MB or more (up to 5,000) with their last write times, for rules that look at files.

## [0.1.3] - 2026-12-01

### Added

- **Release notes.** Each GitHub release now shows its section of this changelog, and the update notice in the app has a **What's new** link to it.

## [0.1.2] - 2026-12-01

### Fixed

- **"Update and restart" closed the app without updating.** The download progress changed the screen from a background thread, which makes WinUI close the app. The update now downloads, applies and restarts. Copies of 0.1.0 and 0.1.1 cannot update themselves: install this version once with `Clearloft-win-Setup.exe`, over the old one.

## [0.1.1] - 2026-12-01

### Added

- Screenshots in the README, made from a demo folder by scripts in `tools/screenshots`.
- `--language` and `--culture` command-line options, which apply to the current run only.

### Changed

- In the treemap, the block of a folder's own files is less grey, so the green-to-red scale shows better.

### Fixed

- A folder with one file showed "[1 files]".

## [0.1.0] - 2026-12-01

The first release.

### Added

- **Installer and automatic updates** with [Velopack](https://velopack.io): `Clearloft-win-Setup.exe` (per-user, no administrator rights), a portable zip, and update packages, built by `build-installer.ps1` and published by a GitHub Actions workflow for every `v*` tag. Installed copies check the GitHub releases at startup and offer to update and restart. The version shows at the bottom left.
- **Treemap view** (the **Map** tab): every folder as a rectangle sized by its space on disk, coloured by its share of the folder shown (light green, yellow at about 1%, dark red for the largest; logarithmic scale, with a legend). Point for the path and size, click to zoom in, path bar and up arrow to go back, right-click for the same actions as the lists. Drawn with Composition, up to 20,000 rectangles.
- **NTFS MFT scanner** ([#3](https://github.com/ARiSoul/Clearloft/pull/3)). As administrator, a whole NTFS drive is scanned by reading the Master File Table directly: 5 to 8 seconds for 2.5 million files, no "access denied", and hard links counted once. A fragmented MFT is supported. Clearloft falls back to the folder scan if the MFT read fails, and the status line shows "MFT" when it used the MFT.
- **Actions on any folder or file** ([#1](https://github.com/ARiSoul/Clearloft/pull/1)): show in File Explorer, copy path, move to the Recycle Bin, delete permanently. Available from a right-click or the **⋯** button.
- **Permanent deletion** ([#1](https://github.com/ARiSoul/Clearloft/pull/1)), behind an "I understand that this cannot be undone" check box.
- **Progress and cancel** for every cleanup ([#1](https://github.com/ARiSoul/Clearloft/pull/1)), with a report of the items that stayed.
- **English, Spanish and Portuguese** interface and cleanup rules ([#1](https://github.com/ARiSoul/Clearloft/pull/1)). Follows the Windows display language, or the language chosen in the app.
- **Restart as administrator** ([#1](https://github.com/ARiSoul/Clearloft/pull/1)), which opens the app again on the same folder.
- **Crash reports** in `%LOCALAPPDATA%\Clearloft\logs` ([#1](https://github.com/ARiSoul/Clearloft/pull/1)).
- **`run.ps1` launcher**: builds only what changed and starts the app ([#1](https://github.com/ARiSoul/Clearloft/pull/1)).
- Folder scan, folder tree, largest files, cleanup suggestions from a rule catalog, Recycle Bin support, original icon, README, MIT license and CI (initial version).

### Changed

- **About 30% less memory after a scan** ([#2](https://github.com/ARiSoul/Clearloft/pull/2)): 330 MB down to 227 MB after a full scan of a 680 GB system drive. Repeated folder names share one string, children are stored in exact-size arrays, and the memory a scan leaves behind goes back to Windows.
- **Cleanups remove items one by one** ([#1](https://github.com/ARiSoul/Clearloft/pull/1)), without Windows dialogs. A file in use no longer blocks the rest.
- After a cleanup, Clearloft scans the folder again, so every total stays right ([#1](https://github.com/ARiSoul/Clearloft/pull/1)).
- The folder picker also works when Clearloft runs as administrator ([#1](https://github.com/ARiSoul/Clearloft/pull/1)).

### Fixed

- **OneDrive folders were skipped** ([#3](https://github.com/ARiSoul/Clearloft/pull/3)). Only junctions and symbolic links are skipped now; folders with other reparse points are read like any folder.
- **Moving many files to the Recycle Bin could hang at 99%** ([#1](https://github.com/ARiSoul/Clearloft/pull/1)), and the cleanup buttons then stayed disabled.

### Security

- A last safety check refuses drive roots, Windows and the main user folders before any deletion, whatever the rules say ([#1](https://github.com/ARiSoul/Clearloft/pull/1)).

[Unreleased]: https://github.com/ARiSoul/Clearloft/compare/v0.1.9...HEAD
[0.1.9]: https://github.com/ARiSoul/Clearloft/compare/v0.1.8...v0.1.9
[0.1.8]: https://github.com/ARiSoul/Clearloft/compare/v0.1.7...v0.1.8
[0.1.7]: https://github.com/ARiSoul/Clearloft/compare/v0.1.6...v0.1.7
[0.1.6]: https://github.com/ARiSoul/Clearloft/compare/v0.1.5...v0.1.6
[0.1.5]: https://github.com/ARiSoul/Clearloft/compare/v0.1.4...v0.1.5
[0.1.4]: https://github.com/ARiSoul/Clearloft/compare/v0.1.3...v0.1.4
[0.1.3]: https://github.com/ARiSoul/Clearloft/compare/v0.1.2...v0.1.3
[0.1.2]: https://github.com/ARiSoul/Clearloft/compare/v0.1.1...v0.1.2
[0.1.1]: https://github.com/ARiSoul/Clearloft/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/ARiSoul/Clearloft/releases/tag/v0.1.0
