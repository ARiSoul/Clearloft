using System.Collections.ObjectModel;
using System.Globalization;
using Clearloft.App.Services;
using Clearloft.Cleanup;
using Clearloft.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Clearloft.App.ViewModels;

public sealed partial class CleanupViewModel : ObservableObject
{
    private const string IdleSummary = "Analisa um disco para ver as pastas que podes limpar.";

    private readonly IRuleCatalogSource _catalogSource;
    private readonly ICleanupEnvironment _environment;
    private readonly IRecycleBin _recycleBin;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly WindowContext _window;
    private bool _suppressSelectionUpdates;

    public CleanupViewModel(
        IRuleCatalogSource catalogSource,
        ICleanupEnvironment environment,
        IRecycleBin recycleBin,
        IDialogService dialogs,
        IShellService shell,
        WindowContext window)
    {
        _catalogSource = catalogSource;
        _environment = environment;
        _recycleBin = recycleBin;
        _dialogs = dialogs;
        _shell = shell;
        _window = window;
        Summary = IdleSummary;
        SelectionText = "Nada selecionado";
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
    public partial bool HasSelection { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RecycleSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(EmptyRecycleBinCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EmptyRecycleBinCommand))]
    public partial bool RecycleBinHasItems { get; set; }

    public void Reset()
    {
        Groups.Clear();
        Summary = IdleSummary;
        UpdateSelection();
    }

    public async Task AnalyzeAsync(DirectoryNode root)
    {
        Groups.Clear();
        IsBusy = true;
        Summary = "A procurar pastas que podes limpar…";

        try
        {
            RuleCatalog catalog = _catalogSource.Load();
            var analyzer = new CleanupAnalyzer(catalog, _environment);
            IReadOnlyList<CleanupGroup> groups = await Task.Run(() => analyzer.Analyze(root));

            foreach (CleanupGroup group in groups)
            {
                Groups.Add(new CleanupGroupViewModel(group, OnSelectionChanged, _shell.OpenFolder));
            }

            long safe = groups
                .Where(static g => g.Rule.Risk == CleanupRisk.Safe && g.Rule.CanRecycle)
                .Sum(static g => g.TotalAllocatedBytes);

            Summary = groups.Count == 0
                ? "Não encontrei pastas conhecidas para limpar nesta análise."
                : $"Podes libertar cerca de {ByteSize.Format(safe)} com segurança. Revê os outros grupos antes de agir.";
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Summary = $"Não foi possível ler as regras de limpeza: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            UpdateSelection();
            RefreshRecycleBin();
        }
    }

    [RelayCommand]
    private void SelectSafe() => SetSelection(static g => g.Risk == CleanupRisk.Safe, selected: true);

    [RelayCommand]
    private void ClearSelection() => SetSelection(static _ => true, selected: false);

    [RelayCommand(CanExecute = nameof(CanRecycleSelected))]
    private async Task RecycleSelectedAsync()
    {
        List<CleanupFindingViewModel> selected = SelectedFindings().ToList();
        if (selected.Count == 0)
        {
            return;
        }

        long total = SelectedBytes(selected);
        string message = string.Format(
            CultureInfo.CurrentCulture,
            "Vais enviar {0:N0} pasta(s), com {1}, para a Reciclagem.\n\n" +
            "Fecha antes os browsers e as ferramentas de desenvolvimento. Os ficheiros em uso ficam onde estão.\n\n" +
            "O espaço só fica livre quando esvaziares a Reciclagem.",
            selected.Count,
            ByteSize.Format(total));

        if (!await _dialogs.ConfirmAsync("Enviar para a Reciclagem?", message, "Enviar para a Reciclagem"))
        {
            return;
        }

        IsBusy = true;
        try
        {
            RecycleOutcome outcome = await _recycleBin.RecycleAsync(selected.Select(static f => f.Finding).ToList(), _window.Handle);
            if (outcome.Cancelled)
            {
                Summary = "Operação cancelada. Alguns itens podem já estar na Reciclagem. Analisa de novo para ver os totais certos.";
            }
            else
            {
                RemoveFindings(selected);
                Summary = $"Enviei {ByteSize.Format(total)} para a Reciclagem. Esvazia a Reciclagem para libertar o espaço, e analisa de novo para atualizar os totais.";
            }
        }
        finally
        {
            IsBusy = false;
            UpdateSelection();
            RefreshRecycleBin();
        }
    }

    private bool CanRecycleSelected() => HasSelection && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanEmptyRecycleBin))]
    private async Task EmptyRecycleBinAsync()
    {
        IsBusy = true;
        try
        {
            await _recycleBin.EmptyAsync(_window.Handle);
        }
        finally
        {
            IsBusy = false;
            RefreshRecycleBin();
        }
    }

    private bool CanEmptyRecycleBin() => RecycleBinHasItems && !IsBusy;

    private void RefreshRecycleBin()
    {
        RecycleBinInfo info = _recycleBin.GetInfo();
        RecycleBinHasItems = info.Items > 0;
        RecycleBinText = info.Items > 0
            ? string.Format(CultureInfo.CurrentCulture, "Reciclagem: {0} em {1:N0} itens. Este espaço só fica livre quando a esvaziares.", ByteSize.Format(info.Bytes), info.Items)
            : "A Reciclagem está vazia.";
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
            ? "Nada selecionado"
            : string.Format(CultureInfo.CurrentCulture, "{0:N0} pasta(s) selecionada(s) · {1}", selected.Count, ByteSize.Format(SelectedBytes(selected)));
    }

    private IEnumerable<CleanupFindingViewModel> SelectedFindings() =>
        Groups.SelectMany(static g => g.Findings).Where(static f => f.CanSelect && f.IsSelected == true);

    private static long SelectedBytes(IEnumerable<CleanupFindingViewModel> selected) =>
        CleanupAnalyzer.RemoveNested(selected.Select(static f => f.Finding.Node)).Sum(static n => n.TotalAllocatedBytes);

    private void RemoveFindings(IEnumerable<CleanupFindingViewModel> findings)
    {
        foreach (CleanupFindingViewModel finding in findings)
        {
            finding.Group.Remove(finding);
        }

        foreach (CleanupGroupViewModel empty in Groups.Where(static g => g.Findings.Count == 0).ToList())
        {
            Groups.Remove(empty);
        }
    }
}

public sealed partial class CleanupGroupViewModel : ObservableObject
{
    public CleanupGroupViewModel(CleanupGroup group, Action selectionChanged, Action<string> openFolder)
    {
        CleanupRule rule = group.Rule;
        Risk = rule.Risk;
        Name = rule.Name;
        Description = rule.Description;
        Advice = rule.Advice ?? string.Empty;
        CanRecycle = rule.CanRecycle;
        RiskText = rule.Risk switch
        {
            CleanupRisk.Safe => "Seguro",
            CleanupRisk.Review => "Rever",
            _ => "Não apagar",
        };

        foreach (CleanupFinding finding in group.Findings)
        {
            Findings.Add(new CleanupFindingViewModel(this, finding, selectionChanged, openFolder));
        }

        TotalText = string.Empty;
        CountText = string.Empty;
        UpdateTotals();
    }

    public CleanupRisk Risk { get; }

    public string RiskText { get; }

    public string Name { get; }

    public string Description { get; }

    public string Advice { get; }

    public bool HasAdvice => Advice.Length > 0;

    public bool CanRecycle { get; }

    public ObservableCollection<CleanupFindingViewModel> Findings { get; } = [];

    [ObservableProperty]
    public partial string TotalText { get; set; }

    [ObservableProperty]
    public partial string CountText { get; set; }

    public void Remove(CleanupFindingViewModel finding)
    {
        Findings.Remove(finding);
        UpdateTotals();
    }

    private void UpdateTotals()
    {
        TotalText = ByteSize.Format(Findings.Sum(static f => f.Finding.AllocatedBytes));
        CountText = Findings.Count == 1
            ? "1 pasta"
            : string.Format(CultureInfo.CurrentCulture, "{0:N0} pastas", Findings.Count);
    }
}

public sealed partial class CleanupFindingViewModel : ObservableObject
{
    private readonly Action? _selectionChanged;
    private readonly Action<string> _openFolder;

    public CleanupFindingViewModel(CleanupGroupViewModel group, CleanupFinding finding, Action selectionChanged, Action<string> openFolder)
    {
        // Set before the callback is wired, so building the list does not recount the selection.
        IsSelected = false;
        Group = group;
        Finding = finding;
        _selectionChanged = selectionChanged;
        _openFolder = openFolder;
        Path = finding.FullPath;
        SizeText = ByteSize.Format(finding.AllocatedBytes);
        CanSelect = group.CanRecycle;
    }

    public CleanupGroupViewModel Group { get; }

    public CleanupFinding Finding { get; }

    public string Path { get; }

    public string SizeText { get; }

    public bool CanSelect { get; }

    /// <summary>Nullable because CheckBox.IsChecked is nullable.</summary>
    [ObservableProperty]
    public partial bool? IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool? value) => _selectionChanged?.Invoke();

    [RelayCommand]
    private void Open() => _openFolder(Path);
}
