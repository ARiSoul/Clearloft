using System.Collections.ObjectModel;
using Clearloft.App.Services;
using Clearloft.Core;
using Clearloft.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Clearloft.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IDiskScanner _scanner;
    private readonly IDriveService _driveService;
    private readonly IFolderPicker _folderPicker;
    private readonly ISettingsStore _settings;
    private readonly IShellService _shell;
    private readonly int _startupLanguageIndex;
    private string? _currentPath;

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

        Title = Loc.Get("Main_ChooseDrive");
        Status = Loc.Get("Main_Hint");

        string? language = settings.Load().Language;
        _startupLanguageIndex = Math.Max(0, Languages.ToList().FindIndex(o => o.Code == language));
        SelectedLanguageIndex = _startupLanguageIndex;
    }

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

    public ObservableCollection<TreeRowViewModel> Rows { get; } = [];

    public ObservableCollection<LargestFileViewModel> LargestFiles { get; } = [];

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
        Rows.Clear();
        LargestFiles.Clear();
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
        Title = root.GetFullPath();
        InsertChildRows(root, depth: 0, index: 0);
        Treemap.SetRoot(root);

        foreach (LargestFile file in result.LargestFiles)
        {
            LargestFiles.Add(new LargestFileViewModel(file, ItemActions));
        }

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
            while (index + 1 < Rows.Count && Rows[index + 1].Depth > row.Depth)
            {
                Rows.RemoveAt(index + 1);
            }

            row.IsExpanded = false;
        }
        else
        {
            InsertChildRows(row.Node, row.Depth + 1, index + 1);
            row.IsExpanded = true;
        }
    }

    /// <summary>Inserts the subfolders of a node and one row for its own files, largest first.</summary>
    private void InsertChildRows(DirectoryNode node, int depth, int index)
    {
        var rows = new List<TreeRowViewModel>(node.Children.Count + 1);
        foreach (DirectoryNode child in node.Children)
        {
            rows.Add(TreeRowViewModel.ForFolder(child, depth, node.TotalAllocatedBytes, ToggleRow, ItemActions));
        }

        if (node.OwnFileCount > 0)
        {
            rows.Add(TreeRowViewModel.ForFiles(node, depth, ToggleRow, ItemActions));
        }

        rows.Sort(static (a, b) => b.AllocatedBytes.CompareTo(a.AllocatedBytes));

        foreach (TreeRowViewModel row in rows)
        {
            Rows.Insert(index++, row);
        }
    }
}
