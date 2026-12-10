using Clearloft.App.Services;
using Clearloft.Cleanup;
using Clearloft.Core;
using Clearloft.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Clearloft.App.ViewModels;

/// <summary>
/// The one file operation that can run at a time (a cleanup or an action on one item): its
/// progress, its cancel button, and its result message.
/// </summary>
public sealed partial class OperationViewModel : ObservableObject
{
    private readonly IShellService _shell;
    private readonly WindowContext _window;
    private CancellationTokenSource? _cancellation;

    public OperationViewModel(IShellService shell, WindowContext window)
    {
        _shell = shell;
        _window = window;
        Text = string.Empty;
        ResultText = string.Empty;
    }

    /// <summary>Raised after an operation ended, so the owner can scan again.</summary>
    public event EventHandler? Completed;

    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    public partial string Text { get; set; }

    [ObservableProperty]
    public partial double Percent { get; set; }

    [ObservableProperty]
    public partial bool IsIndeterminate { get; set; }

    [ObservableProperty]
    public partial bool HasResult { get; set; }

    [ObservableProperty]
    public partial string ResultText { get; set; }

    [ObservableProperty]
    public partial bool ResultHasProblems { get; set; }

    /// <summary>True when items failed and running as administrator could help.</summary>
    [ObservableProperty]
    public partial bool CanElevate { get; set; }

    public async Task RunAsync(
        CleanupMode mode,
        Func<nint, IProgress<CleanupProgress>, CancellationToken, Task<CleanupResult>> work)
    {
        if (IsRunning)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        IsRunning = true;
        IsIndeterminate = true;
        Percent = 0;
        Text = Loc.Get("Op_Preparing");
        HasResult = false;
        CanElevate = false;

        var progress = new Progress<CleanupProgress>(p => ShowProgress(mode, p));
        try
        {
            CleanupResult result = await work(_window.Handle, progress, cancellation.Token);
            ShowResult(result);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ShowMessage(ex.Message, hasProblems: true);
        }
        finally
        {
            _cancellation = null;
            IsRunning = false;
        }

        Completed?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Cancel() => _cancellation?.Cancel();

    private void ShowProgress(CleanupMode mode, CleanupProgress p)
    {
        IsIndeterminate = p.ItemsTotal == 0;
        Percent = p.ItemsTotal == 0 ? 0 : 100.0 * p.ItemsDone / p.ItemsTotal;
        Text = mode == CleanupMode.RecycleBin
            ? Loc.Format("Op_Recycling", p.ItemsDone, p.ItemsTotal)
            : Loc.Format("Op_Deleting", p.ItemsDone, p.ItemsTotal, p.FilesDeleted, ByteSize.Format(p.BytesFreed));
    }

    private void ShowResult(CleanupResult result)
    {
        var parts = new List<string>();
        if (result.Cancelled)
        {
            parts.Add(Loc.Get("Op_Cancelled"));
        }

        parts.Add(result.Mode == CleanupMode.RecycleBin
            ? Loc.Format("Op_RecycleDone", result.ItemsDone)
            : Loc.Format("Op_DeleteDone", result.FilesDeleted, ByteSize.Format(result.BytesFreed)));

        long failed = result.Mode == CleanupMode.RecycleBin
            ? result.ItemsFailed
            : Math.Max(result.ItemsFailed, result.FilesFailed);

        if (failed > 0)
        {
            parts.Add(Loc.Format("Op_Failures", failed));
            if (!_shell.IsElevated)
            {
                parts.Add(Loc.Get("Op_NeedsAdmin"));
                CanElevate = true;
            }
        }

        if (result.ItemsRejected > 0)
        {
            parts.Add(Loc.Format("Op_Rejected", result.ItemsRejected));
        }

        if (result.ItemsNotRecyclable > 0)
        {
            parts.Add(Loc.Format("Op_NotRecyclable", result.ItemsNotRecyclable));
        }

        ShowMessage(
            string.Join(" ", parts),
            result.Cancelled || failed > 0 || result.ItemsRejected > 0 || result.ItemsNotRecyclable > 0);
    }

    private void ShowMessage(string text, bool hasProblems)
    {
        ResultText = text;
        ResultHasProblems = hasProblems;
        HasResult = true;
    }
}
