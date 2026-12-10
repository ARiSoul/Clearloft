# Refresh and follow folders — Design

Date: 2026-12-09. Status: approved by the user on 2026-12-09.

## Intent

The user sees a huge folder (photos in OneDrive), frees its space in OneDrive so that the files stay in the cloud only, and wants to watch the space on disk go down. Today the Disk view has no refresh. The only way is a new scan, which empties the lists, closes every open folder and reads everything again.

## Goals

- **Refresh everything** and keep your place.
- **Refresh one folder** without reading the rest.
- **Follow one folder**: its numbers update by themselves until you stop.

## Non-goals and anti-goals

- No following of more than one folder at a time, and no following across app restarts.
- Clearloft does not free OneDrive space itself.
- No agent, pipe or protocol change.
- Anti-goal: a list that jumps, flickers or loses its scroll position while you read it.
- Anti-goal: a follow that keeps the disk busy.

## Approaches

| Approach | Trade-off |
|---|---|
| A. Refresh everything | Simple, but reads the whole drive to update one folder |
| B. A, plus refresh one folder | Fast, but you must click again and again to watch a change |
| C. B, plus follow one folder | Does what the user described; more work, and reads the disk while on |

The user chose **all three**, which is C.

For the follow, Clearloft reads the folder again at intervals. Change notifications from Windows (`FileSystemWatcher`) were dropped: they can overflow during a large change, and the folder must be read again anyway to get the space on disk.

## Refresh everything

- A **Refresh** button at the right of the title, and **F5** in the Disk view. Both scan the same path again, with the same choice of scanner as a normal scan.
- The old results stay visible and usable until the new ones are ready. The status line shows the progress, and **Cancel** works.
- A cancelled or failed refresh keeps the old results and says so in the status line.
- These stay: open folders, selection, scroll position, sort, search text, and the folder shown in the Map. A folder that no longer exists is dropped; the Map goes to its nearest parent that exists.
- All four tabs get the new data. The Cleanup selection is cleared, as after a scan today.
- The scan after a cleanup or a deletion becomes a refresh, so it keeps your place too.
- A click on a drive, or **Scan folder…**, is still a new scan.

## Refresh this folder

- **Refresh this folder** in the menu of a folder, in Folders and in Map. Not on the "N files" row.
- Clearloft reads only that folder with the folder scanner, replaces its part of the tree, and corrects the totals of every folder above it.
- If the folder no longer exists, it leaves the tree. If it cannot be read (access denied), the old numbers stay. The status line says which of the two happened.
- Folders and Map update. **Largest files** and **Cleanup** keep the data of the last full scan. When the read changed the tree, they show a note: "Some folders were refreshed after this list was made. Choose Refresh to update it."

## Follow this folder

- **Follow this folder** in the same menus. If the scanned root is a folder and not a whole drive, the menu of the **Refresh** button also offers it for the root.
- A bar above the tabs, visible in all of them:

```
Following: C:\Users\…\OneDrive\Photos                    [Stop]
42.3 GB on disk · 18.1 GB less since 15:04
```

- The second line says "less", "more" or "no change". The comparison starts from the **first read of the follow**, not from the old scan, so both numbers come from the same scanner.
- The wait between the end of one read and the start of the next is 2 seconds or 5 times the length of the last read, whichever is longer. A large folder is therefore read less often.
- Each read updates the tree as **Refresh this folder** does, and the free space of the drive.
- Rows change their numbers in place and **keep their order** during a follow. The list sorts again when the follow stops, on a refresh, or on a header click.
- The follow pauses while the window is minimised, the Memory view is shown, or a scan, refresh or file operation runs. It then reads at once and keeps its starting point.
- It stops with **Stop**, on a new scan, when another folder is followed, or when the folder no longer exists (the bar says so).

## Known limits

- The value to watch is **On disk**. **Size** does not go down when OneDrive keeps a file in the cloud only.
- After an MFT scan, a folder refresh uses the folder scanner, which counts every hard link. Folders such as `WinSxS` then show more than before. A full refresh corrects it. The README says this.
- The folder scanner cannot open some folders that the MFT scan sees. After an MFT scan, a folder that holds a subfolder without access can then show less than before. This space was not freed. A full refresh corrects it. The README says this.

## Constraints

- The tree changes only on the UI thread, and never while a background task (search, sort, cleanup analysis) reads it. A task that runs is cancelled and started again, or the change waits for it.
- Nothing follows junctions or symbolic links, and no read opens a file, so OneDrive never downloads anything.
- Every text in en, es and pt (pt-PT with "tu").
- The memory after many follow reads stays flat: replaced parts of the tree are released.

## Tests

- Core: replacing a part of the tree gives the same totals and order as a full scan; a removed folder; the root itself.
- Open folders, selection and Map folder are found again by path, with added, removed and renamed folders.
- Follow: the wait time, pause and resume, the stop reasons, and the "less / more / no change" text, with a fake clock and scanner.
- In the app: scroll position, an open menu during a follow, F5 in each tab, and the memory after 100 reads.
- With the user: one real OneDrive folder, with **Free up space** in File Explorer, to see the follow bar go down. The user already confirmed that the space on disk goes down with each new scan while OneDrive frees the files.

## Left to the builder

- How the part of the tree is replaced, and how rows are updated in place.
- Icons, spacing and the exact layout of the bar and of the **Refresh** menu.
