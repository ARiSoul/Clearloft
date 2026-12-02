using System.Collections.ObjectModel;
using Clearloft.App.Services;
using Clearloft.Core;
using Clearloft.Core.Lists;
using Clearloft.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Clearloft.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    /// <summary>A tree with more visible rows than this is re-sorted off the UI thread.</summary>
    private const int LargeTreeRows = 20_000;

    private readonly IDiskScanner _scanner;
    private readonly IDriveService _driveService;
    private readonly IFolderPicker _folderPicker;
    private readonly ISettingsStore _settings;
    private readonly IShellService _shell;
    private readonly int _startupLanguageIndex;
    private string? _currentPath;

    /// <summary>The folders that show their children, kept across a re-sort.</summary>
    private readonly HashSet<DirectoryNode> _expanded = [];

    /// <summary>The root of the last finished scan, or null.</summary>
    private DirectoryNode? _root;

    /// <summary>Changes on every change of the tree rows, so a background re-sort knows when it is out of date.</summary>
    private int _treeVersion;

    private CancellationTokenSource? _rebuildCts;
    private CancellationTokenSource? _searchCts;
    private List<FolderMatch> _folderMatches = [];
    private readonly FilteredList<LargestFileViewModel> _visibleFiles = new();
    private string _fileQuery = string.Empty;

    public MainViewModel(
        IDiskScanner scanner,
        IDriveService driveService,
        IFolderPicker folderPicker,
        ISettingsStore settings,
        IShellService shell,
        CleanupViewModel cleanup,
        OperationViewModel operation,
        ItemActionsViewModel itemActions,
        TreemapViewModel treemap,
        UpdateViewModel updates)
    {
        _scanner = scanner;
        _driveService = driveService;
        _folderPicker = folderPicker;
        _settings = settings;
        _shell = shell;
        Cleanup = cleanup;
        Operation = operation;
        ItemActions = itemActions;
        Treemap = treemap;
        Updates = updates;
        Operation.Completed += OnOperationCompleted;

        Rows = [];
        FolderSort = new SortState(FolderOrder.OnDisk, SortDirection.Descending);
        FolderQuery = string.Empty;
        FolderSearchSummary = string.Empty;
        FileSort = new SortState(FileColumn.OnDisk, SortDirection.Descending);
        FileSearchSummary = string.Empty;

        Title = Loc.Get("Main_ChooseDrive");
        Status = Loc.Get("Main_Hint");

        string? language = settings.Load().Language;
        _startupLanguageIndex = Math.Max(0, Languages.ToList().FindIndex(o => o.Code == language));
        SelectedLanguageIndex = _startupLanguageIndex;
    }

    /// <summary>Raised when the Folders search box must be emptied (a reveal, a new scan).</summary>
    public event Action? FolderSearchClearRequested;

    /// <summary>Raised when the Largest files search box must be emptied (a new scan).</summary>
    public event Action? FileSearchClearRequested;

    /// <summary>
    /// Raised when the Folders list must select a row and scroll it into view. The flag is true for a reveal from the
    /// search, where the row also takes the keyboard focus; false for the selection kept across a sort.
    /// </summary>
    public event Action<TreeRowViewModel, bool>? FolderRowRevealRequested;

    /// <summary>Raised on the UI thread when a start asks to open the Memory view on an app id.</summary>
    public event Action<string>? MemoryRequested;

    /// <summary>
    /// The app id of the last Memory request that the window has not shown yet, or null. The first launch
    /// asks before the window has loaded, so the window takes it when it is ready.
    /// </summary>
    public string? PendingMemoryAppId { get; private set; }

    /// <summary>Asks the window to show the Memory view on this app id.</summary>
    public void RequestMemory(string appId)
    {
        PendingMemoryAppId = appId;
        MemoryRequested?.Invoke(appId);
    }

    /// <summary>Returns the pending Memory request and clears it, so the window shows it once.</summary>
    public string? TakePendingMemoryAppId()
    {
        string? appId = PendingMemoryAppId;
        PendingMemoryAppId = null;
        return appId;
    }

    public CleanupViewModel Cleanup { get; }

    /// <summary>The running file operation (cleanup or item action) and its result.</summary>
    public OperationViewModel Operation { get; }

    public ItemActionsViewModel ItemActions { get; }

    public TreemapViewModel Treemap { get; }

    public UpdateViewModel Updates { get; }

    public bool IsElevated => _shell.IsElevated;

    public bool CanRestartAsAdministrator => !_shell.IsElevated;

    public ObservableCollection<DriveItemViewModel> Drives { get; } = [];

    /// <summary>The visible rows of the folder tree. A re-sort swaps in a new collection.</summary>
    [ObservableProperty]
    public partial ObservableCollection<TreeRowViewModel> Rows { get; private set; }

    /// <summary>The row selected in the Folders list. The window keeps it up to date.</summary>
    public TreeRowViewModel? SelectedFolderRow { get; set; }

    /// <summary>The sort of the folder tree and of the search results. Kept for the session.</summary>
    [ObservableProperty]
    public partial SortState FolderSort { get; private set; }

    /// <summary>The folders found by the Folders search, in <see cref="FolderSort"/>.</summary>
    public ObservableCollection<FolderResultViewModel> FolderResults { get; } = [];

    /// <summary>The query of the active Folders search, or empty.</summary>
    [ObservableProperty]
    public partial string FolderQuery { get; private set; }

    /// <summary>True while a query of 3 characters or more replaces the tree with the result list.</summary>
    [ObservableProperty]
    public partial bool IsFolderSearchActive { get; private set; }

    [ObservableProperty]
    public partial bool IsFolderSearchRunning { get; private set; }

    /// <summary>The number of results, or the no-match text, above the result list.</summary>
    [ObservableProperty]
    public partial string FolderSearchSummary { get; private set; }

    /// <summary>The Folders search runs only on a finished scan: the scan builds the tree on another thread.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FolderSearchToolTip))]
    public partial bool CanSearchFolders { get; private set; }

    public string? FolderSearchToolTip => CanSearchFolders ? null : Loc.Get("Search_AfterScan");

    /// <summary>All the largest files of the last scan, in scan order. The list shows <see cref="VisibleLargestFiles"/>.</summary>
    public ObservableCollection<LargestFileViewModel> LargestFiles { get; } = [];

    /// <summary>The largest files that match the search, in <see cref="FileSort"/>.</summary>
    public ObservableCollection<LargestFileViewModel> VisibleLargestFiles => _visibleFiles.Items;

    /// <summary>The sort of the Largest files list. Kept for the session.</summary>
    [ObservableProperty]
    public partial SortState FileSort { get; private set; }

    /// <summary>The no-match text of the Largest files list, or empty.</summary>
    [ObservableProperty]
    public partial string FileSearchSummary { get; private set; }

    public IReadOnlyList<LanguageOption> Languages { get; } = AppLanguages.Options();

    [ObservableProperty]
    public partial string Title { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanFolderCommand))]
    public partial bool IsScanning { get; set; }

    [ObservableProperty]
    public partial int SelectedLanguageIndex { get; set; }

    [ObservableProperty]
    public partial bool IsRestartNeeded { get; set; }

    partial void OnIsScanningChanged(bool value) => CanSearchFolders = !value && _root is not null;

    partial void OnSelectedLanguageIndexChanged(int value)
    {
        if (value < 0 || value >= Languages.Count)
        {
            return;
        }

        _settings.Save(_settings.Load() with { Language = Languages[value].Code });
        IsRestartNeeded = value != _startupLanguageIndex;
    }

    [RelayCommand]
    private void Restart() => _shell.RestartApp(ScanArguments());

    /// <summary>Restarts as administrator, and scans the current folder again there.</summary>
    [RelayCommand]
    private void RestartAsAdministrator() => _shell.RestartAsAdministrator(ScanArguments());

    private string[] ScanArguments() => _currentPath is null ? [] : [App.ScanArgument, _currentPath];

    public void LoadDrives()
    {
        Drives.Clear();
        foreach (DriveSummary drive in _driveService.GetDrives())
        {
            Drives.Add(new DriveItemViewModel(drive));
        }
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task ScanAsync(string? path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        IsScanning = true;
        _currentPath = path;
        ResetFolderTree();
        Rows.Clear();
        LargestFiles.Clear();
        _fileQuery = string.Empty;
        FileSearchClearRequested?.Invoke();
        ApplyFileView();
        Cleanup.Reset();
        Treemap.SetRoot(null);
        Title = path;
        Status = Loc.Get("Main_Preparing");

        // Progress<T> runs the callback on the UI thread, because it is created here.
        var progress = new Progress<ScanProgress>(p => Status = Loc.Format(
            "Main_Progress", p.Files, p.Directories, ByteSize.Format(p.AllocatedBytes), p.Elapsed));

        try
        {
            ScanResult result = await _scanner.ScanAsync(path, progress: progress, cancellationToken: cancellationToken);
            ShowResult(result);
            await Cleanup.AnalyzeAsync(result.Root, result.LargeFiles);
        }
        catch (OperationCanceledException)
        {
            Status = Loc.Get("Main_Cancelled");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = Loc.Format("Main_Failed", ex.Message);
        }
        finally
        {
            IsScanning = false;
            LoadDrives(); // Free space changes after a cleanup.
            MemoryTrim.ReleaseUnused();
        }
    }

    [RelayCommand(CanExecute = nameof(CanScanFolder))]
    private async Task ScanFolderAsync()
    {
        string? path = await _folderPicker.PickFolderAsync();
        if (path is not null && ScanCommand.CanExecute(path))
        {
            await ScanCommand.ExecuteAsync(path);
        }
    }

    private bool CanScanFolder() => !IsScanning;

    /// <summary>After files were removed, scan the same folder again so every total is right.</summary>
    private async void OnOperationCompleted(object? sender, EventArgs e)
    {
        if (_currentPath is not null && ScanCommand.CanExecute(_currentPath))
        {
            await ScanCommand.ExecuteAsync(_currentPath);
        }
    }

    private void ShowResult(ScanResult result)
    {
        DirectoryNode root = result.Root;
        _root = root;
        Title = root.GetFullPath();
        InsertChildRows(root, depth: 0, index: 0);
        Treemap.SetRoot(root);

        foreach (LargestFile file in result.LargestFiles)
        {
            LargestFiles.Add(new LargestFileViewModel(file, ItemActions));
        }

        ApplyFileView();

        ScanStatistics stats = result.Statistics;
        string status = Loc.Format(
            "Main_Done",
            ByteSize.Format(root.TotalAllocatedBytes),
            stats.Files,
            stats.Directories,
            result.Duration.TotalSeconds);

        if (result.Method == ScanMethod.Mft)
        {
            status += " · MFT";
        }

        long unreadable = stats.AccessDeniedDirectories + stats.OtherErrorDirectories;
        if (unreadable > 0)
        {
            status += " · " + Loc.Format("Main_DoneUnreadable", unreadable);
        }

        Status = status;

        // The tree is final here; the Cleanup analysis after it only reads it.
        CanSearchFolders = true;
    }

    private void ToggleRow(TreeRowViewModel row)
    {
        int index = Rows.IndexOf(row);
        if (index < 0 || !row.CanExpand)
        {
            return;
        }

        if (row.IsExpanded)
        {
            // A closed folder shows its children closed when it opens again.
            while (index + 1 < Rows.Count && Rows[index + 1].Depth > row.Depth)
            {
                _expanded.Remove(Rows[index + 1].Node);
                Rows.RemoveAt(index + 1);
            }

            row.IsExpanded = false;
            _expanded.Remove(row.Node);
        }
        else
        {
            InsertChildRows(row.Node, row.Depth + 1, index + 1);
            row.IsExpanded = true;
            _expanded.Add(row.Node);
        }

        _treeVersion++;
    }

    /// <summary>Inserts the subfolders of a node in <see cref="FolderSort"/>, then one row for its own files.</summary>
    private void InsertChildRows(DirectoryNode node, int depth, int index)
    {
        foreach (FolderRowSpec spec in FolderTreeLayout.Children(node, depth, FolderOrder.For(FolderSort)))
        {
            Rows.Insert(index++, TreeRowViewModel.For(spec, ToggleRow, ItemActions));
        }
    }

    /// <summary>The query of the Largest files search box changed. It matches the name and the folder.</summary>
    public void SearchFiles(string? query)
    {
        _fileQuery = query?.Trim() ?? string.Empty;
        ApplyFileView();
    }

    /// <summary>A click on a header of the Largest files list: text sorts ascending first, the rest descending.</summary>
    [RelayCommand]
    private void SortFiles(string? column)
    {
        if (string.IsNullOrEmpty(column))
        {
            return;
        }

        SortDirection first = column == FileColumn.Name ? SortDirection.Ascending : SortDirection.Descending;
        FileSort = FileSort.Toggle(column, first);
        ApplyFileView();
    }

    /// <summary>Shows the files that match the query, all in the current sort.</summary>
    private void ApplyFileView()
    {
        string query = _fileQuery;
        foreach (LargestFileViewModel file in LargestFiles)
        {
            file.MatchQuery = query;
        }

        _visibleFiles.Sync(
            LargestFiles,
            f => TextMatch.Contains(f.Name, query) || TextMatch.Contains(f.Folder, query),
            FileColumn.For(FileSort),
            resort: true);

        FileSearchSummary = query.Length > 0 && LargestFiles.Count > 0 && _visibleFiles.Items.Count == 0
            ? Loc.Get("Search_NoFileMatch")
            : string.Empty;
    }

    /// <summary>A click on a header of the Folders list: text sorts ascending first, numbers descending.</summary>
    [RelayCommand]
    private void SortFolders(string? column)
    {
        if (string.IsNullOrEmpty(column))
        {
            return;
        }

        SortDirection first = column == FolderOrder.Name ? SortDirection.Ascending : SortDirection.Descending;
        FolderSort = FolderSort.Toggle(column, first);
        ShowFolderResults();
        _ = RebuildRowsAsync();
    }

    /// <summary>
    /// Builds the rows again from the root in the new sort, with the same folders open and the same row
    /// selected. A large tree is built off the UI thread, then swapped in.
    /// </summary>
    private async Task RebuildRowsAsync()
    {
        if (_root is not { } root)
        {
            return;
        }

        _rebuildCts?.Cancel();
        var cts = new CancellationTokenSource();
        _rebuildCts = cts;
        try
        {
            while (true)
            {
                IComparer<DirectoryNode> order = FolderOrder.For(FolderSort);
                List<TreeRowViewModel> rows;
                if (Rows.Count <= LargeTreeRows)
                {
                    rows = BuildRows(root, order, _expanded, cts.Token);
                }
                else
                {
                    int version = _treeVersion;
                    var expanded = new HashSet<DirectoryNode>(_expanded);
                    rows = await Task.Run(() => BuildRows(root, order, expanded, cts.Token), cts.Token);
                    if (cts.IsCancellationRequested || root != _root)
                    {
                        return;
                    }

                    if (version != _treeVersion)
                    {
                        continue; // A folder opened or closed meanwhile: build again with it.
                    }
                }

                SwapRows(rows);
                return;
            }
        }
        catch (OperationCanceledException)
        {
            // A newer sort or a new scan took over.
        }
        finally
        {
            if (_rebuildCts == cts)
            {
                _rebuildCts = null;
            }

            cts.Dispose();
        }
    }

    /// <summary>The view models of every visible row. Runs on any thread: it only reads the finished tree.</summary>
    private List<TreeRowViewModel> BuildRows(
        DirectoryNode root, IComparer<DirectoryNode> order, IReadOnlySet<DirectoryNode> expanded, CancellationToken ct)
    {
        List<FolderRowSpec> specs = FolderTreeLayout.Build(root, order, expanded, ct);
        var rows = new List<TreeRowViewModel>(specs.Count);
        foreach (FolderRowSpec spec in specs)
        {
            TreeRowViewModel row = TreeRowViewModel.For(spec, ToggleRow, ItemActions);
            row.IsExpanded = row.CanExpand && expanded.Contains(spec.Node);
            rows.Add(row);
        }

        return rows;
    }

    private void SwapRows(List<TreeRowViewModel> rows)
    {
        TreeRowViewModel? selected = SelectedFolderRow;
        Rows = new ObservableCollection<TreeRowViewModel>(rows);
        _treeVersion++;
        SelectedFolderRow = null;

        TreeRowViewModel? same = selected is null
            ? null
            : rows.Find(r => r.Node == selected.Node && r.IsFilesRow == selected.IsFilesRow);
        if (same is not null)
        {
            SelectedFolderRow = same;
            FolderRowRevealRequested?.Invoke(same, false);
        }
    }

    /// <summary>A new scan: no search, no open folders, no rows. The sort stays.</summary>
    private void ResetFolderTree()
    {
        _rebuildCts?.Cancel();
        EndFolderSearch();
        FolderSearchClearRequested?.Invoke();
        _root = null;
        CanSearchFolders = false;
        _expanded.Clear();
        _treeVersion++;
        SelectedFolderRow = null;
    }

    /// <summary>
    /// The query of the Folders search box changed. Cancels the running search; a query of 3 characters
    /// or more starts a new one in the background.
    /// </summary>
    public void SearchFolders(string? query)
    {
        string text = query?.Trim() ?? string.Empty;
        if (text.Length < FolderSearch.MinQueryLength || _root is not { } root || !CanSearchFolders)
        {
            EndFolderSearch();
            return;
        }

        _ = RunFolderSearchAsync(root, text);
    }

    private async Task RunFolderSearchAsync(DirectoryNode root, string query)
    {
        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;

        FolderQuery = query;
        IsFolderSearchActive = true;
        IsFolderSearchRunning = true;
        _folderMatches = [];
        FolderResults.Clear();
        FolderSearchSummary = string.Empty;
        try
        {
            IReadOnlyList<FolderMatch> found = await Task.Run(() => FolderSearch.Run(root, query, cts.Token), cts.Token);

            // A newer query, a cleared box or a new scan cancels this one: its results never show.
            if (cts.IsCancellationRequested || root != _root)
            {
                return;
            }

            _folderMatches = [.. found];
            IsFolderSearchRunning = false;
            ShowFolderResults();
        }
        catch (OperationCanceledException)
        {
            // A newer query took over.
        }
        finally
        {
            if (_searchCts == cts)
            {
                _searchCts = null;
            }

            cts.Dispose();
        }
    }

    /// <summary>Clears the search: the tree shows again, in the current sort.</summary>
    private void EndFolderSearch()
    {
        _searchCts?.Cancel();
        _searchCts = null;
        _folderMatches = [];
        FolderResults.Clear();
        FolderQuery = string.Empty;
        FolderSearchSummary = string.Empty;
        IsFolderSearchRunning = false;
        IsFolderSearchActive = false;
    }

    /// <summary>Fills the result list from the matches, in <see cref="FolderSort"/>.</summary>
    private void ShowFolderResults()
    {
        if (!IsFolderSearchActive || IsFolderSearchRunning)
        {
            return;
        }

        IComparer<DirectoryNode> order = FolderOrder.For(FolderSort);
        FolderResults.Clear();
        foreach (FolderMatch match in _folderMatches.OrderBy(m => m.Node, order))
        {
            FolderResults.Add(new FolderResultViewModel(match, FolderQuery));
        }

        int count = _folderMatches.Count;
        string summary = count == 0 ? Loc.Get("Search_NoMatch") : Loc.Format("Search_FolderCount", count);
        if (count >= FolderSearch.MaxResults)
        {
            summary += " · " + Loc.Get("Search_FolderLimit");
        }

        FolderSearchSummary = summary;
    }

    /// <summary>
    /// Shows a search result in the tree: clears the search, opens the folders on its path (each as a
    /// normal expand), and selects the folder.
    /// </summary>
    public void RevealFolder(DirectoryNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (_root is not { } root)
        {
            return;
        }

        FolderSearchClearRequested?.Invoke();
        EndFolderSearch();

        var path = new List<DirectoryNode>();
        for (DirectoryNode? n = node; n is not null && n != root; n = n.Parent)
        {
            path.Add(n);
        }

        path.Reverse();
        if (path.Count == 0 || path[0].Parent != root)
        {
            return; // Not a folder of this scan.
        }

        TreeRowViewModel? row = null;
        int start = 0;
        for (int depth = 0; depth < path.Count; depth++)
        {
            int index = FindFolderRow(path[depth], depth, start);
            if (index < 0)
            {
                return;
            }

            row = Rows[index];
            if (depth < path.Count - 1 && !row.IsExpanded)
            {
                ToggleRow(row);
            }

            start = index + 1;
        }

        if (row is not null)
        {
            SelectedFolderRow = row;
            FolderRowRevealRequested?.Invoke(row, true);
        }
    }

    /// <summary>The index of the row of folder <paramref name="node"/> at <paramref name="depth"/>, from <paramref name="start"/> to the end of its parent's rows.</summary>
    private int FindFolderRow(DirectoryNode node, int depth, int start)
    {
        for (int i = start; i < Rows.Count && Rows[i].Depth >= depth; i++)
        {
            if (Rows[i].Depth == depth && !Rows[i].IsFilesRow && Rows[i].Node == node)
            {
                return i;
            }
        }

        return -1;
    }
}
