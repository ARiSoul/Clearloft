using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Clearloft.App.Services;
using Clearloft.Core;

namespace Clearloft.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IDiskScanner _scanner;
    private readonly IDriveService _driveService;
    private readonly IFolderPicker _folderPicker;

    public MainViewModel(IDiskScanner scanner, IDriveService driveService, IFolderPicker folderPicker, CleanupViewModel cleanup)
    {
        _scanner = scanner;
        _driveService = driveService;
        _folderPicker = folderPicker;
        Cleanup = cleanup;
        Title = "Escolhe um disco";
        Status = "Clica num disco à esquerda para ver onde está o espaço ocupado.";
    }

    public CleanupViewModel Cleanup { get; }

    public ObservableCollection<DriveItemViewModel> Drives { get; } = [];

    public ObservableCollection<TreeRowViewModel> Rows { get; } = [];

    public ObservableCollection<LargestFileViewModel> LargestFiles { get; } = [];

    [ObservableProperty]
    public partial string Title { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanFolderCommand))]
    public partial bool IsScanning { get; set; }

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
        Rows.Clear();
        LargestFiles.Clear();
        Cleanup.Reset();
        Title = path;
        Status = "A preparar a análise…";

        // Progress<T> runs the callback on the UI thread, because it is created here.
        var progress = new Progress<ScanProgress>(p => Status = FormatProgress(p));

        try
        {
            ScanResult result = await _scanner.ScanAsync(path, progress: progress, cancellationToken: cancellationToken);
            ShowResult(result);
            await Cleanup.AnalyzeAsync(result.Root);
        }
        catch (OperationCanceledException)
        {
            Status = "Análise cancelada.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Não foi possível analisar: {ex.Message}";
        }
        finally
        {
            IsScanning = false;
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

    private void ShowResult(ScanResult result)
    {
        DirectoryNode root = result.Root;
        Title = root.GetFullPath();
        InsertChildRows(root, depth: 0, index: 0);

        foreach (LargestFile file in result.LargestFiles)
        {
            LargestFiles.Add(new LargestFileViewModel(file));
        }

        ScanStatistics stats = result.Statistics;
        string status = string.Format(
            CultureInfo.CurrentCulture,
            "{0} em disco · {1:N0} ficheiros · {2:N0} pastas · concluído em {3:0.0} s",
            ByteSize.Format(root.TotalAllocatedBytes),
            stats.Files,
            stats.Directories,
            result.Duration.TotalSeconds);

        long unreadable = stats.AccessDeniedDirectories + stats.OtherErrorDirectories;
        if (unreadable > 0)
        {
            status += string.Format(CultureInfo.CurrentCulture, " · {0:N0} pastas sem acesso", unreadable);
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
            rows.Add(TreeRowViewModel.ForFolder(child, depth, node.TotalAllocatedBytes, ToggleRow));
        }

        if (node.OwnFileCount > 0)
        {
            rows.Add(TreeRowViewModel.ForFiles(node, depth, ToggleRow));
        }

        rows.Sort(static (a, b) => b.AllocatedBytes.CompareTo(a.AllocatedBytes));

        foreach (TreeRowViewModel row in rows)
        {
            Rows.Insert(index++, row);
        }
    }

    private static string FormatProgress(ScanProgress p) => string.Format(
        CultureInfo.CurrentCulture,
        "A analisar… {0:N0} ficheiros · {1:N0} pastas · {2} · {3:mm\\:ss}",
        p.Files,
        p.Directories,
        ByteSize.Format(p.AllocatedBytes),
        p.Elapsed);
}
