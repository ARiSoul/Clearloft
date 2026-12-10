---
name: release
description: Publish a new Clearloft version - bump the version, date the CHANGELOG section, commit "Release x.y.z" on main, push the vX.Y.Z tag, and follow the GitHub release workflow until the installer and the update packages are on the release page. Use this whenever the user asks for a release, a new version, "faz a release 0.1.9", "publica", "lança uma versão", a tag, or wants the merged changes to reach installed copies of Clearloft - even if they do not say "skill" or name the steps.
---

# Clearloft release

A release is two things on `main`: a commit named `Release x.y.z` and a lightweight tag `vx.y.z` on it. Pushing the
tag starts `.github/workflows/release.yml`, which builds the installer with Velopack, uploads it to a GitHub release
named `Clearloft x.y.z`, and puts the CHANGELOG section on the release page. Installed copies of Clearloft update
themselves from that release, so a release reaches real users within hours.

Two repository rules shape the whole procedure:

- **Release commits and tags go straight to `main`** through the repository-admin bypass. Everything else goes through a
  branch and a pull request. Use the bypass only for the release commit and the tag.
- **A pushed `v*` tag cannot be deleted, moved or forced** (ruleset "Protect release tags"). A wrong tag stays wrong. So
  every check happens before the tag is pushed, and a broken release is fixed with a new patch version, never by
  touching the tag.

## 1. Check that main is ready

Run these and stop on any problem, telling the user what is wrong:

```bash
git switch main && git pull --ff-only
git status --short --untracked-files=no   # must be empty: nothing modified or staged
gh pr list --state open                   # work the user may expect in this release
git rev-parse HEAD
gh run list --workflow ci.yml --branch main --limit 5 --json headSha,status,conclusion
```

- The CI run whose `headSha` equals `git rev-parse HEAD` must be `completed` with `success`. The newest run in the list
  can belong to an older commit, so match by commit. If that run is still going, wait for it; if there is none, stop.

- If an open pull request looks like it belongs in this release, ask the user before going on.
- Read the `## [Unreleased]` section of `CHANGELOG.md`. If it is empty, there is nothing to release: say so and stop.
- On this machine `git` does not run from PowerShell (a stray `C:\Windows\system32\git` file is found first). Run git
  commands in Git Bash (the Bash tool).

## 2. Pick the version

Find the previous version, which the CHANGELOG link needs: `git describe --tags --abbrev=0`.

Use the version the user gave. If they gave none, propose the next patch version (the project has used 0.1.x for both
features and fixes so far) and ask. Then check that the tag is free, locally and on GitHub:

```bash
git tag --list "vX.Y.Z"
git ls-remote --tags origin "refs/tags/vX.Y.Z"
```

Both must print nothing.

## 3. Change two files

- `Directory.Build.props`: set `<Version>X.Y.Z</Version>`. The release build takes the version from the tag, but local
  builds read this value, so keep the two equal.
- `CHANGELOG.md`:
  1. Keep the `## [Unreleased]` heading, empty, and add `## [X.Y.Z] - YYYY-MM-DD` (today's date) right below it, so
     the existing entries now sit under the new version.
  2. At the end of the file, change the `[Unreleased]` link to compare from `vX.Y.Z...HEAD`, and add
     `[X.Y.Z]: https://github.com/ARiSoul/Clearloft/compare/vPREVIOUS...vX.Y.Z` above the previous version's link.

Keep the files' line endings (CRLF in this repo). Change nothing else in this commit: entries are written in their own
pull requests, in the Keep a Changelog style the file already uses.

## 4. Check before anything leaves the machine

```powershell
./tools/release/Get-ReleaseNotes.ps1 -Version X.Y.Z -Output "$env:TEMP\release-notes.md"
```

Read the output. It is exactly what users see on the release page and in the update dialog. It must hold the new
entries and nothing from older versions. Then:

```bash
dotnet test tests/Clearloft.Tests -c Release
dotnet build src/Clearloft.App -c Release -p:Platform=x64
```

All tests must pass and the build must show 0 warnings (warnings are errors in this repo). Delete the temporary notes
file afterwards.

## 5. Commit, tag, push

```bash
git add CHANGELOG.md Directory.Build.props
git commit -m "Release X.Y.Z

Co-Authored-By: <the attribution line the session gives>"
```

The tag cannot be undone, so check the commit before it goes:

- `git show --stat HEAD` lists only `CHANGELOG.md` and `Directory.Build.props`, with a few lines each. A count of
  hundreds of lines means the line endings changed: the files must stay CRLF (`file CHANGELOG.md` says "with CRLF line
  terminators"). An edit tool can write LF, and `core.autocrlf` hides it from `git diff`.
- `git diff HEAD~1 -- Directory.Build.props` changes only the `<Version>` line.

Then push `main` first, so the tag never points at a commit GitHub does not have on `main`:

```bash
git push origin main
git fetch origin && test "$(git rev-parse HEAD)" = "$(git rev-parse origin/main)" && echo same
git tag vX.Y.Z
git push origin vX.Y.Z
```

Push the tag only when the check prints `same`. Use a lightweight tag, as all earlier releases do.

## 6. Follow the release workflow

Find the run and wait for it in the background (it takes several minutes; do not poll in the foreground):

```bash
gh run list --workflow release.yml --limit 3 --json databaseId,status,headBranch
gh run watch <id> --exit-status --interval 30
```

Take the run whose `headBranch` is `vX.Y.Z`. Right after the push, GitHub may not list it yet and the newest run is
the previous release: wait a few seconds and list again.

When it ends, check the release page:

```bash
gh release view vX.Y.Z --json url,isDraft,assets,body
```

A good release is not a draft, has the notes from step 4 as its body, and has these assets:
`Clearloft-X.Y.Z-full.nupkg`, `Clearloft-X.Y.Z-delta.nupkg` (missing only for the first release),
`Clearloft-win-Setup.exe`, `Clearloft-win-Portable.zip`, `RELEASES` and `releases.win.json`.

If the workflow failed, read the failed step with `gh run view <id> --log-failed`. Do not re-tag. Fix the cause on a
branch through a pull request, then release the next patch version. Tell the user which version failed and why.

## 7. Report

Tell the user, in their language and reply style: the version, the release link, that installed copies will offer the
update, and anything that did not go as planned. Things this skill does not do, and that need the user's own request:
submitting to winget or any other store, and editing the release page by hand.
