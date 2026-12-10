using System.Collections.ObjectModel;
using Clearloft.App.Services;
using Clearloft.Cleanup;
using Clearloft.Core;
using Clearloft.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Clearloft.App.ViewModels;

public sealed partial class CleanupViewModel : ObservableObject
{
    private readonly IRuleCatalogSource _catalogSource;
    private readonly ICleanupEnvironment _environment;
    private readonly ICleanupExecutor _executor;
    private readonly IRecycleBin _recycleBin;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly WindowContext _window;
    private readonly OperationViewModel _operation;
    private bool _isEmptyingRecycleBin;
    private bool _suppressSelectionUpdates;

    public CleanupViewModel(
        IRuleCatalogSource catalogSource,
        ICleanupEnvironment environment,
        ICleanupExecutor executor,
        IRecycleBin recycleBin,
        IDialogService dialogs,
        IShellService shell,
        WindowContext window,
        OperationViewModel operation)
    {
        _catalogSource = catalogSource;
        _environment = environment;
        _executor = executor;
        _recycleBin = recycleBin;
        _dialogs = dialogs;
        _shell = shell;
        _window = window;
        _operation = operation;
        _operation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OperationViewModel.IsRunning))
            {
                UpdateBusy();
            }
        };

        Summary = Loc.Get("Cleanup_Idle");
        SelectionText = Loc.Get("Cleanup_NothingSelected");
        RecycleBinText = string.Empty;
        RefreshRecycleBin();
    }

    public ObservableCollection<CleanupGroupViewModel> Groups { get; } = [];

    [ObservableProperty]
    public partial string Summary { get; set; }

    [ObservableProperty]
    public partial string RecycleBinText { get; set; }

    [ObservableProperty]
    public partial string SelectionText { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RecycleSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedCommand))]
    public partial bool HasSelection { get; set; }

    /// <summary>True while a file operation or an emptying of the Recycle Bin runs.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RecycleSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(EmptyRecycleBinCommand))]
    [NotifyCanExecuteChangedFor(nameof(SelectSafeCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearSelectionCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EmptyRecycleBinCommand))]
    public partial bool RecycleBinHasItems { get; set; }

    public void Reset()
    {
        ClearGroups();
        Summary = Loc.Get("Cleanup_Idle");
        UpdateSelection();
    }

    /// <param name="largeFiles">The large files of the scan, for the old-files rule.</param>
    /// <param name="keepUntilReady">True after a refresh: the old groups show until the new ones are ready.</param>
    public async Task AnalyzeAsync(DirectoryNode root, IReadOnlyList<LargestFile> largeFiles, bool keepUntilReady = false)
    {
        if (!keepUntilReady)
        {
            ClearGroups();
            Summary = Loc.Get("Cleanup_Searching");
        }

        try
        {
            RuleCatalog catalog = _catalogSource.Load();
            var analyzer = new CleanupAnalyzer(catalog, _environment);
            IReadOnlyList<CleanupGroup> groups = await Task.Run(() => analyzer.Analyze(root, largeFiles));

            List<CleanupGroupViewModel> fresh =
                [.. groups.Select(g => new CleanupGroupViewModel(g, OnSelectionChanged, OpenInExplorer))];
            ClearGroups();
            foreach (CleanupGroupViewModel group in fresh)
            {
                Groups.Add(group);
            }

            long safe = groups
                .Where(static g => g.Rule.Risk == CleanupRisk.Safe && g.Rule.CanRecycle)
                .Sum(static g => g.TotalAllocatedBytes);

            Summary = groups.Count == 0
                ? Loc.Get("Cleanup_NoneFound")
                : Loc.Format("Cleanup_Summary", ByteSize.Format(safe));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            ClearGroups(); // After a refresh these are still the groups of the old tree.
            Summary = Loc.Format("Cleanup_RulesError", ex.Message);
        }
        finally
        {
            UpdateSelection();
            RefreshRecycleBin();
        }
    }

    private void ClearGroups()
    {
        foreach (CleanupGroupViewModel group in Groups)
        {
            group.Release();
        }

        Groups.Clear();
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void SelectSafe() => SetSelection(static g => g.Risk == CleanupRisk.Safe, selected: true);

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void ClearSelection() => SetSelection(static _ => true, selected: false);

    // AllowConcurrentExecutions ties the command state to IsBusy only, so a command can never
    // stay disabled because an earlier run did not finish.
    [RelayCommand(CanExecute = nameof(CanRunCleanup), AllowConcurrentExecutions = true)]
    private Task RecycleSelectedAsync() => RunCleanupAsync(CleanupMode.RecycleBin);

    [RelayCommand(CanExecute = nameof(CanRunCleanup), AllowConcurrentExecutions = true)]
    private Task DeleteSelectedAsync() => RunCleanupAsync(CleanupMode.Permanent);

    [RelayCommand(CanExecute = nameof(CanEmptyRecycleBin), AllowConcurrentExecutions = true)]
    private async Task EmptyRecycleBinAsync()
    {
        _isEmptyingRecycleBin = true;
        UpdateBusy();
        try
        {
            await _recycleBin.EmptyAsync(_window.Handle);
        }
        finally
        {
            _isEmptyingRecycleBin = false;
            UpdateBusy();
            RefreshRecycleBin();
        }
    }

    private bool IsIdle() => !IsBusy;

    /// <summary>A folder opens in File Explorer; a file opens its folder, with the file selected.</summary>
    private void OpenInExplorer(string path)
    {
        if (File.Exists(ExactPath.ToExtended(path)))
        {
            _shell.ShowInExplorer(path);
        }
        else
        {
            _shell.OpenFolder(path);
        }
    }

    private bool CanRunCleanup() => HasSelection && !IsBusy;

    private bool CanEmptyRecycleBin() => RecycleBinHasItems && !IsBusy;

    private void UpdateBusy() => IsBusy = _operation.IsRunning || _isEmptyingRecycleBin;

    private async Task RunCleanupAsync(CleanupMode mode)
    {
        List<CleanupFindingViewModel> selected = SelectedFindings().ToList();
        if (selected.Count == 0 || IsBusy)
        {
            return;
        }

        // Taken before the dialog: a refresh can replace the groups while it is open.
        List<CleanupFinding> findings = selected.Select(static f => f.Finding).OfType<CleanupFinding>().ToList();
        string size = ByteSize.Format(SelectedBytes(selected));
        bool confirmed = mode == CleanupMode.RecycleBin
            ? await _dialogs.ConfirmAsync(
                Loc.Get("Confirm_RecycleTitle"),
                Loc.Format("Confirm_RecycleMessage", selected.Count, size),
                Loc.Get("Cleanup_Recycle"))
            : await _dialogs.ConfirmAsync(
                Loc.Get("Confirm_DeleteTitle"),
                Loc.Format("Confirm_DeleteMessage", selected.Count, size),
                Loc.Get("Cleanup_Delete"),
                acknowledgement: Loc.Get("Confirm_DeleteCheck"));

        if (!confirmed)
        {
            return;
        }

        await _operation.RunAsync(
            mode,
            (owner, progress, token) => _executor.RunAsync(findings, mode, owner, progress, token));
        RefreshRecycleBin();
    }

    private void RefreshRecycleBin()
    {
        RecycleBinInfo info = _recycleBin.GetInfo();
        RecycleBinHasItems = info.Items > 0;
        RecycleBinText = info.Items > 0
            ? Loc.Format("Cleanup_RecycleBinInfo", ByteSize.Format(info.Bytes), info.Items)
            : Loc.Get("Cleanup_RecycleBinEmpty");
    }

    private void SetSelection(Func<CleanupGroupViewModel, bool> groupFilter, bool selected)
    {
        _suppressSelectionUpdates = true;
        try
        {
            foreach (CleanupGroupViewModel group in Groups.Where(groupFilter))
            {
                foreach (CleanupFindingViewModel finding in group.Findings.Where(static f => f.CanSelect))
                {
                    finding.IsSelected = selected;
                }
            }
        }
        finally
        {
            _suppressSelectionUpdates = false;
        }

        UpdateSelection();
    }

    private void OnSelectionChanged()
    {
        if (!_suppressSelectionUpdates)
        {
            UpdateSelection();
        }
    }

    private void UpdateSelection()
    {
        List<CleanupFindingViewModel> selected = SelectedFindings().ToList();
        HasSelection = selected.Count > 0;
        SelectionText = selected.Count == 0
            ? Loc.Get("Cleanup_NothingSelected")
            : Loc.Format("Cleanup_Selected", selected.Count, ByteSize.Format(SelectedBytes(selected)));
    }

    private IEnumerable<CleanupFindingViewModel> SelectedFindings() =>
        Groups.SelectMany(static g => g.Findings).Where(static f => f.CanSelect && f.IsSelected == true);

    /// <summary>The sum of the sizes that the rows show.</summary>
    private static long SelectedBytes(IEnumerable<CleanupFindingViewModel> selected) =>
        CleanupAnalyzer.SumWithoutNested(selected
            .Where(static f => f.Finding is not null)
            .Select(static f => (f.Finding!, f.AllocatedBytes)));
}
