using System.ComponentModel;
using System.Windows.Input;
using Clearloft.App.ViewModels;
using Clearloft.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Clearloft.App.Views;

/// <summary>
/// The Memory view. The list selection is kept by app id here, not bound: an in-place update moves
/// items, and the list can drop its selection on a move.
/// </summary>
public sealed partial class MemoryView : UserControl
{
    private MemoryViewModel? _viewModel;
    private bool _applyingSelection;
    private bool _userSelecting;
    private bool _scrollPending;

    public MemoryView()
    {
        InitializeComponent();
        InitializeLayout();
    }

    /// <summary>The divider and the collapse button (MemoryView.Layout.cs).</summary>
    partial void InitializeLayout();

    /// <summary>The view model. Set it once, before the view loads.</summary>
    public MemoryViewModel ViewModel
    {
        get => _viewModel ?? throw new InvalidOperationException("The Memory view has no view model.");
        set
        {
            if (_viewModel is not null)
            {
                throw new InvalidOperationException("The Memory view model is set once.");
            }

            _viewModel = value;
            value.PropertyChanged += ViewModel_PropertyChanged;
            value.Updated += (_, _) => ApplySelection();
            value.AppFilterClearRequested += () =>
            {
                AppSearchBox.Clear();
                GrowingOnlyButton.IsChecked = false;
            };
            UpdateComposition();
        }
    }

    /// <summary>The window's Restart as administrator command, for the button on the admin hint. Set it before the view loads.</summary>
    public ICommand? RestartAsAdministratorCommand { get; set; }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MemoryViewModel.SelectedAppId):
                // A selection from outside the list (a leak notice): show it when the app is in the list.
                _scrollPending = !_userSelecting;
                ApplySelection();
                break;
            case nameof(MemoryViewModel.InUse):
            case nameof(MemoryViewModel.Modified):
            case nameof(MemoryViewModel.Standby):
            case nameof(MemoryViewModel.Free):
                UpdateComposition();
                break;
        }
    }

    private void AppsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // A null selection comes from a move during an update, not from the user: keep the id.
        if (_applyingSelection || AppsList.SelectedItem is not AppMemoryItemViewModel item)
        {
            return;
        }

        _userSelecting = true;
        try
        {
            ViewModel.SelectedAppId = item.Id;
        }
        finally
        {
            _userSelecting = false;
        }
    }

    /// <summary>
    /// The switch also raises Toggled when the binding sets it from a poll: then IsOn equals the view model's value
    /// and nothing is sent. Only a change by the user differs from it.
    /// </summary>
    private void FocusSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        bool on = FocusSwitch.IsOn;
        if (on == ViewModel.FocusOn)
        {
            return;
        }

        if (ViewModel.ToggleFocusCommand.CanExecute(on))
        {
            ViewModel.ToggleFocusCommand.Execute(on);
        }
        else
        {
            FocusSwitch.IsOn = ViewModel.FocusOn;
        }
    }

    /// <summary>Opens the page "How memory works" at its start.</summary>
    private async void HowMemoryWorksLink_Click(object sender, RoutedEventArgs e) =>
        await Controls.MemoryHelp.ShowSafelyAsync(XamlRoot);

    /// <summary>The bar can raise this during <c>InitializeComponent</c>, before the view model is set.</summary>
    private void TabsBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_viewModel is { } viewModel)
        {
            viewModel.ShowsStartupTab = ReferenceEquals(sender.SelectedItem, StartupTabItem);
        }
    }

    /// <summary>
    /// The switch also raises Toggled when the binding sets it from a poll or after a failed change: then IsOn equals
    /// the item's value and nothing is sent. Only a change by the user differs from it.
    /// </summary>
    private async void StartupSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { DataContext: StartupAppItemViewModel item } toggle || toggle.IsOn == item.IsOn)
        {
            return;
        }

        bool on = toggle.IsOn;
        try
        {
            await ViewModel.ChangeStartupAsync(item, on);
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            item.EndChange(sent: false);
        }
    }

    private void AppSearchBox_QueryChanged(object? sender, string query)
    {
        ViewModel.SearchApps(query);
        ApplySelection();
    }

    private void GrowingOnlyButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.SetGrowingOnly(GrowingOnlyButton.IsChecked == true);
        ApplySelection();
    }

    private void AppHeader_SortRequested(object? sender, string column)
    {
        ViewModel.SortAppsCommand.Execute(column);
        ApplySelection();
    }

    private void StartupSearchBox_QueryChanged(object? sender, string query) => ViewModel.SearchStartup(query);

    private void RunningOnlyButton_Click(object sender, RoutedEventArgs e) =>
        ViewModel.SetRunningOnly(RunningOnlyButton.IsChecked == true);

    private void OnOnlyButton_Click(object sender, RoutedEventArgs e) =>
        ViewModel.SetOnOnly(OnOnlyButton.IsChecked == true);

    private void StartupHeader_SortRequested(object? sender, string column) => ViewModel.SortStartupCommand.Execute(column);

    /// <summary>
    /// Selects the item of the selected app id again, if the list lost it (a move, or a filter that hid it and shows it
    /// again), and scrolls to it once. An app that the search or filter hides stays unselected.
    /// </summary>
    private void ApplySelection()
    {
        string? id = ViewModel.SelectedAppId;
        if (string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        AppMemoryItemViewModel? item = ViewModel.VisibleApps.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.Ordinal));
        if (item is null)
        {
            return;
        }

        if (!ReferenceEquals(AppsList.SelectedItem, item))
        {
            _applyingSelection = true;
            try
            {
                AppsList.SelectedItem = item;
            }
            finally
            {
                _applyingSelection = false;
            }
        }

        if (_scrollPending)
        {
            _scrollPending = false;
            AppsList.ScrollIntoView(item);
        }
    }

    /// <summary>The bar columns follow the shares; a zero share gives a zero-width column.</summary>
    private void UpdateComposition()
    {
        MemoryViewModel vm = ViewModel;
        InUseColumn.Width = Star(vm.InUse);
        ModifiedColumn.Width = Star(vm.Modified);
        StandbyColumn.Width = Star(vm.Standby);
        FreeColumn.Width = Star(vm.Free);

        // Without the list counters the bar shows in use and free only.
        ModifiedLegend.Visibility = Ui.VisibleIf(vm.Modified > 0);
        StandbyLegend.Visibility = Ui.VisibleIf(vm.Standby > 0);

        // The collapsed card's legend: the same parts, with their share of physical memory.
        CompactInUse.Text = Share("Memory_Legend_InUse", vm.InUse);
        CompactModified.Text = Share("Memory_Legend_Modified", vm.Modified);
        CompactStandby.Text = Share("Memory_Legend_Standby", vm.Standby);
        CompactFree.Text = Share("Memory_Legend_Free", vm.Free);
        CompactModifiedItem.Visibility = Ui.VisibleIf(vm.Modified > 0);
        CompactStandbyItem.Visibility = Ui.VisibleIf(vm.Standby > 0);
    }

    /// <summary>"In use 45%". A part that exists but rounds to 0% shows as "&lt;1%".</summary>
    private static string Share(string labelKey, double share)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        string percent = share > 0 && share < 0.005 ? "<" + 0.01.ToString("P0", culture) : share.ToString("P0", culture);
        return $"{Clearloft.Localization.Loc.Get(labelKey)} {percent}";
    }

    private static GridLength Star(double share) =>
        share > 0 ? new GridLength(share, GridUnitType.Star) : new GridLength(0);
}
