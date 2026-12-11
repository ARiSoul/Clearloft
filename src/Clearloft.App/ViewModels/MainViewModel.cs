using System.Collections.ObjectModel;
using Clearloft.App.Services;
using Clearloft.Core;
using Clearloft.Core.Lists;
using Clearloft.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Clearloft.App.ViewModels;

/// <summary>What to scan. <paramref name="KeepPlace"/> makes it a refresh: the old results stay until the new ones are ready.</summary>
public sealed record ScanRequest(string Path, bool KeepPlace = false);

public sealed partial class MainViewModel : ObservableObject
{
    /// <summary>A tree with more visible rows than this is re-sorted off the UI thread.</summary>
    private const int LargeTreeRows = 20_000;

    private readonly IDiskScanner _scanner;
    private readonly DriveListViewModel _drives;
    private readonly IFolderPicker _folderPicker;
    private readonly ISettingsStore _settings;
    private readonly IShellService _shell;
    private readonly int _startupLanguageIndex;
    private readonly ScanRestart<ScanRequest> _scanRestart;
    private string? _currentPath;

    /// <summary>The folders that show their children, kept across a re-sort and a refresh.</summary>
    private HashSet<DirectoryNode> _expanded = [];

    /// <summary>
    /// The tasks that can still read a tree off the UI thread (searches, row builds, the cleanup analysis), also the
    /// cancelled ones that have not ended yet.
    /// </summary>
    private readonly List<Task> _treeReaders = [];

    /// <summary>The root of the last finished scan, or null.</summary>
    private DirectoryNode? _root;

    /// <summary>Changes on every change of the tree rows, so a background re-sort knows when it is out of date.</summary>
    private int _treeVersion;

    private CancellationTokenSource? _rebuildCts;
    private CancellationTokenSource? _searchCts;
    private List<FolderMatch> _folderMatches = [];
    private readonly FilteredList<LargestFileViewModel> _visibleFiles = new();
    private string _fileQuery = string.Empty;

    /// <param name="scanner">Scans a drive or a folder for a new scan and a full refresh.</param>
    /// <param name="readFolder">Reads one folder again. See <see cref="FolderUpdater"/>.</param>
    public MainViewModel(
        IDiskScanner scanner,
        Func<string, string, CancellationToken, Task<FolderRead>> readFolder,
        IDriveService driveService,
        IFolderPicker folderPicker,
        ISettingsStore settings,
        IShellService shell,
        CleanupViewModel cleanup,
        OperationViewModel operation,
        ItemActionsViewModel itemActions,
        TreemapViewModel treemap,
        UpdateViewModel updates,
        FollowViewModel follow)
    {
        _scanner = scanner;
        _drives = new DriveListViewModel(driveService);
        _folderPicker = folderPicker;
        _settings = settings;
        _shell = shell;
        Cleanup = cleanup;
        Operation = operation;
        ItemActions = itemActions;
        Treemap = treemap;
        Updates = updates;
        Follow = follow;
        _scanRestart = new ScanRestart<ScanRequest>(ScanCommand, RescanRequest);
        _folderUpdater = new FolderUpdater(
            readFolder,
            () => _root,
            () => IsScanning || Operation.IsRunning,
            RunningTreeReader);
        _follower = new FolderFollower(follow, TimeProvider.System, ReadFollowedFolderAsync, SpaceOnDisk);
        _follower.Ended += CatchUpAfterFollow;
        ItemActions.RefreshFolderRequested += OnRefreshFolderRequested;
        ItemActions.FollowFolderRequested += OnFollowFolderRequested;
        Operation.Completed += OnOperationCompleted;
        Operation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OperationViewModel.IsRunning))
            {
                RefreshCommand.NotifyCanExecuteChanged();
                UpdateFollowPause();
                if (Operation.IsRunning)
                {
                    _folderUpdater.Cancel(); // The operation changes the disk, and a full refresh follows it.
                }
            }
        };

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
        string? theme = AppThemes.Normalize(settings.Load().Theme);
        SelectedThemeIndex = Math.Max(0, Themes.ToList().FindIndex(o => o.Code == theme));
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

    /// <summary>
    /// Raised before a refresh swaps the rows of Folders and Largest files, so the window can save the scroll position
    /// and the selection. A refresh of one folder, and the sort after a follow, swap only the rows of Folders.
    /// </summary>
    public event Action? FolderRowsReplacing;

    /// <summary>
    /// Raised after a refresh swapped the rows of Folders and Largest files. The window selects
    /// <see cref="SelectedFolderRow"/> and the same file again, and restores the scroll position.
    /// </summary>
    public event Action? FolderRowsReplaced;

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

    public ObservableCollection<DriveItemViewModel> Drives => _drives.Items;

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

    /// <summary>
    /// The Folders search runs only on a finished scan: the scan builds the tree on another thread. During a refresh
    /// it runs on the old results.
    /// </summary>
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

    public IReadOnlyList<ThemeOption> Themes { get; } = AppThemes.Options();

    /// <summary>The chosen theme: <see cref="AppThemes.Light"/>, <see cref="AppThemes.Dark"/>, or null for Windows'.</summary>
    public string? Theme => SelectedThemeIndex >= 0 && SelectedThemeIndex < Themes.Count ? Themes[SelectedThemeIndex].Code : null;

    [ObservableProperty]
    public partial string Title { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    public partial bool IsScanning { get; set; }

    /// <summary>True while the running scan is a refresh: <see cref="IsScanning"/> is true too.</summary>
    [ObservableProperty]
    public partial bool IsRefreshing { get; private set; }

    /// <summary>True while the lists show a finished scan, also during a refresh of it.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    [NotifyPropertyChangedFor(nameof(CanFollowRoot))]
    public partial bool HasResult { get; private set; }

    [ObservableProperty]
    public partial int SelectedLanguageIndex { get; set; }

    [ObservableProperty]
    public partial bool IsRestartNeeded { get; set; }

    /// <summary>The index in <see cref="Themes"/>. A change applies at once, with no restart.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Theme))]
    public partial int SelectedThemeIndex { get; set; }

    partial void OnIsScanningChanged(bool value)
    {
        CanSearchFolders = (!value || IsRefreshing) && _root is not null;
        ItemActions.IsScanning = value;
        UpdateFollowPause();
        if (value)
        {
            _folderUpdater.Cancel(); // The scan reads that folder too.
        }
    }

    partial void OnSelectedLanguageIndexChanged(int value)
    {
        if (value < 0 || value >= Languages.Count)
        {
            return;
        }

        _settings.Save(_settings.Load() with { Language = Languages[value].Code });
        IsRestartNeeded = value != _startupLanguageIndex;
    }

    partial void OnSelectedThemeIndexChanged(int value)
    {
        if (value >= 0 && value < Themes.Count && _settings.Load().Theme != Themes[value].Code)
        {
            _settings.Save(_settings.Load() with { Theme = Themes[value].Code });
        }
    }

    [RelayCommand]
    private void Restart()
    {
        if (_shell.RestartApp(ScanArguments()))
        {
            Close();
        }
    }

    /// <summary>Restarts as administrator, and scans the current folder again there.</summary>
    [RelayCommand]
    private void RestartAsAdministrator()
    {
        if (_shell.RestartAsAdministrator(ScanArguments()))
        {
            Close();
        }
    }

    private string[] ScanArguments() => _currentPath is null ? [] : [App.ScanArgument, _currentPath];

    public void LoadDrives() => _drives.Load();

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task ScanAsync(ScanRequest? request, CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Path))
        {
            return;
        }

        // Without results of the same path there is no place to keep: that is a new scan.
        string path = request.Path;
        bool refresh = request.KeepPlace && HasResult && path == _currentPath;

        // IsRefreshing first: the Folders search looks at it when IsScanning changes.
        IsRefreshing = refresh;
        IsScanning = true;
        _currentPath = path;
        if (!refresh)
        {
            ClearResults();
            Title = path;
        }

        string Running(string text) => refresh ? Loc.Format("Refresh_Running", text) : text;
        Status = Running(Loc.Get("Main_Preparing"));

        // Progress<T> runs the callback on the UI thread, because it is created here.
        var progress = new Progress<ScanProgress>(p => Status = Running(Loc.Format(
            "Main_Progress", p.Files, p.Directories, ByteSize.Format(p.AllocatedBytes), p.Elapsed)));

        try
        {
            ScanResult result = await _scanner.ScanAsync(path, progress: progress, cancellationToken: cancellationToken);
            if (refresh && result.Root.ReadError != DirectoryReadError.None)
            {
                // For example a drive that was removed. The scanner gives an empty tree: the old results are better.
                Status = Loc.Format("Refresh_Failed", Loc.Get("Refresh_RootUnreadable"));
                return;
            }

            if (refresh)
            {
                await ShowRefreshedResultAsync(result, cancellationToken);
            }
            else
            {
                ShowResult(result);
            }

            Task analysis = Cleanup.AnalyzeAsync(result.Root, result.LargeFiles, keepUntilReady: refresh);
            TrackTreeReader(analysis);
            await analysis;
        }
        catch (OperationCanceledException)
        {
            Status = Loc.Get(refresh ? "Refresh_Cancelled" : "Main_Cancelled");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = Loc.Format(refresh ? "Refresh_Failed" : "Main_Failed", ex.Message);
        }
        finally
        {
            IsScanning = false;
            IsRefreshing = false;
            _treeReaders.RemoveAll(static t => t.IsCompleted); // The result of a task can hold a tree.
            LoadDrives(); // Free space changes after a cleanup.
            MemoryTrim.ReleaseUnused();
        }
    }

    [RelayCommand(CanExecute = nameof(CanScanFolder))]
    private async Task ScanFolderAsync()
    {
        string? path = await _folderPicker.PickFolderAsync();
        if (path is null)
        {
            return;
        }

        var request = new ScanRequest(path);
        if (ScanCommand.CanExecute(request))
        {
            await ScanCommand.ExecuteAsync(request);
        }
    }

    private bool CanScanFolder() => !IsScanning;

    /// <summary>Scans the same path again. The results and the user's place in them stay.</summary>
    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private void Refresh()
    {
        if (RescanRequest() is { } request && ScanCommand.CanExecute(request))
        {
            ScanCommand.Execute(request);
        }
    }

    private bool CanRefresh() => HasResult && !IsScanning && !Operation.IsRunning;

    /// <summary>The current path again: a refresh, or a new scan when the last one gave no result.</summary>
    private ScanRequest? RescanRequest() => _currentPath is null ? null : new ScanRequest(_currentPath, KeepPlace: HasResult);

    /// <summary>
    /// After files were removed, scan the same folder again so every total is right. A scan that runs can have
    /// read the removed files already, so it is cancelled first.
    /// </summary>
    private async void OnOperationCompleted(object? sender, EventArgs e) => await _scanRestart.RequestAsync();

    private void ShowResult(ScanResult result)
    {
        DirectoryNode root = result.Root;
        _root = root;
        HasResult = true;
        Title = root.GetFullPath();
        InsertChildRows(root, depth: 0, index: 0);
        Treemap.SetRoot(root);
        ShowLargestFiles(result.LargestFiles);
        AreListsOutdated = false;
        ShowStatistics(result);

        // The tree is final here; the Cleanup analysis after it only reads it.
        CanSearchFolders = true;
    }

    /// <summary>
    /// Puts the result of a refresh in place of the old one. First it prepares the new rows, while the old results
    /// stay usable. Then it swaps everything in one step, so no list is ever empty and a cancel changes nothing.
    /// </summary>
    private async Task ShowRefreshedResultAsync(ScanResult result, CancellationToken ct)
    {
        DirectoryNode root = result.Root;
        HashSet<DirectoryNode> expanded;
        List<TreeRowViewModel> rows;
        while (true)
        {
            await WaitForTreeReadersAsync(ct);

            int version = _treeVersion;
            SortState sort = FolderSort;
            DirectoryNode[] open = [.. _expanded];

            (HashSet<DirectoryNode>, List<TreeRowViewModel>) Prepare()
            {
                HashSet<DirectoryNode> found = TreePath.LocateAll(root, open);
                return (found, BuildRows(root, FolderOrder.For(sort), found, ct));
            }

            if (Rows.Count <= LargeTreeRows)
            {
                (expanded, rows) = Prepare();
            }
            else
            {
                // It reads the paths of the open folders in the old tree.
                Task<(HashSet<DirectoryNode>, List<TreeRowViewModel>)> prepare = Task.Run(Prepare, ct);
                TrackTreeReader(prepare);
                (expanded, rows) = await prepare;
            }

            ct.ThrowIfCancellationRequested();
            if (version == _treeVersion && sort == FolderSort)
            {
                break;
            }

            // A folder opened or closed, or the sort changed meanwhile: prepare again with it.
        }

        // From here to the end there is no await: the user never sees a mix of old and new.
        FolderRowsReplacing?.Invoke();
        _root = root;
        _expanded = expanded;
        Title = root.GetFullPath();
        SwapRows(rows, afterSort: false);
        ShowLargestFiles(result.LargestFiles);
        AreListsOutdated = false;
        FolderRowsReplaced?.Invoke();

        if (IsFolderSearchActive)
        {
            TrackTreeReader(RunFolderSearchAsync(root, FolderQuery, keepUntilReady: true));
        }

        Treemap.ReplaceRoot(root);
        ShowStatistics(result);
    }

    /// <summary>
    /// Fills the Largest files list. A file that did not change keeps its row, so the list keeps its scroll position
    /// across a refresh.
    /// </summary>
    private void ShowLargestFiles(IReadOnlyList<LargestFile> files)
    {
        var old = new Dictionary<string, LargestFileViewModel>(LargestFiles.Count, StringComparer.Ordinal);
        foreach (LargestFileViewModel file in LargestFiles)
        {
            old.TryAdd(file.Item.Path, file);
        }

        LargestFiles.Clear();
        foreach (LargestFile file in files)
        {
            LargestFiles.Add(old.TryGetValue(file.FullPath, out LargestFileViewModel? same) && same.IsSameAs(file)
                ? same
                : new LargestFileViewModel(file, ItemActions));
        }

        ApplyFileView();
    }

    /// <summary>Shows the totals of a finished scan in the status line.</summary>
    private void ShowStatistics(ScanResult result)
    {
        ScanStatistics stats = result.Statistics;
        string status = Loc.Format(
            "Main_Done",
            ByteSize.Format(result.Root.TotalAllocatedBytes),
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
    }

    /// <summary>Remembers a task that reads the tree off the UI thread, until it has ended.</summary>
    private void TrackTreeReader(Task reader)
    {
        _treeReaders.RemoveAll(static t => t.IsCompleted);
        if (!reader.IsCompleted)
        {
            _treeReaders.Add(reader);
        }
    }

    /// <summary>A task that still reads a tree off the UI thread, or null.</summary>
    private Task? RunningTreeReader() => _treeReaders.Find(static t => !t.IsCompleted);

    /// <summary>
    /// Waits until no background task reads a tree: no search, row build or cleanup analysis. It does not cancel
    /// them. The caller continues on the UI thread, so no new one can start before its next await.
    /// </summary>
    private async Task WaitForTreeReadersAsync(CancellationToken ct)
    {
        while (RunningTreeReader() is { } running)
        {
            // WhenAny does not throw when the reader failed: that error is not one of the caller.
            await Task.WhenAny(running).WaitAsync(ct);
        }

        _treeReaders.Clear();
    }

    private void ToggleRow(TreeRowViewModel row)
    {
        int index = Rows.IndexOf(row);
        if (index < 0 || !row.CanExpand || row.Node is not { } node)
        {
            return;
        }

        if (row.IsExpanded)
        {
            // A closed folder shows its children closed when it opens again.
            while (index + 1 < Rows.Count && Rows[index + 1].Depth > row.Depth)
            {
                TreeRowViewModel child = Rows[index + 1];
                if (child.Node is { } closed)
                {
                    _expanded.Remove(closed);
                }

                Rows.RemoveAt(index + 1);
                child.Release();
            }

            row.IsExpanded = false;
            _expanded.Remove(node);
        }
        else
        {
            InsertChildRows(node, row.Depth + 1, index + 1);
            row.IsExpanded = true;
            _expanded.Add(node);
        }

        _treeVersion++;
    }

    /// <summary>Inserts the subfolders of a node in <see cref="FolderSort"/>, then one row for its own files.</summary>
    private void InsertChildRows(DirectoryNode node, int depth, int index)
    {
        foreach (FolderRowSpec spec in FolderTreeLayout.Children(node, depth, FolderOrder.For(FolderSort)))
        {
            Rows.Insert(index++, CreateRow(spec));
        }
    }

    private TreeRowViewModel CreateRow(FolderRowSpec spec) => TreeRowViewModel.For(spec, ToggleRow, ItemActions.CanRemove);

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
        TrackTreeReader(RebuildRowsAsync(keepPlace: false));
    }

    /// <summary>
    /// Builds the rows again from the root in the new sort, with the same folders open and the same row
    /// selected. A large tree is built off the UI thread, then swapped in.
    /// </summary>
    /// <param name="keepPlace">True keeps the scroll position. False, after a header click, scrolls to the selected row.</param>
    private async Task RebuildRowsAsync(bool keepPlace)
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

                if (keepPlace)
                {
                    FolderRowsReplacing?.Invoke();
                    SwapRows(rows, afterSort: false);
                    FolderRowsReplaced?.Invoke();
                }
                else
                {
                    SwapRows(rows, afterSort: true);
                }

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
            TreeRowViewModel row = CreateRow(spec);
            row.IsExpanded = row.CanExpand && expanded.Contains(spec.Node);
            rows.Add(row);
        }

        return rows;
    }

    /// <summary>
    /// Shows the new rows, with the same folder selected. After a sort the list scrolls to it. After a refresh the
    /// tree or a part of it is new, so the folder is found by its path, and the window keeps the scroll position.
    /// </summary>
    private void SwapRows(List<TreeRowViewModel> rows, bool afterSort)
    {
        TreeRowViewModel? selected = SelectedFolderRow;
        DirectoryNode? node = selected?.Node;
        if (!afterSort && node is not null && _root is { } root)
        {
            node = TreePath.Locate(root, node);
        }

        ObservableCollection<TreeRowViewModel> old = Rows;
        Rows = new ObservableCollection<TreeRowViewModel>(rows);
        ReleaseRows(old);
        _treeVersion++;
        _isRowOrderKept = false;
        SelectedFolderRow = null;

        TreeRowViewModel? same = selected is null || node is null
            ? null
            : rows.Find(r => r.Node == node && r.IsFilesRow == selected.IsFilesRow);
        if (same is not null)
        {
            SelectedFolderRow = same;
            if (afterSort)
            {
                FolderRowRevealRequested?.Invoke(same, false);
            }
        }
    }

    private static void ReleaseRows(IEnumerable<TreeRowViewModel> rows)
    {
        foreach (TreeRowViewModel row in rows)
        {
            row.Release();
        }
    }

    /// <summary>A new scan: every list is empty until it ends.</summary>
    private void ClearResults()
    {
        ResetFolderTree();
        ReleaseRows(Rows);
        Rows.Clear();
        LargestFiles.Clear();
        _fileQuery = string.Empty;
        FileSearchClearRequested?.Invoke();
        ApplyFileView();
        Cleanup.Reset();
        AreListsOutdated = false;
        Treemap.SetRoot(null);
    }

    /// <summary>A new scan: no search, no open folders, no rows. The sort stays.</summary>
    private void ResetFolderTree()
    {
        _rebuildCts?.Cancel();
        EndFolderSearch();
        FolderSearchClearRequested?.Invoke();
        _root = null;
        HasResult = false;
        CanSearchFolders = false;
        _expanded.Clear();
        _treeVersion++;
        _isRowOrderKept = false;
        SelectedFolderRow = null;
        _follower.Stop(); // After the tree is gone: there are no rows to sort.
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

        TrackTreeReader(RunFolderSearchAsync(root, text, keepUntilReady: false));
    }

    /// <param name="keepUntilReady">
    /// True after a refresh: the same query runs on the new tree, and the old results show until the new ones are ready.
    /// </param>
    private async Task RunFolderSearchAsync(DirectoryNode root, string query, bool keepUntilReady)
    {
        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;

        FolderQuery = query;
        IsFolderSearchActive = true;
        IsFolderSearchRunning = true;
        _folderMatches = [];
        _areFolderResultsOutdated = false;
        if (!keepUntilReady)
        {
            ClearFolderResults();
            FolderSearchSummary = string.Empty;
        }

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
            ShowFolderResults(keepScroll: keepUntilReady);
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
        ClearFolderResults();
        FolderQuery = string.Empty;
        FolderSearchSummary = string.Empty;
        IsFolderSearchRunning = false;
        IsFolderSearchActive = false;
    }

    private void ClearFolderResults()
    {
        foreach (FolderResultViewModel result in FolderResults)
        {
            result.Release();
        }

        FolderResults.Clear();
    }

    /// <summary>Fills the result list from the matches, in <see cref="FolderSort"/>.</summary>
    /// <param name="keepScroll">True replaces the rows one by one, so the list does not jump to the top.</param>
    private void ShowFolderResults(bool keepScroll = false)
    {
        if (!IsFolderSearchActive || IsFolderSearchRunning)
        {
            return;
        }

        IComparer<DirectoryNode> order = FolderOrder.For(FolderSort);
        if (!keepScroll)
        {
            ClearFolderResults();
        }

        int index = 0;
        foreach (FolderMatch match in _folderMatches.OrderBy(m => m.Node, order))
        {
            var result = new FolderResultViewModel(match, FolderQuery);
            if (index < FolderResults.Count)
            {
                FolderResultViewModel old = FolderResults[index];
                FolderResults[index] = result;
                old.Release();
            }
            else
            {
                FolderResults.Add(result);
            }

            index++;
        }

        while (FolderResults.Count > index)
        {
            FolderResultViewModel old = FolderResults[^1];
            FolderResults.RemoveAt(FolderResults.Count - 1);
            old.Release();
        }

        ShowFolderSearchSummary();
    }

    private void ShowFolderSearchSummary()
    {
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

        // Right after a refresh the result list can still show folders of the old tree.
        if (_root is not { } root || TreePath.Locate(root, node) is not { } target)
        {
            return;
        }

        FolderSearchClearRequested?.Invoke();
        EndFolderSearch();

        var path = new List<DirectoryNode>();
        for (DirectoryNode? n = target; n is not null && n != root; n = n.Parent)
        {
            path.Add(n);
        }

        path.Reverse();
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
