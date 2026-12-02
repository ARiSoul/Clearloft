using Clearloft.App.Controls;
using Clearloft.App.Services;
using Clearloft.Core.Treemap;
using Clearloft.Localization;
using Clearloft.App.ViewModels;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace Clearloft.App;

public sealed partial class MainWindow : Window
{
    /// <summary>The smallest window, in device-independent pixels, where every list column fits.</summary>
    private const double MinimumWidth = 960;

    private const double MinimumHeight = 600;

    private bool _loaded;

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);
    /// <summary>The first column of the Folders header after the Name, bar and percentage columns.</summary>
    private const int FirstFixedFolderColumn = 3;

    private readonly ColumnLayout _folderColumns;
    private bool _closed;

    public MainWindow(MainViewModel viewModel, MemoryViewModel memory, WindowContext windowContext)
    {
        ViewModel = viewModel;
        Memory = memory;
        InitializeComponent();
        MemoryContent.ViewModel = memory;
        MemoryContent.RestartAsAdministratorCommand = viewModel.RestartAsAdministratorCommand;

        windowContext.Handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        windowContext.WindowId = AppWindow.Id;
        RootGrid.Loaded += (_, _) => windowContext.XamlRoot = RootGrid.XamlRoot;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.Resize(new SizeInt32(1280, 820));

        // Narrower than this, the number columns of the folder and file lists are cut at the right edge
        // (the drives pane, a 160 px name and the number columns no longer fit).
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter overlapped)
        {
            double scale = GetDpiForWindow(windowContext.Handle) / 96.0;
            overlapped.PreferredMinimumWidth = (int)Math.Round(MinimumWidth * scale);
            overlapped.PreferredMinimumHeight = (int)Math.Round(MinimumHeight * scale);
        }
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Clearloft.ico"));

        TreemapLegend.Background = TreemapControl.CreateLegendBrush();
        LegendSmallest.Text = SizeScale.SmallestShare.ToString("P2", System.Globalization.CultureInfo.CurrentCulture);
        LegendLargest.Text = 1.0.ToString("P0", System.Globalization.CultureInfo.CurrentCulture);

        // The Memory view polls only while it is shown in a window that is not minimised. A minimise does
        // not swap the presenter, so check its state on every change, and on VisibilityChanged (raised on
        // minimise and restore). SetVisible ignores repeats.
        AppWindow.Changed += (_, _) => UpdateMemoryVisibility();
        VisibilityChanged += (_, _) => UpdateMemoryVisibility();
        Closed += (_, _) =>
        {
            _closed = true;
            UpdateMemoryVisibility();
        };

        // The first launch asks for the Memory view before the window has loaded: show it once loaded.
        ViewModel.MemoryRequested += _ =>
        {
            if (_loaded)
            {
                ShowMemory(ViewModel.TakePendingMemoryAppId());
            }
        };
        RootGrid.Loaded += (_, _) =>
        {
            _loaded = true;
            ShowMemory(ViewModel.TakePendingMemoryAppId());
        };

        ViewModel.FolderSearchClearRequested += FolderSearchBox.Clear;
        ViewModel.FileSearchClearRequested += FileSearchBox.Clear;
        ViewModel.FolderRowRevealRequested += RevealFolderRow;
        _folderColumns = (ColumnLayout)RootGrid.Resources["FolderColumns"];
        DiskContent.SizeChanged += (_, _) => UpdateFolderColumns();

        ViewModel.LoadDrives();
    }

    public MainViewModel ViewModel { get; }

    public MemoryViewModel Memory { get; }

    /// <summary>Switches to the Memory view and selects the app, if there is a request. An empty id selects nothing.</summary>
    private void ShowMemory(string? appId)
    {
        if (appId is null)
        {
            return;
        }

        ModeSelector.SelectedItem = MemoryMode;
        if (!string.IsNullOrWhiteSpace(appId))
        {
            Memory.Select(appId);
        }
    }

    private void ModeSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        bool memory = sender.SelectedItem == MemoryMode;
        DiskContent.Visibility = Ui.CollapsedIf(memory);
        MemoryContent.Visibility = Ui.VisibleIf(memory);
        UpdateMemoryVisibility();
    }

    private void UpdateMemoryVisibility()
    {
        // After Closed the window is not read again: the order of the checks matters.
        Memory.SetVisible(!_closed
            && ModeSelector.SelectedItem == MemoryMode
            && AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized });
    }

    private void DrivesList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is DriveItemViewModel drive && ViewModel.ScanCommand.CanExecute(drive.RootPath))
        {
            ViewModel.ScanCommand.Execute(drive.RootPath);
        }
    }

    private void Row_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TreeRowViewModel row } && row.CanExpand)
        {
            row.ToggleCommand.Execute(null);
        }
    }

    private void TreemapPath_ItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args) =>
        ViewModel.Treemap.NavigateTo(args.Index);

    private void Treemap_ItemHovered(object? sender, TreemapItem? item) => ViewModel.Treemap.Hover(item);

    private void Treemap_FolderInvoked(object? sender, TreemapItemEventArgs e) => ViewModel.Treemap.ZoomTo(e.Item.Node);

    /// <summary>The same actions as the lists, plus zoom, for the rectangle under the pointer.</summary>
    private void Treemap_ItemContextRequested(object? sender, TreemapItemEventArgs e)
    {
        TreemapItem item = e.Item;
        ItemActionsViewModel actions = ViewModel.ItemActions;
        var reference = new ItemReference(item.Node.GetFullPath(), item.AllocatedBytes);
        var menu = new MenuFlyout();

        if (!item.IsFiles && item.Node.Children.Count > 0)
        {
            var zoom = new MenuFlyoutItem { Text = Loc.Get("Treemap_ZoomIn"), Icon = new FontIcon { Glyph = "\uE71E" } };
            zoom.Click += (_, _) => ViewModel.Treemap.ZoomTo(item.Node);
            menu.Items.Add(zoom);
            menu.Items.Add(new MenuFlyoutSeparator());
        }

        menu.Items.Add(new MenuFlyoutItem
        {
            Text = Loc.Get("Item_ShowInExplorer"),
            Icon = new FontIcon { Glyph = "\uE838" },
            Command = actions.ShowInExplorerCommand,
            CommandParameter = reference,
        });
        menu.Items.Add(new MenuFlyoutItem
        {
            Text = Loc.Get("Item_CopyPath"),
            Icon = new FontIcon { Glyph = "\uE8C8" },
            Command = actions.CopyPathCommand,
            CommandParameter = reference,
        });

        // A files block stands for the files of a folder: it can show the folder, not remove it.
        if (!item.IsFiles && actions.CanRemove(reference.Path))
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(new MenuFlyoutItem
            {
                Text = Loc.Get("Cleanup_Recycle"),
                Icon = new FontIcon { Glyph = "\uE74D" },
                Command = actions.RecycleCommand,
                CommandParameter = reference,
            });
            menu.Items.Add(new MenuFlyoutItem
            {
                Text = Loc.Get("Item_DeleteEllipsis"),
                Icon = new FontIcon { Glyph = "\uE894" },
                Command = actions.DeleteCommand,
                CommandParameter = reference,
            });
        }

        menu.ShowAt(Treemap, e.Position);
    }

    /// <summary>The "⋯" button opens the same menu as a right-click on the row.</summary>
    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement button && VisualTreeHelper.GetParent(button) is UIElement { ContextFlyout: { } flyout })
        {
            flyout.ShowAt(button);
        }
    }

    private void ViewSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        FoldersView.Visibility = Ui.VisibleIf(sender.SelectedItem == FoldersTab);
        FilesView.Visibility = Ui.VisibleIf(sender.SelectedItem == FilesTab);
        TreemapView.Visibility = Ui.VisibleIf(sender.SelectedItem == TreemapTab);
        CleanupView.Visibility = Ui.VisibleIf(sender.SelectedItem == CleanupTab);
    }

    private void FolderSearchBox_QueryChanged(object? sender, string query) => ViewModel.SearchFolders(query);

    private void FileSearchBox_QueryChanged(object? sender, string query) => ViewModel.SearchFiles(query);

    private void FileHeader_SortRequested(object? sender, string column) => ViewModel.SortFilesCommand.Execute(column);

    private void FolderHeader_SortRequested(object? sender, string column) => ViewModel.SortFoldersCommand.Execute(column);

    private void FoldersList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ViewModel.SelectedFolderRow = FoldersList.SelectedItem as TreeRowViewModel;

    private void FolderResultsList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is FolderResultViewModel result)
        {
            ViewModel.RevealFolder(result.Node);
        }
    }

    /// <summary>
    /// Selects a row of the tree and scrolls to it (a reveal, or the selection kept across a sort). A reveal from the
    /// search also moves the keyboard focus to the row: the results list that had it has just collapsed.
    /// </summary>
    private void RevealFolderRow(TreeRowViewModel row, bool focus)
    {
        FoldersList.SelectedItem = row;

        // The list can be shown in this same step (the search just closed): scroll once it has a layout.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(FoldersList.SelectedItem, row))
            {
                FoldersList.ScrollIntoView(row);
                if (focus)
                {
                    // The container exists once the scroll has a layout.
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (ReferenceEquals(FoldersList.SelectedItem, row)
                            && FoldersList.ContainerFromItem(row) is ListViewItem container)
                        {
                            container.Focus(FocusState.Programmatic);
                        }
                    });
                }
            }
        });
    }

    /// <summary>
    /// Hides the "% of parent" bar and percentage when the Name column would go under its minimum width.
    /// The width is the one the rows get: the results column, less the card's margin, border and padding,
    /// less the padding of a row. The content cannot widen it, so the check does not depend on the bar.
    /// </summary>
    private void UpdateFolderColumns()
    {
        double width = DiskContent.ColumnDefinitions[1].ActualWidth
            - ResultsCard.Margin.Left - ResultsCard.Margin.Right
            - ResultsCard.BorderThickness.Left - ResultsCard.BorderThickness.Right
            - ResultsCard.Padding.Left - ResultsCard.Padding.Right
            - FoldersHeader.Padding.Left - FoldersHeader.Padding.Right;

        ColumnDefinitionCollection columns = FoldersHeader.ColumnDefinitions;
        double needed = columns[0].MinWidth + BarColumnSpacer.Width + PercentColumnSpacer.Width
            + (FoldersHeader.ColumnSpacing * (columns.Count - 1));
        for (int i = FirstFixedFolderColumn; i < columns.Count; i++)
        {
            needed += columns[i].Width.Value;
        }

        _folderColumns.BarVisibility = Ui.VisibleIf(width >= needed);
    }
}
