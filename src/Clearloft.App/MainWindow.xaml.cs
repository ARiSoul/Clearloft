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
using Windows.Foundation;
using Windows.Graphics;

namespace Clearloft.App;

public sealed partial class MainWindow : Window
{
    /// <summary>The smallest window, in device-independent pixels, where every list column fits.</summary>
    private const double MinimumWidth = 960;

    private const double MinimumHeight = 720;

    private bool _loaded;

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);
    /// <summary>The first column of the Folders header after the Name, bar and percentage columns.</summary>
    private const int FirstFixedFolderColumn = 3;

    private readonly ColumnLayout _folderColumns;
    private bool _closed;

    /// <summary>The scroll position of the Folders list to restore after a refresh, or null when there is none.</summary>
    private double? _folderOffset;

    /// <summary>True when the keyboard focus was in the Folders list before a refresh swapped its rows.</summary>
    private bool _folderListHadFocus;

    private ScrollViewer? _folderScroller;

    /// <summary>The path of the file selected in Largest files before a refresh, or null.</summary>
    private string? _selectedFilePath;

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
        ApplyTheme();
        RootGrid.ActualThemeChanged += (_, _) => UpdateCaptionButtons();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Theme))
            {
                ApplyTheme();
            }
        };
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

        // The Memory view polls, and a follow in the Disk view reads, only while that view is shown in a window that
        // is not minimised. A minimise does not swap the presenter, so check its state on every change, and on
        // VisibilityChanged (raised on minimise and restore). Both view models ignore repeats.
        AppWindow.Changed += (_, _) => UpdateViewVisibility();
        VisibilityChanged += (_, _) => UpdateViewVisibility();
        Closed += (_, _) =>
        {
            _closed = true;
            ViewModel.Close();
            UpdateViewVisibility();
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

        ViewModel.FolderSearchClearRequested += () =>
        {
            // A new scan or a reveal: a scroll position that still waits no longer counts.
            _folderOffset = null;
            FolderSearchBox.Clear();
        };
        ViewModel.FileSearchClearRequested += FileSearchBox.Clear;
        ViewModel.FolderRowRevealRequested += RevealFolderRow;
        ViewModel.FolderRowsReplacing += SaveFolderPlace;
        ViewModel.FolderRowsReplaced += RestoreFolderPlace;
        ViewModel.FolderRowsReplacing += SaveSelectedFile;
        ViewModel.FolderRowsReplaced += RestoreSelectedFile;
        ViewModel.Treemap.RedrawRequested += Treemap.Refresh;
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
        UpdateViewVisibility();
        UpdateMapShown();
    }

    private void UpdateViewVisibility()
    {
        // After Closed the window is not read again: the order of the checks matters.
        bool shown = !_closed && AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        bool memory = shown && ModeSelector.SelectedItem == MemoryMode;
        Memory.SetVisible(memory);
        ViewModel.SetDiskVisible(shown && !memory);
    }

    /// <summary>Tells the map if it is on screen: a hidden map does not draw.</summary>
    private void UpdateMapShown() =>
        Treemap.SetShown(DiskContent.Visibility == Visibility.Visible && TreemapView.Visibility == Visibility.Visible);

    private void DrivesList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is DriveItemViewModel drive)
        {
            var request = new ScanRequest(drive.RootPath);
            if (ViewModel.ScanCommand.CanExecute(request))
            {
                ViewModel.ScanCommand.Execute(request);
            }
        }
    }

    /// <summary>
    /// F5 refreshes, in the Disk view only. An accelerator can fire for the whole window, so check that the view
    /// shows and that no dialog is open over it.
    /// </summary>
    private void RefreshAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (DiskContent.Visibility != Visibility.Visible || IsDialogOpen())
        {
            return;
        }

        args.Handled = true;
        if (ViewModel.RefreshCommand.CanExecute(null))
        {
            ViewModel.RefreshCommand.Execute(null);
        }
    }

    private bool IsDialogOpen() =>
        VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot).Any(static p => p.Child is ContentDialog);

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
        var reference = new ItemReference(item.Node.GetFullPath(), item.AllocatedBytes);

        // A files block stands for the files of a folder: it can show the folder, not refresh or remove it.
        bool canRemove = !item.IsFiles && ViewModel.ItemActions.CanRemove(reference.Path);
        MenuFlyout menu = ItemMenu.Create(ViewModel.ItemActions, reference, canRefresh: !item.IsFiles, canRemove);

        if (!item.IsFiles && item.Node.Children.Count > 0)
        {
            var zoom = new MenuFlyoutItem { Text = Loc.Get("Treemap_ZoomIn"), Icon = new FontIcon { Glyph = "\uE71E" } };
            zoom.Click += (_, _) => ViewModel.Treemap.ZoomTo(reference.Path);
            menu.Items.Insert(0, zoom);
            menu.Items.Insert(1, new MenuFlyoutSeparator());
        }

        menu.ShowAt(Treemap, e.Position);
    }

    /// <summary>A right-click, a long press, Shift+F10 or the Menu key on a row of Folders or Largest files.</summary>
    private void ItemList_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        var list = (ListView)sender;
        if (FindAncestor<ListViewItem>(args.OriginalSource) is not { } container
            || list.ItemFromContainer(container) is not IItemRow row)
        {
            return; // The empty part of the list.
        }

        args.Handled = true;
        if (args.TryGetPosition(list, out Point position))
        {
            ShowItemMenu(list, row, position);
        }
        else
        {
            ShowItemMenuBelow(list, row, container); // The keyboard has no position.
        }
    }

    /// <summary>The "⋯" button opens the same menu as a right-click on the row.</summary>
    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: IItemRow row } button && FindAncestor<ListView>(button) is { } list)
        {
            ShowItemMenuBelow(list, row, button);
        }
    }

    private void ShowItemMenuBelow(ListView list, IItemRow row, FrameworkElement element) =>
        ShowItemMenu(list, row, element.TransformToVisual(list).TransformPoint(new Point(0, element.ActualHeight)));

    /// <summary>
    /// Opens the menu for the item that the row shows now. The menu belongs to the list, not to the row: the rows can
    /// change while it is open, and it must stay open and keep its item.
    /// </summary>
    private void ShowItemMenu(ListView list, IItemRow row, Point position) =>
        ItemMenu.Create(ViewModel.ItemActions, row.Item, row.CanRefresh, row.CanRemove).ShowAt(list, position);

    private static T? FindAncestor<T>(object? element)
        where T : DependencyObject
    {
        var current = element as DependencyObject;
        while (current is not null and not T)
        {
            current = VisualTreeHelper.GetParent(current);
        }

        return current as T;
    }

    private void ViewSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        FoldersView.Visibility = Ui.VisibleIf(sender.SelectedItem == FoldersTab);
        FilesView.Visibility = Ui.VisibleIf(sender.SelectedItem == FilesTab);
        TreemapView.Visibility = Ui.VisibleIf(sender.SelectedItem == TreemapTab);
        CleanupView.Visibility = Ui.VisibleIf(sender.SelectedItem == CleanupTab);
        UpdateMapShown();
    }

    private void FolderSearchBox_QueryChanged(object? sender, string query) => ViewModel.SearchFolders(query);

    private void FileSearchBox_QueryChanged(object? sender, string query) => ViewModel.SearchFiles(query);

    private void FileHeader_SortRequested(object? sender, string column) => ViewModel.SortFilesCommand.Execute(column);

    private void FolderHeader_SortRequested(object? sender, string column) => ViewModel.SortFoldersCommand.Execute(column);

    private void FoldersList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ViewModel.SelectedFolderRow = FoldersList.SelectedItem as TreeRowViewModel;

    private void FolderResultsList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is FolderResultViewModel { Node: { } node })
        {
            ViewModel.RevealFolder(node);
        }
    }

    /// <summary>
    /// Selects a row of the tree and scrolls to it (a reveal, or the selection kept across a sort). A reveal from the
    /// search also moves the keyboard focus to the row: the results list that had it has just collapsed.
    /// </summary>
    private void RevealFolderRow(TreeRowViewModel row, bool focus)
    {
        _folderOffset = null; // This row is the new place, also when the list is hidden now.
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

    private bool IsFoldersListShown =>
        DiskContent.Visibility == Visibility.Visible
        && FoldersView.Visibility == Visibility.Visible
        && FoldersList.Visibility == Visibility.Visible;

    /// <summary>The scroll viewer inside the Folders list. It exists once the list has been shown.</summary>
    private ScrollViewer? FolderScroller => _folderScroller ??= FindScrollViewer(FoldersList);

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if ((child as ScrollViewer ?? FindScrollViewer(child)) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>Before a refresh swaps the rows: a new list of rows starts at the top, without the focus.</summary>
    private void SaveFolderPlace()
    {
        // A position that still waits for the list to show is the one to keep.
        _folderOffset ??= FolderScroller?.VerticalOffset;
        _folderListHadFocus = IsFocusInside(FoldersList);
    }

    private void RestoreFolderPlace()
    {
        FoldersList.SelectedItem = ViewModel.SelectedFolderRow;
        if (IsFoldersListShown)
        {
            // The new rows need a layout before the list can scroll. Doing it now avoids one frame at the top.
            FoldersList.UpdateLayout();
            ApplyFolderOffset();
            if (_folderListHadFocus)
            {
                DispatcherQueue.TryEnqueue(FocusSelectedFolderRow);
            }
        }
        else if (_folderOffset is not null)
        {
            // Another tab, the Memory view or the search results show: a hidden list cannot scroll.
            FoldersList.LayoutUpdated -= FoldersList_LayoutUpdated;
            FoldersList.LayoutUpdated += FoldersList_LayoutUpdated;
        }
    }

    private void SaveSelectedFile() => _selectedFilePath = (FilesList.SelectedItem as LargestFileViewModel)?.Item.Path;

    /// <summary>A file that changed has a new row, so select it again by its path.</summary>
    private void RestoreSelectedFile()
    {
        if (_selectedFilePath is { } path)
        {
            FilesList.SelectedItem = ViewModel.VisibleLargestFiles.FirstOrDefault(
                f => string.Equals(f.Item.Path, path, StringComparison.Ordinal));
        }
    }

    private void FoldersList_LayoutUpdated(object? sender, object e)
    {
        if (_folderOffset is not null && !IsFoldersListShown)
        {
            return;
        }

        FoldersList.LayoutUpdated -= FoldersList_LayoutUpdated;
        ApplyFolderOffset();
    }

    private void ApplyFolderOffset()
    {
        if (_folderOffset is { } offset)
        {
            _folderOffset = null;
            FolderScroller?.ChangeView(null, offset, null, disableAnimation: true);
        }
    }

    /// <summary>Gives the focus back to the selected row. Only when it is in view: the focus scrolls to a row that is not.</summary>
    private void FocusSelectedFolderRow()
    {
        if (FoldersList.SelectedItem is { } row && FoldersList.ContainerFromItem(row) is ListViewItem container)
        {
            double top = container.TransformToVisual(FoldersList).TransformPoint(default).Y;
            if (top >= 0 && top + container.ActualHeight <= FoldersList.ActualHeight)
            {
                container.Focus(FocusState.Programmatic);
            }
        }
    }

    private bool IsFocusInside(DependencyObject parent)
    {
        var element = FocusManager.GetFocusedElement(RootGrid.XamlRoot) as DependencyObject;
        while (element is not null && !ReferenceEquals(element, parent))
        {
            element = VisualTreeHelper.GetParent(element);
        }

        return element is not null;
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

    /// <summary>Applies the chosen theme to the whole window, at once. Null follows the Windows setting.</summary>
    private void ApplyTheme()
    {
        RootGrid.RequestedTheme = ViewModel.Theme switch
        {
            AppThemes.Light => ElementTheme.Light,
            AppThemes.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        UpdateCaptionButtons();
    }

    /// <summary>
    /// Windows draws the minimise, maximise and close buttons in its own theme. Give them the colors of the app's
    /// theme, or they stay light on a dark window (or the other way round).
    /// </summary>
    private void UpdateCaptionButtons()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        bool dark = RootGrid.ActualTheme == ElementTheme.Dark;
        AppWindowTitleBar titleBar = AppWindow.TitleBar;
        Windows.UI.Color foreground = dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonPressedForegroundColor = foreground;
        titleBar.ButtonInactiveForegroundColor = dark
            ? Windows.UI.Color.FromArgb(255, 0x9A, 0x9A, 0x9A)
            : Windows.UI.Color.FromArgb(255, 0x6E, 0x6E, 0x6E);
        titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonHoverBackgroundColor = dark
            ? Windows.UI.Color.FromArgb(0x15, 0xFF, 0xFF, 0xFF)
            : Windows.UI.Color.FromArgb(0x0F, 0x00, 0x00, 0x00);
        titleBar.ButtonPressedBackgroundColor = dark
            ? Windows.UI.Color.FromArgb(0x0B, 0xFF, 0xFF, 0xFF)
            : Windows.UI.Color.FromArgb(0x0A, 0x00, 0x00, 0x00);
    }
}
