# Contributing to Clearloft

Thank you for helping. This page explains how to build, test and change Clearloft.

## Build and test

You need Windows 10 or 11 and the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0).

```powershell
dotnet build Clearloft.slnx
dotnet test --solution Clearloft.slnx
.\run.ps1                 # build (Release) and start the app
```

- The build treats warnings as errors. A pull request must build with no warnings.
- Clone into a short path, such as `C:\src\Clearloft`. The WinUI XAML compiler fails when build paths are longer than 260 characters.
- Tests use real temporary folders and fake trees. They do not need administrator rights. The MFT scanner is tested with synthetic NTFS records.

## Workflow

1. Create a branch from `main` for one change, for example `feat/treemap` or `fix/onedrive-size`.
2. Add or update tests with the change.
3. Open a pull request to `main`. CI builds and tests on Windows.
4. After the merge, the branch is deleted.

Add a line to [CHANGELOG.md](CHANGELOG.md), under **Unreleased**, for any change a user would notice.

## Release a version

1. Update `CHANGELOG.md`: move the **Unreleased** entries under a new heading, such as `## [0.2.0] - 2026-12-15`.
2. Commit, then tag and push:

   ```powershell
   git tag v0.2.0
   git push origin v0.2.0
   ```

3. The **Release** workflow tests, builds the installer with `build-installer.ps1`, and publishes the GitHub release. The release notes are the version's section of `CHANGELOG.md`, so the workflow fails if that section is missing or empty. Installed copies find the release at their next start, and their update notice links to the notes.

To try the installer locally first: `.\build-installer.ps1 -Version 0.2.0`. The files go to `artifacts\releases`.

### Test an update before you publish it

Build two versions into the same folder, then let the older one update itself from that folder instead of GitHub:

```powershell
.\build-installer.ps1 -Version 0.9.0 -SkipTests
Expand-Archive artifacts\releases\Clearloft-win-Portable.zip -DestinationPath $env:TEMP\clearloft-update-test
.\build-installer.ps1 -Version 0.9.1 -SkipTests
$env:CLEARLOFT_UPDATE_SOURCE = (Resolve-Path artifacts\releases).Path
& $env:TEMP\clearloft-update-test\Clearloft.exe
```

Clearloft offers 0.9.1: choose **Update and restart**, and it opens again on the new version. `CLEARLOFT_UPDATE_SOURCE` only changes where updates come from; without it, Clearloft uses the GitHub releases.

## Code style

- Follow `.editorconfig`: file-scoped namespaces, four spaces, CRLF.
- Keep dependencies pointing inward: `App → Cleanup, Scanning, Localization → Core`. `Core` has no dependencies.
- View models must not reference XAML types. Put small XAML helpers in `Ui.cs`.
- Code, comments and commit messages are in English.

## Add a cleanup rule

1. Add the rule to `src/Clearloft.Cleanup/rules.json`. The comment at the top of the file explains each field.
2. Give `name`, `description` and `advice` in every supported language: `{ "en": "…", "es": "…", "pt": "…" }`.
3. Choose the risk with care:
   - **Safe** only for data that its owner creates again on demand (caches, build output).
   - **Review** for data the user should look at first.
   - **Protected**, with action `Manual` and advice, for anything that must never be deleted by hand.
4. For a `folderNames` rule, add `requiresAll` or `requiresAny` with the project files that must sit next to the folder. The loader refuses generic names such as `bin` without them.
5. Run the tests: one of them loads `rules.json` and checks every rule.

## Add a language

1. Add `Strings.<culture>.resx` next to `src/Clearloft.Localization/Strings.resx`, with every key translated. Keep the placeholders (`{0}`, `{1:N0}`…) exactly as in English.
2. Add the culture to `SatelliteResourceLanguages` in `Clearloft.Localization.csproj`.
3. Add the culture to `AppLanguages.Supported` and `AppLanguages.Options()` in `Loc.cs`, with its name in its own language.
4. Add the culture to `name`, `description` and `advice` of every rule in `rules.json`.
5. Run the tests: they check that every text exists in every language, with the same placeholders.

## Change the icon

Edit the SVG files in `assets/icon/`, then run:

```powershell
python assets/icon/build_icon.py
```

The script needs Microsoft Edge and Pillow. It writes `Clearloft.ico` and the PNG logos.

## Update the screenshots

The README screenshots come from a made-up demo folder, so no real names or paths are published.

```powershell
.\tools\screenshots\New-DemoTree.ps1          # creates C:\Clearloft Demo (about 850 MB)
.\tools\screenshots\Capture-Screenshots.ps1   # writes docs\screenshots\*.png
.\tools\screenshots\New-DemoTree.ps1 -Remove  # deletes the demo folder
```

The capture script starts Clearloft with `--language en --culture en-US`, so the images are in English whatever your settings. The window stays on top for about 20 seconds.

## Report a problem

Open an issue with:

- what you did, what you expected, and what happened;
- your Windows version, and whether Clearloft ran as administrator;
- the newest report from `%LOCALAPPDATA%\Clearloft\logs`, if Clearloft crashed.
