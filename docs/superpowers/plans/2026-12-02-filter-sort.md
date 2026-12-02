# Filters, search and sorting in the lists — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A search box, quick filters where useful and sortable column headers on four lists — Disk **Folders** (tree sort + a flat search result list), Disk **Largest files**, Memory **Apps** and Memory **Start with Windows** — with the match highlighted, plus the fix for the Folders Name column that disappears at narrow widths.

**Architecture:** The pure logic lives in `Clearloft.Core` and is unit-tested: a culture-aware matcher that returns the match range, a sort state, a `FilteredList<T>` that keeps a visible `ObservableCollection<T>` in step with a source with minimal moves, the folder search walk and the tree comparers. The App adds two small controls (a sortable column header and a debounced search box) and a highlight attached property, then wires each list. The Memory lists keep their in-place sync from the agent and show a filtered, sorted view of it.

**Tech Stack:** .NET 11, WinUI 3 (Windows App SDK 2.7), CommunityToolkit.Mvvm, xUnit v3. No new packages.

**Spec:** `docs/superpowers/specs/2026-12-02-filter-sort-design.md`.

## Global Constraints

- No new NuGet packages. `TreatWarningsAsErrors`; Release build 0 warnings.
- UI-bound code on the UI thread (the 0.1.1 crash); the folder walk and a large tree sort off the UI thread, cancellable.
- Matching: `CultureInfo.CurrentCulture.CompareInfo.IndexOf(text, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace)`; text sorting with `StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase)`; numbers numerically; a missing value (null memory, "not running") sorts last in both directions.
- Debounce: **300 ms** after the last key (`SearchBox.Delay`). Folders search needs **3** characters (`FolderSearch.MinQueryLength`) and shows at most **500** results (`FolderSearch.MaxResults`), the largest by on-disk size; it matches the raw `DirectoryNode.Name` only, never the root, never the "N files" rows or the decorated error text; it runs only after a scan has finished.
- Esc in a search box clears it. Clearing restores the full list and the current sort.
- Sort: a click on a header sorts by that column (text ascending, numbers descending on the first click), a second click reverses it; one sorted column per list; kept for the session, not saved.
- Folders tree sort: children re-sorted **inside every parent**; expanded folders stay expanded; the "N files" row is always the **last** row of its folder; default On disk, descending; "% of parent" sorts as On disk.
- Memory lists: the default sort keeps today's order (Apps: the agent's order at every sample; Start with Windows: the agent's order). With any other sort, existing rows keep their place between samples and values update in place; only new rows are placed by the sort, and the whole list re-sorts when the user changes the sort or the filter (no row moves under the mouse at a 2 s refresh).
- The Folders Name column has `MinWidth="160"` in the header and the row template; at narrow widths the "% of parent" bar column (140) is the one that gives way (it collapses below a window width where Name would go under 160).
- Strings exactly as in the Task 2 table, in en, es and pt (pt-PT with "tu"); `LocalizationTests` must pass.
- The memory agent and the pipe protocol do not change.

## Review Focus

1. **A user types fast in the Folders search on a disk with millions of folders:** each key restarts the 300 ms delay and cancels the running walk; the window never freezes; only the last query's results show. Tests in Task 1 (cancellation) and Task 3 (manual check).
2. **A filter is active and the Memory view refreshes every 2 s:** the filter, the sort, the selection and the scroll stay; a row that stops matching leaves; no row moves under the mouse unless the default live sort is chosen. Tests in Task 1 (`FilteredList`) and Task 5.
3. **Accents and case:** "memoria" finds "Memória", "ONEDRIVE" finds "OneDrive", and the highlight covers the matched characters of the original text (the range can differ in length from the query when combining characters are present). Tests in Task 1.
4. **Sorting the Folders tree with deep folders open:** the same folders stay open, the selected folder stays selected, files rows stay last in their folder. Tests in Task 1 (comparers) and Task 3 (row rebuild).
5. **The window is narrowed to its smallest:** the Folders and Largest files Name columns keep at least 160 px and their text ellipsizes. Manual check in Task 3.

---

### Task 1: The shared logic in Clearloft.Core

**Files:**
- Create: `src/Clearloft.Core/Lists/TextMatch.cs`, `src/Clearloft.Core/Lists/SortState.cs`, `src/Clearloft.Core/Lists/FilteredList.cs`, `src/Clearloft.Core/Lists/FolderSearch.cs`, `src/Clearloft.Core/Lists/FolderOrder.cs`
- Test: `tests/Clearloft.Tests/TextMatchTests.cs`, `SortStateTests.cs`, `FilteredListTests.cs`, `FolderSearchTests.cs`, `FolderOrderTests.cs`

**Interfaces:**
- Produces:
  - `public readonly record struct MatchRange(int Start, int Length);`
  - `public static class TextMatch { static MatchRange? Find(string? text, string? query, CultureInfo? culture = null); static bool Contains(string? text, string? query, CultureInfo? culture = null); }` — blank query → `Contains` true, `Find` null.
  - `public enum SortDirection { Ascending, Descending }` and `public sealed record SortState(string Column, SortDirection Direction) { SortState Toggle(string column, SortDirection firstDirection); }` — same column flips the direction; another column starts with `firstDirection`.
  - `public sealed class FilteredList<T> where T : class { ObservableCollection<T> Items { get; } void Sync(IReadOnlyList<T> source, Func<T, bool> keep, IComparer<T>? order, bool resort); }` — `order` null keeps the source order; `resort` true orders every kept item; `resort` false keeps the relative order of items already in `Items` and inserts new ones at their sorted position (source position when `order` is null). Uses `Move`/`Insert`/`RemoveAt` only (no `Clear`), so a ListView keeps selection and scroll.
  - `public sealed record FolderMatch(DirectoryNode Node, string ParentPath, MatchRange Range);`
  - `public static class FolderSearch { const int MinQueryLength = 3; const int MaxResults = 500; static IReadOnlyList<FolderMatch> Run(DirectoryNode root, string query, CancellationToken ct, CultureInfo? culture = null); }` — iterative depth-first walk, skips the root, keeps the 500 largest by `TotalAllocatedBytes` (a bounded min-heap), returns them largest first; throws `OperationCanceledException` when `ct` is cancelled; checks `ct` at least every 4096 nodes.
  - `public static class FolderOrder { const string OnDisk = "onDisk", Name = "name", Size = "size", Files = "files", Percent = "percent"; static IComparer<DirectoryNode> For(SortState sort, CultureInfo? culture = null); }` — `Percent` = `OnDisk`; ties by name.

- [ ] **Step 1: Write the failing tests**

```csharp
// TextMatchTests
[Fact] public void Case_is_ignored()                      // Find("OneDrive", "onedrive") == (0, 8)
[Fact] public void Accents_are_ignored()                  // Find("Memória", "memoria") == (0, 7)
[Fact] public void The_range_covers_the_original_text()   // Find("Cafe\u0301 Bar", "cafe") → Length 5 (e + combining accent)
[Fact] public void A_blank_query_matches_everything()     // Contains("x", "") true; Find("x", " ") null
[Fact] public void No_match_gives_null()

// SortStateTests
[Fact] public void The_same_column_flips_the_direction()
[Fact] public void Another_column_starts_with_its_first_direction()

// FilteredListTests
[Fact] public void Sync_keeps_the_source_order_without_a_comparer()
[Fact] public void Sync_drops_items_that_stop_matching()
[Fact] public void Resort_orders_every_item()
[Fact] public void Without_resort_existing_items_keep_their_place()   // values change, order kept; a new item goes to its sorted place
[Fact] public void Sync_never_clears_the_collection()                  // CollectionChanged never Reset

// FolderSearchTests (a small DirectoryNode tree built in the test, totals computed)
[Fact] public void It_finds_folders_at_any_depth_with_their_parent_path()
[Fact] public void It_skips_the_root()
[Fact] public void It_keeps_the_500_largest_largest_first()            // 600 matches → 500, the smallest 100 left out
[Fact] public void A_cancelled_search_throws()
[Fact] public void It_matches_without_accents()

// FolderOrderTests
[Fact] public void On_disk_descending_is_the_default_order()
[Fact] public void Name_sorts_with_the_culture_ignoring_case()
[Fact] public void Files_and_size_sort_numerically()
[Fact] public void Percent_sorts_as_on_disk()
```

- [ ] **Step 2–4:** fail, implement, pass, full suite, Release build 0 warnings.
- [ ] **Step 5: Commit** — `Add filtering, sorting and folder search logic`.

---

### Task 2: Search box, sortable header, highlight and strings

**Files:**
- Create: `src/Clearloft.App/Controls/SearchBox.xaml(.cs)`, `src/Clearloft.App/Controls/SortHeader.xaml(.cs)`, `src/Clearloft.App/Controls/Highlight.cs`
- Modify: `src/Clearloft.Localization/Strings.resx`, `Strings.es.resx`, `Strings.pt.resx`
- Test: `tests/Clearloft.Tests/LocalizationTests.cs` (existing)

**Interfaces:**
- Consumes: `MatchRange`, `TextMatch`, `SortState`, `SortDirection` (Task 1).
- Produces:
  - `SearchBox` (UserControl): a `TextBox` with a search glyph and the built-in clear button; `PlaceholderText`; `MinLength` (default 1); `public static readonly TimeSpan Delay = 300 ms`; event `QueryChanged(string query)` raised once, `Delay` after the last key, and at once on Esc (which clears) or on clear; a query shorter than `MinLength` raises with an empty query. Uses one `DispatcherQueueTimer`.
  - `SortHeader` (Button styled as the existing `ColumnHeaderTextStyle` text): `Text`, `Column` (string key), `Sort` (`SortState?`, bound one way), `FirstDirection`, `HorizontalContentAlignment`; shows ▲/▼ when `Sort.Column == Column`; raises `SortRequested(string column)`; `AutomationProperties.Name` = `Sort_Ascending`/`Sort_Descending` formatted with `Text` when sorted, else `Text`.
  - `Highlight.Query` attached property on `TextBlock` (string): when set, finds `TextMatch.Find(Text, Query)` and sets one `TextHighlighter` with the range, background `{ThemeResource SystemFillColorAttentionBackgroundBrush}` (or an accent brush at low opacity that reads in light and dark); clears when no match.

Strings (all three files):

| Key | en | es | pt |
|---|---|---|---|
| `Search_Folders` | Search folders (3 characters or more) | Buscar carpetas (3 caracteres o más) | Pesquisar pastas (3 carateres ou mais) |
| `Search_Files` | Filter files | Filtrar archivos | Filtrar ficheiros |
| `Search_Apps` | Filter apps | Filtrar aplicaciones | Filtrar aplicações |
| `Search_Startup` | Filter apps that start with Windows | Filtrar aplicaciones que se inician con Windows | Filtrar aplicações que arrancam com o Windows |
| `Search_NoMatch` | No match. | Sin coincidencias. | Nenhum resultado. |
| `Search_NoAppMatch` | No app among the 50 largest matches. | Ninguna de las 50 aplicaciones más grandes coincide. | Nenhuma das 50 aplicações maiores corresponde. |
| `Search_NoFileMatch` | No file among the 200 largest matches. | Ninguno de los 200 archivos más grandes coincide. | Nenhum dos 200 ficheiros maiores corresponde. |
| `Search_FolderLimit` | Showing the 500 largest matches. Type more to narrow. | Se muestran las 500 coincidencias más grandes. Escribe más para acotar. | A mostrar os 500 resultados maiores. Escreve mais para restringir. |
| `Search_FolderCount` | {0} folders found | {0} carpetas encontradas | {0} pastas encontradas |
| `Search_AfterScan` | Search is available when the scan ends. | La búsqueda estará disponible al terminar el análisis. | A pesquisa fica disponível quando a análise terminar. |
| `Filter_GrowingOnly` | Growing only | Solo las que crecen | Só as que crescem |
| `Filter_RunningOnly` | Running only | Solo en ejecución | Só as que estão em execução |
| `Filter_OnOnly` | On only | Solo activadas | Só as ligadas |
| `Sort_Ascending` | Sort by {0}, ascending | Ordenar por {0}, ascendente | Ordenar por {0}, ascendente |
| `Sort_Descending` | Sort by {0}, descending | Ordenar por {0}, descendente | Ordenar por {0}, descendente |
| `Memory_Col_Processes` | Processes | Procesos | Processos |
| `Memory_Col_Publisher` | Publisher | Editor | Editor |
| `Col_Path` | Folder | Carpeta | Pasta |

- [ ] **Step 1:** add the strings; `LocalizationTests` passes.
- [ ] **Step 2:** the three controls; Release build 0 warnings.
- [ ] **Step 3: Commit** — `Add the search box, sortable column header and match highlight`.

---

### Task 3: Folders — Name column, tree sort and search

**Files:**
- Modify: `src/Clearloft.App/MainWindow.xaml`, `src/Clearloft.App/MainWindow.xaml.cs`, `src/Clearloft.App/ViewModels/MainViewModel.cs`, `src/Clearloft.App/ViewModels/TreeRowViewModel.cs`
- Create: `src/Clearloft.App/ViewModels/FolderResultViewModel.cs`

**Interfaces:**
- Consumes: Tasks 1–2.
- Produces:
  - Name column fix (Global Constraints) in the Folders header and row template; the same `MinWidth` on the Largest files File column.
  - `TreeRowViewModel` gains raw `long Bytes`, `long FileCount` for sorting.
  - `MainViewModel.FolderSort` (`SortState`, default `onDisk`/Descending) and `SortFoldersCommand(string column)`: `InsertChildRows` orders folder rows with `FolderOrder.For(FolderSort)` and appends the files row last (replaces today's sort that interleaves it); a new sort rebuilds `Rows` from the root, re-expanding every folder that was expanded (tracked by `DirectoryNode` in a `HashSet`) and keeping the selected node. For more than 20 000 visible rows, compute the new row list off the UI thread, then swap.
  - Folders search: a `SearchBox` (`MinLength` 3, `Search_Folders`) above the header, disabled during a scan (tooltip `Search_AfterScan`). `QueryChanged` cancels the previous run and starts `FolderSearch.Run` on a background thread; results go to `ObservableCollection<FolderResultViewModel> FolderResults` (name, parent path, on disk, size, files, `MatchQuery`), sorted by `FolderSort` too; the tree hides and the result list shows while a query of 3+ characters is active; `Search_FolderCount` and, at 500, `Search_FolderLimit` above the list; a progress ring while running.
  - `RevealFolder(DirectoryNode node)`: clears the search, expands the parents on the path to `node` (each a normal expand), selects the row and scrolls it into view (the Folders `ListView` gets `x:Name="FoldersList"`).
  - A new scan clears the search and resets the expanded set (the sort is kept).

- [ ] **Step 1:** Name column fix; check by hand at the window's smallest width.
- [ ] **Step 2:** tree sort with the header (`SortHeader` per column); check: deep folders open, sort by Name, then Files, then back — the same folders stay open and the files row is last.
- [ ] **Step 3:** search, results, reveal; check on a full C:\ scan: type 1–2 letters (nothing), 3 letters (results after ~300 ms), keep typing fast (no freeze), Esc (tree back), click a result (revealed and selected).
- [ ] **Step 4:** full suite, Release build 0 warnings.
- [ ] **Step 5: Commit** — `Sort and search the folders`.

---

### Task 4: Largest files — filter and sort

**Files:**
- Modify: `src/Clearloft.App/MainWindow.xaml`, `src/Clearloft.App/ViewModels/MainViewModel.cs`, `src/Clearloft.App/ViewModels/ItemViewModels.cs`

**Interfaces:**
- Consumes: Tasks 1–2.
- Produces: `LargestFileViewModel` gains `long Bytes`, `long AllocatedBytes`, `DateTime LastWriteTimeUtc`; `MainViewModel` keeps the source list and shows `FilteredList<LargestFileViewModel>.Items`; a `SearchBox` (`Search_Files`) matches name and folder (both highlighted); headers sort File, On disk (default, descending), Size, Modified; `Search_NoFileMatch` when the filter leaves nothing.

- [ ] **Step 1:** implement; check by hand: filter by an extension (".iso"), sort by Modified both ways, Esc.
- [ ] **Step 2:** full suite, Release build 0 warnings.
- [ ] **Step 3: Commit** — `Filter and sort the largest files`.

---

### Task 5: Memory — Apps and Start with Windows

**Files:**
- Modify: `src/Clearloft.App/Views/MemoryView.xaml`, `src/Clearloft.App/Views/MemoryView.xaml.cs`, `src/Clearloft.App/ViewModels/MemoryViewModel.cs`, `src/Clearloft.App/ViewModels/AppMemoryItemViewModel.cs`, `src/Clearloft.App/ViewModels/StartupAppItemViewModel.cs`
- Test: `tests/Clearloft.Tests/StartupAppItemViewModelTests.cs`

**Interfaces:**
- Consumes: Tasks 1–2.
- Produces:
  - `AppMemoryItemViewModel` gains `long PrivateBytes`, `long WorkingSetBytes`, `int ProcessCount`, `string? Path`; `StartupAppItemViewModel` gains `long? PrivateBytes`, `string? Publisher` (UI-free, still linked into the tests).
  - `Apps` and `StartupApps` stay the in-place synced source; the lists bind to `VisibleApps` / `VisibleStartupApps` (`FilteredList<T>.Items`), synced after every `UpdateApps` / `UpdateStartup` with `resort: false`, and with `resort: true` when the user changes the sort, the query or a quick filter. Default sort `null` (source order) for both; the header shows no arrow in that state except a ▼ on Private / Memory now to say it is the default.
  - Apps: `SearchBox` (`Search_Apps`, name and path), `ToggleButton` `Filter_GrowingOnly`, headers Name, Processes (new column, 80), Private, Working set (Trend not sortable); `Search_NoAppMatch`.
  - Start with Windows: `SearchBox` (`Search_Startup`, name and publisher), `Filter_RunningOnly`, `Filter_OnOnly`, headers Name, Publisher (new column 160, publisher moved out of the name cell), Memory now, Starts (on first); `Search_NoMatch`. Part 5 rules stay: a switch change never fires from a refresh, and rows do not move under the mouse.
  - Selection by id (`ApplySelection`) works on the visible list; a selected app filtered out clears the selection bar.

- [ ] **Step 1: Write the failing tests** (StartupAppItemViewModelTests): `Raw_values_follow_the_view` (PrivateBytes, Publisher after `Update`).
- [ ] **Step 2:** implement; check by hand with the agent from a test build: filter "edge", sort by Working set, wait 10 s (rows stay, values change), toggle Growing only; Start with Windows: Running only + On only, sort by Publisher, Esc.
- [ ] **Step 3:** full suite, Release build 0 warnings.
- [ ] **Step 4: Commit** — `Filter and sort the memory lists`.

---

### Task 6: Docs and the hand checks

- [ ] **Step 1: Docs** — `README.md`: a short "Search, filters and sorting" paragraph in the Disk and Memory sections (what each list filters, the 3-character folder search, the 500 / 200 / 50 limits, a click on a column header sorts, a second click reverses). `CHANGELOG.md` Unreleased → Added: "**Search, filters and sorting.** The folders, largest files, apps and startup lists have a search box and sort by any column; the folder search finds any folder on the scanned drive and highlights the match." Unreleased → Fixed: "The Name column of the folders list no longer disappears when the window is narrow."
- [ ] **Step 2: Hand checks for the user in the PR body:** the five Review Focus items as checkboxes.
- [ ] **Step 3: Commit**, push, open the PR.
