# Filters, search and sorting in the lists — Design

Date: 2026-12-02. Status: approved approach (1); design for review.

## Intent

The user wants a general rule for Clearloft: **every list where it makes sense can be filtered and sorted by any column.** Today no list has a search box, a filter or a sortable column. The lists in scope are:

| Mode | Tab | Today |
|---|---|---|
| Disk | Folders | a tree of folders (name, % of parent, on disk, size, files), sorted by size |
| Disk | Largest files | files (file, on disk, size, modified), sorted by size |
| Memory | Apps | the app groups the agent sends (top 50 by private bytes plus leak suspects) |
| Memory | Start with Windows | the startup entries (name, publisher, memory now, on/off) |

Out of scope, by the user's decision: the Treemap and Cleanup tabs ("does not make sense there"). Also out: the drive list.

The user also reported a bug to fix in the same work: **in the Folders tab, the Name column disappears completely when the window is narrowed** past a certain width.

## Goals

- A search box on each list in scope. The match is highlighted in the results with a background colour.
- Quick filters where they mean something (below).
- Sorting by any visible column: a click on a column header sorts by it, a second click reverses the direction, with an arrow (▲/▼) on the sorted header.
- One shared behaviour, so every list works the same way.
- The Folders search walks the whole scan result in the background and shows a flat result list (user's choice "B").
- The Folders Name column never disappears.

## Non-goals and anti-goals

- No filtering or sorting in the Treemap or Cleanup tabs.
- Not a search over files that the scan did not keep. The scan tree stores only folders and per-folder file totals (`DirectoryNode`), so the Folders search finds **folders**; files are found with the Largest files filter. *(Builder's note: the user expected files too; this is a constraint of the scan model, recorded here and told to the user.)*
- No saved filters or sort orders between runs.
- No new NuGet dependency (approach 1).
- Anti-goal: typing in the Folders search must never freeze the window, even on a disk with millions of folders.
- Anti-goal: a list that refreshes every 2 s (Memory) must not lose the user's filter, sort or scroll position, and a re-sort must not move a row under the mouse between a press and a click (see part 5's ruling on the startup list).

## Approaches considered

1. **A shared component of our own (chosen).** A small class holds the filter text, the quick filters, the sort column and the direction, and applies them to a list. A clickable column-header control with a sort arrow serves every list. The Folders search uses the same component for its result list. No new dependency; same behaviour everywhere; testable without UI.
2. **`AdvancedCollectionView` from the Windows Community Toolkit.** Filtering and sorting exist already, but it is a new dependency, still needs the header control, and does not cover the background Folders search.
3. **A DataGrid control.** Sorting by column is built in, but the Toolkit DataGrid for WinUI 3 is deprecated and every view would be rebuilt around it.

## The design

### Search box behaviour

- Each list in scope gets an `AutoSuggestBox`-style search box (a plain `TextBox` with a search icon and a clear button is enough) above its column headers, with a placeholder such as "Filter apps".
- **Small lists** (Apps, Start with Windows, Largest files — at most a few hundred rows): the filter applies **300 ms after the last key** (named constant), from the first character.
- **Folders**: the search starts only with **at least 3 characters**, **300 ms after the last key** (named constant). A new key cancels the running search. While it runs, a small progress ring shows next to the box.
- Matching: case-insensitive, culture-invariant "contains" on the visible text fields (below). Accents: the match ignores diacritics (so "memoria" finds "Memória"), because the UI has Portuguese and Spanish names. *(Builder's call; drop it if it costs too much.)*
- **Highlight**: the matched part of the name is shown with a background colour (the system accent at low opacity, from a theme resource, so it works in light and dark themes). Only the first match in each field is highlighted.
- Esc in the box clears it. Clearing the box restores the full list, the previous sort and, for Folders, the tree.

### What each list filters and sorts

| List | Search matches | Quick filters | Sortable columns (default first) |
|---|---|---|---|
| Apps | name, path | "Growing only" (has a leak trend) | Private (desc), Name, Working set, Processes |
| Start with Windows | name, publisher | "Running only", "On only" | Memory now (desc, current order), Name, Publisher, Starts (on/off) |
| Largest files | file name, folder path | none | Size on disk (desc), File, Size, Modified |
| Folders results | folder name (path shown) | none | On disk (desc), Name, Size, Files |
| Folders tree | (the search above) | none | On disk (desc), Name, % of parent, Size, Files — inside each parent |

- The Folders **tree** is sortable too (user's decision): a click on Name, % of parent, On disk, Size or Files re-sorts the children **inside every parent**, and the tree stays a tree with the same folders open. "% of parent" sorts as On disk. The synthetic "N files" row of a folder stays the last row of that folder in every sort. The default stays On disk, descending. The flattened row list is rebuilt from the sorted children after each sort (expanded state kept); the sort runs off the UI thread when the tree is large. The same headers sort the search result list while a search shows.
- The Apps list keeps the agent's limit (top 50 by memory plus leak suspects). The filter searches those. Sending every process would raise the agent's memory, which is at its 20 MB limit. The empty-result text says so: "No app in the 50 largest matches."
- Start with Windows keeps part 5's rule: rows change order only when the catalog is re-read or the user picks a sort, never at every 2-second sample.
- Apps: today the list order follows memory at every sample. With a user sort other than the default, rows keep that order; values update in place.

### Folders search

- A background task walks the `DirectoryNode` tree from the scan root (depth-first, iterative), compares each `Name`, and collects up to **500 results** (named constant), largest first by on-disk size. It stops at 500 and says "Showing the first 500 matches; type more to narrow."
- The walk rebuilds a path only for matches (from the parent chain).
- Results show: name (highlighted), the parent path (secondary text, trimmed in the middle), on disk, size, files.
- A click (or Enter) on a result closes the search and reveals that folder in the tree: expands its parents, selects it and scrolls it into view.
- While the search box has 3+ characters, the tree is replaced by the result list; with fewer, the tree shows.
- A new scan clears the search.

### Column headers

- A reusable header control: text, an arrow when sorted, a click toggles; keyboard accessible (Enter/Space), with an accessible name such as "Sort by Size, descending".
- Numbers sort numerically; text sorts with the current culture, ignoring case; missing values (e.g. "Not running") sort last in both directions.
- Sort is kept per list for the session.

### Folders Name column bug

- Today the Name column collapses to zero at narrow widths. The Name column gets a minimum width (for example 160 px), the % column is the first to shrink, and below a narrow width the bar of the % column hides before the name does. The tree, the result list and the Largest files list follow the same rule.

## Constraints

- WinUI 3, CommunityToolkit.Mvvm, .NET 11, `TreatWarningsAsErrors`; no new packages.
- UI-bound changes on the UI thread (the 0.1.1 crash); the Folders walk off the UI thread, with cancellation.
- Three languages (en, es, pt-PT with "tu"); every new string in all three resx files.
- The memory agent does not change (no new protocol, no new data).
- Tests: the filter/sort component, the matcher (case, diacritics, highlight range), the Folders walk (limit, cancellation, order) are unit-tested without UI.

## Left to the builder

- The exact header and search box layout, following the existing column header style (`ColumnHeaderTextStyle`).
- How the highlight is rendered (inline runs in a `TextBlock`, or `TextHighlighter`, which WinUI supports on `TextBlock`).
- The placeholder texts and the empty-result texts (proposed in the plan, in three languages).

## Builder's calls (from the builder check)

- **Folders results and the 500 limit:** the walk keeps the 500 largest matches (on disk). A column sort re-orders those 500; it does not search for, say, the alphabetically first 500. The note "Showing the 500 largest matches; type more to narrow" says so.
- **What the Folders search matches:** the raw `DirectoryNode.Name` only — never the "N files" rows or the decorated text of folders with read errors. The scan root (its name is the full path, such as `C:\`) is not a result.
- **When the Folders search runs:** only after a scan has finished (the box is disabled during a scan), because `DirectoryNode.AddChild` is not thread-safe. A new scan clears the search.
- **Reveal in the tree:** expands only the parents on the path to the result (each one shows its children, as a manual expand does), selects the result and scrolls to it.
- **Apps default order:** the default sort (Private, descending) keeps today's live re-order at every sample. Any other sort keeps rows in place and updates the values.
- **Start with Windows filters:** "Running only" means the entry has a memory value now. Filters run again at each refresh, so a row that stops matching leaves the list.
- **Largest files:** the list holds the scan's 200 largest files (`ScanOptions.LargestFilesCount`). The filter searches those, and the empty-result text says so: "No file among the 200 largest matches."
- **Culture:** matching and text sorting use `CultureInfo.CurrentCulture` (the app's number and date format, from Windows or `--culture`), ignoring case and diacritics.

## Decided with the user

- Folders search shows a flat result list (option B).
- The Folders tree is sortable by any column, inside every parent.
