# Refresh and follow folders — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The Disk view can refresh the whole scan, refresh one folder, and follow one folder live, without losing the user's place.

**Architecture:** `Clearloft.Core` gets the logic that needs no UI: replace a part of the tree, find folders again by path, read one folder, and the follow loop. A follow view model without UI types is linked into the tests. `MainViewModel` uses these for three actions. A refresh swaps the rows and restores the scroll; a follow updates the rows in place.

**Tech Stack:** .NET 11, WinUI 3, CommunityToolkit.Mvvm, xUnit v3. No new packages.

**Spec:** `docs/superpowers/specs/2026-12-09-refresh-follow-design.md`

## Global Constraints

- No new NuGet packages. Release build with 0 warnings.
- The tree changes only on the UI thread, and never while a background task (search, row rebuild, cleanup analysis) reads it: the change waits for the task.
- No agent, pipe or protocol change.
- No read follows junctions or symbolic links, or opens a file.
- Follow wait: `max(2 s, 5 × last read)`, from the end of one read to the start of the next.
- The comparison of a follow starts from its first successful read, not from the old scan.
- During a follow, rows keep their order. They sort again when it stops, on a refresh, or on a header click.
- One followed folder at a time. Nothing about it is saved.
- Strings exactly as in the table in Task 2, in en, es and pt (pt-PT with "tu").
- Comments and documents in the project's plain English style.

## Review Focus

1. **The user deletes a folder while a refresh runs** (the old results stay usable): the running refresh may have read it already. It is cancelled and starts again after the operation. Task 3.
2. **The drive is unplugged, or the folder is briefly locked, during a follow:** the folder is not removed from the tree as if it were deleted; the follow keeps trying. Tests in Task 2.
3. **A menu is open, or a search is active, when a follow read arrives:** the menu stays open and acts on the same path; the results do not clear. Task 5.
4. **Two folders whose names differ only in case** (a case-sensitive directory): each one finds itself again. Test in Task 1.
5. **A follow runs for an hour:** memory stays flat, because replaced nodes are released. Measured in Task 6.

---

### Task 1: Change the tree and find folders again

**Files:**
- Create: `src/Clearloft.Core/TreeEditor.cs`, `src/Clearloft.Core/TreePath.cs`
- Modify: `src/Clearloft.Core/DirectoryNode.cs`
- Test: `tests/Clearloft.Tests/TreeEditorTests.cs`, `tests/Clearloft.Tests/TreePathTests.cs`

**Interfaces:**
- Produces:
  - `static class TreeEditor { static void Replace(DirectoryNode target, DirectoryNode fresh); static void Remove(DirectoryNode node); }`
    - `Replace`: `fresh` is the root of an aggregated scan. `target` keeps its identity, name and parent, and takes the own files, read error, children and totals of `fresh`. Every ancestor gets new totals and a new child order.
    - `Remove`: takes `node` out of its parent and corrects the ancestors. Throws `InvalidOperationException` for a root.
  - `static class TreePath`
    - `static DirectoryNode? Find(DirectoryNode root, string fullPath)`: null when the path is not in the tree.
    - `static DirectoryNode? Locate(DirectoryNode root, DirectoryNode old)`: the folder with the same path below `root`.
    - `static DirectoryNode Nearest(DirectoryNode root, DirectoryNode old)`: the same folder, or its nearest ancestor that exists; at worst `root`.
    - `static HashSet<DirectoryNode> LocateAll(DirectoryNode root, IEnumerable<DirectoryNode> old)`: drops folders that no longer exist.
  - Names match by ordinal first, then by ordinal ignoring case.

`DirectoryNode.Parent` gets an `internal set`. A changed child array is a **new** array that is sorted before it is assigned. `LocateAll` reads the children of each parent once (a name lookup per parent), so 20,000 open folders do not cause a quadratic search.

- [ ] **Step 1: Write the failing tests**

```csharp
// TreeEditorTests: root C:\ > a (10) > a1 (100), a2 (50); root > b (120)
Replace_takes_the_new_content_and_corrects_every_ancestor()
    // fresh "C:\a": own 5, a2 (50), a3 (1) → a.TotalAllocatedBytes == 56, root == 176, a3.Parent == a
    // file and folder counts are correct too; root.Children order is now ["b", "a"]
Replace_of_the_root_keeps_the_root_object()
Replace_clears_an_old_read_error()
Remove_takes_the_folder_out_and_corrects_every_ancestor()   // remove a1 → a == 60, root == 180
Remove_of_the_root_throws()
A_replaced_tree_equals_a_full_scan()
    // TempTree: scan, change files under one folder, scan that folder, Replace;
    // compare path, totals, counts and child order of every node with a new full scan
A_detached_folder_still_gives_its_path()                     // old a1.GetFullPath() == @"C:\a\a1" after Replace

// TreePathTests
Find_walks_from_a_drive_root_and_from_a_folder_root()        // @"C:\" and @"D:\Photos"
Find_returns_null_outside_the_tree()                         // @"C:\PhotosOld" is not below @"C:\Photos"
Locate_prefers_the_exact_case()                              // children "Foo" and "foo": each finds itself
Nearest_goes_up_to_the_first_folder_that_exists()
LocateAll_drops_the_folders_that_are_gone()
```

- [ ] **Step 2: Run them.** `dotnet test --solution Clearloft.slnx --filter-class "*TreeEditorTests" --filter-class "*TreePathTests"`. Expected: build errors, the types do not exist.
- [ ] **Step 3: Implement** the members above.
- [ ] **Step 4: Run the same command.** Expected: PASS.
- [ ] **Step 5: Commit** `Replace a part of the scan tree and find folders by path`.

---

### Task 2: Read one folder and follow it

**Files:**
- Create: `src/Clearloft.Core/FolderReader.cs`, `src/Clearloft.Core/FolderFollow.cs`, `src/Clearloft.App/ViewModels/FollowViewModel.cs`
- Modify: `src/Clearloft.Localization/Strings.resx`, `Strings.es.resx`, `Strings.pt.resx`, `tests/Clearloft.Tests/Clearloft.Tests.csproj` (link `FollowViewModel.cs`)
- Test: `tests/Clearloft.Tests/FolderReaderTests.cs`, `FolderFollowTests.cs`, `FollowViewModelTests.cs`

**Interfaces:**
- Consumes: `IDiskScanner`.
- Produces:
  - `enum FolderReadOutcome { Updated, Removed, Unreadable }`
  - `sealed record FolderRead(FolderReadOutcome Outcome, DirectoryNode? Fresh)`; `Fresh` is set only for `Updated`.
  - `static class FolderReader { static Task<FolderRead> ReadAsync(IDiskScanner scanner, string path, CancellationToken ct); }`
    - Scans with `LargestFilesCount = 0` and `LargeFilesCount = 0`.
    - `Removed` only when the folder is missing **and** its parent folder exists. A missing parent, an `IOException`, an `UnauthorizedAccessException`, or a read error on the folder itself gives `Unreadable`. Cancellation throws.
  - `[Flags] enum FollowPause { None = 0, Hidden = 1, Busy = 2 }`
  - `sealed class FolderFollow(TimeProvider time, Func<CancellationToken, Task<FolderReadOutcome>> read)`
    - `static TimeSpan NextDelay(TimeSpan lastRead)`
    - `Task RunAsync(CancellationToken ct)`: reads at once, then in a loop; returns after `Removed`.
    - `void SetPaused(FollowPause reason, bool paused)`: a pause cancels the running read; when no reason is left, it reads at once.
  - `sealed partial class FollowViewModel : ObservableObject`: `bool IsVisible`, `bool IsRunning`, `string? Path`, `string Title`, `string Text`, `string ButtonText`, `IRelayCommand StopCommand`, `event Action? Stopped`, `void Start(string path)`, `void Report(long allocatedBytes, DateTimeOffset now)`, `void ReportUnreadable(DateTimeOffset now)`, `void ReportRemoved()`.
    - The first `Report` sets the baseline and its time. Times use the short time format of the current culture.
    - After `ReportRemoved`, the bar stays with **Close** until the user closes it.

`read` applies its result to the tree on the UI thread before it returns; `FolderFollow` keeps the caller's context (no `ConfigureAwait(false)`). Tests use a small manual `TimeProvider` written in the test project.

**Strings**

| Key | en | es | pt |
|---|---|---|---|
| `Refresh_Button` | Refresh | Actualizar | Atualizar |
| `Refresh_ToolTip` | Scan again and keep your place (F5) | Analizar de nuevo sin perder tu posición (F5) | Analisar de novo sem perderes o teu sítio (F5) |
| `Refresh_Folder` | Refresh this folder | Actualizar esta carpeta | Atualizar esta pasta |
| `Refresh_Running` | Refreshing · {0} | Actualizando · {0} | A atualizar · {0} |
| `Refresh_Cancelled` | Refresh cancelled. These are the results from before. | Actualización cancelada. Estos son los resultados anteriores. | Atualização cancelada. Estes são os resultados anteriores. |
| `Refresh_Failed` | Could not refresh: {0} These are the results from before. | No se pudo actualizar: {0} Estos son los resultados anteriores. | Não foi possível atualizar: {0} Estes são os resultados anteriores. |
| `Refresh_FolderReading` | Reading {0}… | Leyendo {0}… | A ler {0}… |
| `Refresh_FolderDone` | {0} refreshed · {1} on disk | {0} actualizada · {1} en disco | {0} atualizada · {1} em disco |
| `Refresh_FolderRemoved` | {0} no longer exists. | {0} ya no existe. | {0} já não existe. |
| `Refresh_FolderUnreadable` | Could not read {0}. Its old numbers stay. | No se pudo leer {0}. Se mantienen sus valores anteriores. | Não foi possível ler {0}. Os valores anteriores mantêm-se. |
| `Refresh_ListOutdated` | Some folders were refreshed after this list was made. Choose Refresh to update it. | Algunas carpetas se actualizaron después de crear esta lista. Elige Actualizar para ponerla al día. | Algumas pastas foram atualizadas depois de esta lista ser criada. Escolhe Atualizar para a pores em dia. |
| `Follow_Folder` | Follow this folder | Seguir esta carpeta | Seguir esta pasta |
| `Follow_Title` | Following: {0} | Siguiendo: {0} | A seguir: {0} |
| `Follow_Reading` | Reading the folder… | Leyendo la carpeta… | A ler a pasta… |
| `Follow_Less` | {0} on disk · {1} less since {2} | {0} en disco · {1} menos desde las {2} | {0} em disco · menos {1} desde as {2} |
| `Follow_More` | {0} on disk · {1} more since {2} | {0} en disco · {1} más desde las {2} | {0} em disco · mais {1} desde as {2} |
| `Follow_Same` | {0} on disk · no change since {1} | {0} en disco · sin cambios desde las {1} | {0} em disco · sem alterações desde as {1} |
| `Follow_Unreadable` | Could not read the folder at {0}. Clearloft keeps trying. | No se pudo leer la carpeta a las {0}. Clearloft lo sigue intentando. | Não foi possível ler a pasta às {0}. O Clearloft continua a tentar. |
| `Follow_Removed` | The folder no longer exists. | La carpeta ya no existe. | A pasta já não existe. |
| `Follow_Stop` | Stop | Parar | Parar |
| `Follow_Close` | Close | Cerrar | Fechar |

- [ ] **Step 1: Write the failing tests**

```csharp
// FolderReaderTests (TempTree, Win32DiskScanner; a fake scanner for the errors)
A_folder_is_read_with_its_totals()
A_deleted_folder_is_removed()
A_folder_with_a_missing_parent_is_unreadable()
A_read_error_on_the_folder_is_unreadable()     // fake root with ReadError AccessDenied
An_io_error_is_unreadable()
A_cancelled_read_throws()

// FolderFollowTests
The_wait_is_two_seconds_or_five_times_the_read()   // 0 → 2 s; 400 ms → 2 s; 3 s → 15 s
It_reads_at_once_and_then_after_the_wait()
A_pause_cancels_the_read_and_a_resume_reads_at_once()
Two_pause_reasons_must_both_end()
It_ends_when_the_folder_is_removed()
It_keeps_trying_when_the_folder_is_unreadable()

// FollowViewModelTests (culture en-US)
The_first_report_is_the_baseline()      // → Follow_Same
Less_more_and_no_change_show_the_difference()
An_unreadable_read_keeps_the_baseline()
A_removed_folder_stays_visible_until_closed()
A_new_start_forgets_the_old_baseline()
```

- [ ] **Step 2: Run** the three classes with `--filter-class`. Expected: build errors.
- [ ] **Step 3: Implement**, and add the strings.
- [ ] **Step 4: Run** the three classes and `*LocalizationTests`. Expected: PASS.
- [ ] **Step 5: Commit** `Read one folder again and follow it`.

---

### Task 3: Refresh everything

**Files:**
- Modify: `src/Clearloft.App/ViewModels/MainViewModel.cs`, `TreemapViewModel.cs`, `src/Clearloft.App/MainWindow.xaml`, `MainWindow.xaml.cs`, `App.xaml.cs`

**Interfaces:**
- Consumes: `TreePath.*`.
- Produces:
  - `sealed record ScanRequest(string Path, bool KeepPlace = false)`, the new parameter of `ScanCommand`. All callers change.
  - `MainViewModel.RefreshCommand` (can run when there is a result, and no scan or file operation runs), `bool IsRefreshing`, `bool HasResult`.
  - `event Action? FolderRowsReplacing` and `event Action? FolderRowsReplaced`: the window saves and restores the vertical offset of `FoldersList` around them.
  - `TreemapViewModel.ReplaceRoot(DirectoryNode root)`: keeps the folder shown, through `TreePath.Nearest`.

Behaviour:
- With `KeepPlace`, nothing is cleared before the scan. `IsScanning` and `IsRefreshing` are both true, so the ring and **Cancel** show. `CanSearchFolders` stays true during a refresh. The progress text goes through `Refresh_Running`.
- On success: wait for the running search and row rebuild, set the new root, map `_expanded` with `LocateAll` and the selection with `Locate`, build the rows, swap them, restore the offset, run the active folder search again, fill Largest files with the same query and sort, call `ReplaceRoot`, and then run the cleanup analysis.
- On cancel or failure: keep all results, with `Refresh_Cancelled` or `Refresh_Failed`.
- `SwapRows` scrolls to the selected row only after a sort, not after a refresh.
- `OnOperationCompleted` asks for a refresh with `KeepPlace`. If a scan or refresh runs, it cancels it and starts the refresh when it has ended. A new scan that had no result yet starts again as a new scan.
- **Refresh** is at the right of the title, hidden while a scan or operation shows its progress there. **F5** is a `KeyboardAccelerator` on `DiskContent`, so it does nothing in the Memory view.

- [ ] **Step 1: Implement** the behaviour above.
- [ ] **Step 2: Build and test.** `dotnet build Clearloft.slnx -c Release` gives 0 warnings; `dotnet test --solution Clearloft.slnx` passes.
- [ ] **Step 3: Commit** `Refresh the scan and keep the user's place`.

The controller checks in the app, on the demo tree: F5 in each tab; folders open three levels deep, scrolled and selected; with a search; a cancelled refresh; a deletion during a refresh.

---

### Task 4: Refresh this folder

**Files:**
- Modify: `src/Clearloft.App/ViewModels/ItemActionsViewModel.cs`, `MainViewModel.cs`, `TreeRowViewModel.cs`, `TreemapViewModel.cs`, `src/Clearloft.App/Controls/TreemapControl.xaml.cs`, `MainWindow.xaml`, `MainWindow.xaml.cs`

**Interfaces:**
- Consumes: `FolderReader.ReadAsync`, `TreeEditor.*`, `TreePath.*`, the events of Task 3.
- Produces:
  - `ItemActionsViewModel.RefreshFolderCommand` (parameter `ItemReference`) and `event Action<string>? RefreshFolderRequested`. Commands carry a **path**, never a node: a menu can stay open while the tree changes.
  - `Task<FolderReadOutcome> MainViewModel.ReadFolderAsync(string path, bool keepOrder, CancellationToken ct)`: reads, waits for the background tasks, checks that the root did not change meanwhile (if it did, the read is discarded), changes the tree, and updates the rows, the search results and the Map. Task 5 calls it with `keepOrder: true`.
  - `bool MainViewModel.AreListsOutdated`: true after a change of one folder, false after a full result.
  - `TreemapViewModel.Refresh()` and `TreemapControl.Refresh()`: draw the same folder again, and hover again the item under the pointer.

Behaviour:
- `Removed` takes the folder out of the tree. For the scanned root, the tree stays and only the status line changes.
- The status line shows `Refresh_FolderReading`, then the text of the outcome.
- **Refresh this folder** shows on folder rows and folder blocks, not on "N files". It is disabled while a scan or operation runs. A second request cancels the first.
- The note `Refresh_ListOutdated` shows at the top of **Largest files** and **Cleanup** when `AreListsOutdated` is true.

- [ ] **Step 1: Implement** the behaviour above.
- [ ] **Step 2: Build and test** as in Task 3.
- [ ] **Step 3: Commit** `Refresh one folder from its menu`.

The controller checks in the app: change, delete and add files in a demo folder, refresh it from Folders and from Map, and compare the totals with a full refresh.

---

### Task 5: Follow this folder

**Files:**
- Create: `src/Clearloft.App/ViewModels/FolderRowSync.cs` (linked into the tests)
- Modify: `TreeRowViewModel.cs`, `FolderResultViewModel.cs`, `ItemViewModels.cs`, `ItemActionsViewModel.cs`, `MainViewModel.cs`, `MainWindow.xaml`, `MainWindow.xaml.cs`, `App.xaml.cs`, `tests/Clearloft.Tests/Clearloft.Tests.csproj`
- Test: `tests/Clearloft.Tests/FolderRowSyncTests.cs`

**Interfaces:**
- Consumes: `FolderFollow`, `FollowViewModel`, `ReadFolderAsync(path, keepOrder: true, ct)`.
- Produces:
  - `static class FolderRowSync { static IComparer<DirectoryNode> KeepOrder(IReadOnlyList<DirectoryNode> shown, IComparer<DirectoryNode> order); static void Apply<T>(ObservableCollection<T> rows, IReadOnlyList<FolderRowSpec> target, Func<T, FolderRowSpec, bool> same, Action<T, FolderRowSpec> update, Func<FolderRowSpec, T> create); }`
    - `KeepOrder`: folders in `shown` keep their relative order; new ones come after them, in `order`.
    - `Apply`: uses only `Insert` and `RemoveAt`. A row that stays is updated, not replaced.
  - `TreeRowViewModel.Update(DirectoryNode node)` and `FolderResultViewModel.Update(DirectoryNode node)`: raise changes only for values that changed. Their bindings in the templates become `Mode=OneWay`.
  - `ItemActionsViewModel.FollowFolderCommand` and `event Action<string>? FollowFolderRequested`; `MainViewModel.Follow` (`FollowViewModel`); `MainViewModel.SetDiskVisible(bool)`.

Behaviour:
- **Follow this folder** shows where **Refresh this folder** shows. The **Refresh** button is a `SplitButton` whose menu offers it for the scanned root, only when the root is not a drive root.
- The bar is a new row between the operation `InfoBar` and the tabs. The path trims with an ellipsis and has a tooltip. The **Stop** button never leaves the window at 960 px.
- `Hidden` pause: the window is minimised or the Memory view is shown. `Busy` pause: a scan, a refresh, a folder refresh or a file operation runs.
- A new scan stops the follow. A full refresh keeps it, with its baseline. Closing the window stops it.
- During a follow, search results stay: their numbers update in place and deleted folders leave. A click on a result finds the folder by path.
- After each read, the free space of the drives is read off the UI thread, and the drive items update in place.
- When the follow stops, the rows sort again as after a header click.

- [ ] **Step 1: Write the failing tests**

```csharp
// FolderRowSyncTests
Shown_folders_keep_their_order_when_their_sizes_change()
New_folders_come_after_the_shown_ones_and_before_the_files_row()
A_removed_folder_takes_its_open_rows_with_it()
Rows_that_stay_are_the_same_objects()
No_change_raises_no_collection_event()
```

- [ ] **Step 2: Run** `--filter-class "*FolderRowSyncTests"`. Expected: build errors.
- [ ] **Step 3: Implement** the behaviour above.
- [ ] **Step 4: Build and run all the tests** as in Task 3. Expected: PASS, 0 warnings.
- [ ] **Step 5: Commit** `Follow a folder and show its space live`.

The controller checks in the app: follow a demo folder while a script deletes files in it; scroll, an open menu and a search during the follow; minimise and restore; the Memory view and back; F5 and a deletion during a follow; delete the followed folder.

---

### Task 6: Documents and measurements

**Files:**
- Modify: `README.md`, `CHANGELOG.md`

- [ ] **Step 1: README.** Describe the three actions under **How to use**, with the OneDrive example, **On disk** as the value to watch, and the hard-link limit after an MFT scan. Add one feature line.
- [ ] **Step 2: CHANGELOG.** Under `## [Unreleased]`: the three actions in **Added**; "a cleanup no longer closes the open folders" in **Changed**.
- [ ] **Step 3: Measure.** Follow a folder with at least 50,000 files for 100 reads. Record private bytes after reads 10 and 100, and the CPU time. Private bytes must not keep growing.
- [ ] **Step 4: Run all the tests** and the Release build.
- [ ] **Step 5: Commit** `Document refresh and follow`.

The user then follows a real OneDrive folder while OneDrive frees its space.
