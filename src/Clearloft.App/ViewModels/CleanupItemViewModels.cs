using System.Collections.ObjectModel;
using Clearloft.Cleanup;
using Clearloft.Core;
using Clearloft.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Clearloft.App.ViewModels;

public sealed partial class CleanupGroupViewModel : ObservableObject
{
    public CleanupGroupViewModel(CleanupGroup group, Action selectionChanged, Action<string> openFolder)
    {
        CleanupRule rule = group.Rule;
        Risk = rule.Risk;
        Name = rule.Name.Resolve();
        Description = rule.Description.Resolve();
        Advice = rule.Advice?.Resolve() ?? string.Empty;
        CanRecycle = rule.CanRecycle;
        RiskText = rule.Risk switch
        {
            CleanupRisk.Safe => Loc.Get("Risk_Safe"),
            CleanupRisk.Review => Loc.Get("Risk_Review"),
            _ => Loc.Get("Risk_Protected"),
        };

        foreach (CleanupFinding finding in group.Findings)
        {
            Findings.Add(new CleanupFindingViewModel(this, finding, selectionChanged, openFolder));
        }

        TotalText = ByteSize.Format(group.TotalAllocatedBytes);
        CountText = Findings.Count == 1
            ? Loc.Get("Cleanup_OneFolder")
            : Loc.Format("Cleanup_Folders", Findings.Count);
    }

    public CleanupRisk Risk { get; }

    public string RiskText { get; }

    public string Name { get; }

    public string Description { get; }

    public string Advice { get; }

    public bool HasAdvice => Advice.Length > 0;

    public bool CanRecycle { get; }

    public string TotalText { get; }

    public string CountText { get; }

    public ObservableCollection<CleanupFindingViewModel> Findings { get; } = [];

    /// <summary>Call it when the group leaves the list: a hidden list can keep it, and with it the whole tree of its scan.</summary>
    public void Release()
    {
        foreach (CleanupFindingViewModel finding in Findings)
        {
            finding.Release();
        }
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
        AllocatedBytes = finding.AllocatedBytes;
        SizeText = ByteSize.Format(AllocatedBytes);
        DetailText = finding.File is { } file
            ? Loc.Format("Cleanup_Modified", file.LastWriteTimeUtc.ToLocalTime())
            : string.Empty;
        CanSelect = group.CanRecycle;
        OpenText = Loc.Get("Cleanup_Open");
    }

    public CleanupGroupViewModel Group { get; }

    /// <summary>What the rule found, or null after <see cref="Release"/>.</summary>
    public CleanupFinding? Finding { get; private set; }

    public string Path { get; }

    /// <summary>
    /// The size that the row shows. The folder of the finding can get new numbers later, when it is refreshed alone.
    /// </summary>
    public long AllocatedBytes { get; }

    public string SizeText { get; }

    /// <summary>For a file: when it was last modified. Empty for a folder.</summary>
    public string DetailText { get; }

    public string OpenText { get; }

    public bool CanSelect { get; }

    /// <summary>Nullable because CheckBox.IsChecked is nullable.</summary>
    [ObservableProperty]
    public partial bool? IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool? value) => _selectionChanged?.Invoke();

    public void Release() => Finding = null;

    [RelayCommand]
    private void Open() => _openFolder(Path);
}
