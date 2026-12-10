using System.Windows.Input;
using Clearloft.App.ViewModels;
using Clearloft.Localization;
using Microsoft.UI.Xaml.Controls;

namespace Clearloft.App.Controls;

/// <summary>
/// The actions menu of a file or folder, for Folders, Largest files and Map. Each opening makes a new menu that holds
/// its own item, so a list that changes while the menu is open cannot change what the menu acts on.
/// </summary>
public static class ItemMenu
{
    /// <param name="item">The item of every action in the menu.</param>
    /// <param name="canRefresh">True adds the actions that read the folder again: once, or until the user stops it.</param>
    /// <param name="canRemove">True adds the actions that recycle and delete the item.</param>
    public static MenuFlyout Create(ItemActionsViewModel actions, ItemReference item, bool canRefresh, bool canRemove)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(Entry("Item_ShowInExplorer", "\uE838", actions.ShowInExplorerCommand, item));
        menu.Items.Add(Entry("Item_CopyPath", "\uE8C8", actions.CopyPathCommand, item));
        if (canRefresh)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Entry("Refresh_Folder", "\uE72C", actions.RefreshFolderCommand, item));
            menu.Items.Add(Entry("Follow_Folder", "\uE7B3", actions.FollowFolderCommand, item));
        }

        if (canRemove)
        {
            MenuFlyoutItem delete = Entry("Item_DeleteEllipsis", "\uE894", actions.DeleteCommand, item);
            delete.Icon.Foreground = Ui.CriticalForeground();

            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Entry("Cleanup_Recycle", "\uE74D", actions.RecycleCommand, item));
            menu.Items.Add(delete);
        }

        return menu;
    }

    private static MenuFlyoutItem Entry(string textKey, string glyph, ICommand command, ItemReference item) => new()
    {
        Text = Loc.Get(textKey),
        Icon = new FontIcon { Glyph = glyph },

        // The parameter first: the command checks it when it is set.
        CommandParameter = item,
        Command = command,
    };
}
