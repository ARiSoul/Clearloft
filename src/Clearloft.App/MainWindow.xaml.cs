using Clearloft.App.Services;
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
        CleanupView.Visibility = Ui.VisibleIf(sender.SelectedItem == CleanupTab);
    }
}
