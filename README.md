<p align="center">
  <img src="assets/icon/clearloft-256.png" width="112" alt="Clearloft logo" />
</p>

<h1 align="center">Clearloft</h1>

<p align="center">
  <strong>See where your disk space goes, and safely clear what you don't need.</strong><br />
  A fast, lightweight disk usage analyzer for Windows, built with .NET 11 and WinUI 3.
</p>

<p align="center">
  <a href="https://github.com/ARiSoul/Clearloft/actions/workflows/ci.yml"><img src="https://github.com/ARiSoul/Clearloft/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <img src="https://img.shields.io/badge/.NET-11-512BD4" alt=".NET 11" />
  <img src="https://img.shields.io/badge/UI-WinUI%203-0078D4" alt="WinUI 3" />
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D4" alt="Windows 10 and 11" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-green" alt="MIT license" /></a>
</p>

---

## Features

- **Fast scanning.** Reads folders in parallel with `GetFileInformationByHandleEx`, one call per 64 KB buffer of entries. A user profile with 1.6 million files and 313 GB scans in about 4 seconds on an NVMe SSD.
- **Real space on disk.** Shows both the logical size and the space a file really takes on disk (compression, sparse files and cloud placeholders included).
- **Light on memory.** The tree stores folders only, with each folder's name and totals, never full paths or individual files.
- **Folder tree and largest files.** A virtualized, sortable tree of folders by space on disk, plus a list of the largest files.
- **Cleanup suggestions.** A rule catalog finds caches, temporary files and build output, and tells you how risky each group is:

  | Risk | Meaning | Examples |
  |---|---|---|
  | **Safe** | Rebuilt on demand by its owner | `%TEMP%`, browser caches, npm/pip/NuGet HTTP caches, `node_modules`, `bin`/`obj`, `target`, `__pycache__` |
  | **Review** | Often safe, but look first | Downloads, global NuGet packages, Gradle caches, `Windows.old`, Docker data |
  | **Protected** | Never delete by hand: Clearloft explains the right tool | `WinSxS`, `C:\Windows\Installer`, `Program Files`, `System32` |

- **Safe by design.**
  - Clearloft never deletes anything on its own. You choose each folder.
  - It sends folders to the **Recycle Bin**, and Windows warns you if an item is too large to recycle.
  - Protected folders cannot be selected at all.
  - It never follows junctions or symbolic links, and never opens files, so OneDrive placeholders are not downloaded.
- **Modern UI.** Windows 11 look with Mica, light and dark themes.

## Requirements

- Windows 10 version 1809 or later, or Windows 11 (x64 or ARM64)
- To build: [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)

## Getting started

```powershell
git clone https://github.com/ARiSoul/Clearloft.git
cd Clearloft
dotnet build Clearloft.slnx
dotnet run --project src/Clearloft.App
```

Run the tests:

```powershell
dotnet test --solution Clearloft.slnx
```

> [!NOTE]
> Clone into a short path, such as `C:\src\Clearloft`. The WinUI XAML compiler fails when build paths are longer than 260 characters.

## How to use

1. Click a drive on the left, or choose **Analisar pasta…** to scan one folder.
2. Open the **Pastas** tab to explore the folder tree. Click a chevron, or double-click a row, to expand it.
3. Open **Maiores ficheiros** to see the largest files.
4. Open **Limpeza** to see the cleanup suggestions. Select folders, then choose **Enviar para a Reciclagem**.
5. Empty the Recycle Bin to free the space.

> [!IMPORTANT]
> Without administrator rights, some system folders show as *sem acesso* (no access), and their size is not counted.

The user interface is currently in European Portuguese.

## Architecture

```
Clearloft.slnx
├─ src/
│  ├─ Clearloft.Core       Domain model (folder tree, scan results) and interfaces. No dependencies.
│  ├─ Clearloft.Scanning   Win32 scanner and drive list.
│  ├─ Clearloft.Cleanup    Rule catalog, analyzer and Recycle Bin service.
│  └─ Clearloft.App        WinUI 3 app: views, view models (MVVM), composition root.
├─ tests/
│  └─ Clearloft.Tests      xUnit v3 tests on real temporary folders and fake trees.
└─ assets/icon/            Icon sources (SVG) and the script that builds the .ico.
```

- Dependencies point inward: `App → Cleanup, Scanning → Core`.
- The scanner runs on background threads, reports progress through `IProgress<T>`, and stops with a `CancellationToken`.
- Each folder node is written only by the worker that reads it, so the tree needs no locks.
- The view models do not reference XAML types. Dependency injection wires everything in `App.xaml.cs`.

## Cleanup rules

The rules live in [`src/Clearloft.Cleanup/rules.json`](src/Clearloft.Cleanup/rules.json). The file ships next to the executable, so you can edit it without rebuilding. Clearloft reads it again at every analysis.

```jsonc
{
  "id": "node-modules",
  "name": "Dependências de projetos Node.js (node_modules)",
  "description": "Pacotes instalados por projeto. O comando npm install volta a criá-los.",
  "risk": "Safe",                       // Safe | Review | Protected
  "action": "RecycleFolder",            // RecycleContents | RecycleFolder | Manual
  "folderNames": [ "node_modules" ],    // or "paths": [ "%LOCALAPPDATA%\\npm-cache" ]
  "requiresAll": [ "package.json" ],    // files that must exist next to the folder
  "requiresAny": [ "package-lock.json", "yarn.lock", "pnpm-lock.yaml" ]
}
```

- `paths` expand environment variables. A `*` segment matches any one folder.
- `folderNames` rules never look inside `folderRulesExcludeUnder` (Windows, Program Files, AppData, …), because installed apps ship their own `node_modules` and `bin` folders.
- The loader rejects unsafe rules: for example, a protected rule that is not `Manual`, or a generic name such as `bin` without a project-file requirement.

## Roadmap

- [ ] MFT scanner for NTFS (whole drive in seconds, as administrator), with hard links counted once
- [ ] "Restart as administrator" for complete scans
- [ ] Treemap view
- [ ] Installer and automatic updates with [Velopack](https://velopack.io)
- [ ] English UI and localization
- [ ] Rule for old, unused large files

## Contributing

Issues and pull requests are welcome. Before you open a pull request, run `dotnet build` and `dotnet test` with no warnings. The build treats warnings as errors.

To change the icon, edit the SVG files in `assets/icon/`, then run `python assets/icon/build_icon.py` (needs Microsoft Edge and Pillow).

## License

[MIT](LICENSE)
