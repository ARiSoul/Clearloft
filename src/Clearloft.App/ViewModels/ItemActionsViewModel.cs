using Clearloft.App.Services;
using Clearloft.Cleanup;
using Clearloft.Core;
using Clearloft.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Clearloft.App.ViewModels;

/// <summary>The actions on one file or folder: show, copy path, refresh, follow, recycle, delete.</summary>
public sealed partial class ItemActionsViewModel : ObservableObject
{
    private readonly CleanupPlanner _planner;
    private readonly ICleanupExecutor _executor;
    private readonly OperationViewModel _operation;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;

    public ItemActionsViewModel(
        CleanupPlanner planner,
        ICleanupExecutor executor,
        OperationViewModel operation,
        IDialogService dialogs,
        IShellService shell)
    {
        _planner = planner;
        _executor = executor;
        _operation = operation;
        _dialogs = dialogs;
        _shell = shell;

        _operation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OperationViewModel.IsRunning))
            {
                RecycleCommand.NotifyCanExecuteChanged();
                DeleteCommand.NotifyCanExecuteChanged();
                RefreshFolderCommand.NotifyCanExecuteChanged();
                FollowFolderCommand.NotifyCanExecuteChanged();
            }
        };
    }

    /// <summary>
    /// Raised when the user wants to refresh the folder with this path. It is a path and not a folder of the tree: a
    /// menu can stay open while the tree changes.
    /// </summary>
    public event Action<string>? RefreshFolderRequested;

    /// <summary>Raised with the path of the folder that the user wants to follow. A path, for the same reason.</summary>
    public event Action<string>? FollowFolderRequested;

    /// <summary>True while a scan runs. The owner of the scan keeps it up to date.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(FollowFolderCommand))]
    public partial bool IsScanning { get; set; }

    /// <summary>False for paths the safety check always refuses, such as Windows or a drive root.</summary>
    public bool CanRemove(string path) => _planner.IsSafeTarget(path, TargetPolicy.UserChoice);

    [RelayCommand]
    private void ShowInExplorer(ItemReference? item)
    {
        if (item is not null)
        {
            _shell.ShowInExplorer(item.Path);
        }
    }

    [RelayCommand]
    private void CopyPath(ItemReference? item)
    {
        if (item is not null)
        {
            _shell.CopyToClipboard(item.Path);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefreshFolder))]
    private void RefreshFolder(ItemReference? item)
    {
        if (item is not null && CanRefreshFolder(item))
        {
            RefreshFolderRequested?.Invoke(item.Path);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefreshFolder))]
    private void FollowFolder(ItemReference? item)
    {
        if (item is not null && CanRefreshFolder(item))
        {
            FollowFolderRequested?.Invoke(item.Path);
        }
    }

    private bool CanRefreshFolder(ItemReference? item) => !IsScanning && !_operation.IsRunning;

    [RelayCommand(CanExecute = nameof(IsIdle), AllowConcurrentExecutions = true)]
    private Task RecycleAsync(ItemReference? item) => RemoveAsync(item, CleanupMode.RecycleBin);

    [RelayCommand(CanExecute = nameof(IsIdle), AllowConcurrentExecutions = true)]
    private Task DeleteAsync(ItemReference? item) => RemoveAsync(item, CleanupMode.Permanent);

    private bool IsIdle(ItemReference? item) => !_operation.IsRunning;

    private async Task RemoveAsync(ItemReference? item, CleanupMode mode)
    {
        if (item is null || _operation.IsRunning || !CanRemove(item.Path))
        {
            return;
        }

        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(item.Path));
        string size = ByteSize.Format(item.AllocatedBytes);
        string message = mode == CleanupMode.RecycleBin
            ? Loc.Format("Confirm_ItemRecycleMessage", name, size)
            : Loc.Format("Confirm_ItemDeleteMessage", name, size);

        if (_planner.IsInsideInstalledPrograms(item.Path))
        {
            message += "\n\n" + Loc.Get("Confirm_InstalledProgramWarning");
        }

        bool confirmed = mode == CleanupMode.RecycleBin
            ? await _dialogs.ConfirmAsync(Loc.Get("Confirm_RecycleTitle"), message, Loc.Get("Cleanup_Recycle"))
            : await _dialogs.ConfirmAsync(Loc.Get("Confirm_DeleteTitle"), message, Loc.Get("Cleanup_Delete"), Loc.Get("Confirm_DeleteCheck"));

        if (confirmed)
        {
            await _operation.RunAsync(
                mode,
                (owner, progress, token) => _executor.RunPathsAsync(new[] { item.Path }, mode, owner, progress, token));
        }
    }
}
