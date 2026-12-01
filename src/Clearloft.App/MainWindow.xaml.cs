using Clearloft.App.Controls;
using Clearloft.App.Services;
using Clearloft.Core.Treemap;
using Clearloft.Localization;
using Clearloft.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace Clearloft.App;

public sealed partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel, WindowContext windowContext)
    {
        ViewModel = viewModel;
        InitializeComponent();

        windowContext.Handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        windowContext.WindowId = AppWindow.Id;
        RootGrid.Loaded += (_, _) => windowContext.XamlRoot = RootGrid.XamlRoot;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.Resize(new SizeInt32(1280, 820));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Clearloft.ico"));

        TreemapLegend.Background = TreemapControl.CreateLegendBrush();
        LegendSmallest.Text = SizeScale.SmallestShare.ToString("P2", System.Globalization.CultureInfo.CurrentCulture);
        LegendLargest.Text = 1.0.ToString("P0", System.Globalization.CultureInfo.CurrentCulture);

        ViewModel.LoadDrives();
    }

    public MainViewModel ViewModel { get; }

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
}
