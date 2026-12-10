using System.Windows;
using System.Windows.Input;
using Wpf = System.Windows.Controls;

namespace AudioSwitcher;

internal partial class ShellView
{
    private sealed record AppMenuState(AppRow Row, bool CanMoveUp, bool CanMoveDown, bool CanReset);
    private Wpf.ContextMenu? openAppMenu;

    private void AppMenuRightDown(object sender, MouseButtonEventArgs e)
    {
        // Keep the editor on its current app when a different row opens a context menu.
        if (e.OriginalSource is DependencyObject source &&
            Wpf.ItemsControl.ContainerFromElement(Apps, source) is Wpf.ListBoxItem)
            e.Handled = true;
    }

    private void AppMenuOpened(object sender, RoutedEventArgs e)
    {
        var menu = (Wpf.ContextMenu)sender;
        if (menu.PlacementTarget is not FrameworkElement { DataContext: AppRow row })
        {
            menu.IsOpen = false;
            return;
        }
        openAppMenu = menu;
        UpdateAppMenu(menu, row, router.Config);
    }

    private void AppMenuClosed(object sender, RoutedEventArgs e)
    {
        openAppMenu = null;
    }

    private void RefreshOpenAppMenu(SwitcherConfig config)
    {
        if (openAppMenu is { DataContext: AppMenuState state } menu) UpdateAppMenu(menu, state.Row, config);
    }

    private void UpdateAppMenu(Wpf.ContextMenu menu, AppRow row, SwitcherConfig config)
    {
        int index = Apps.Items.IndexOf(row);
        if (index < 0)
        {
            menu.IsOpen = false;
            return;
        }
        var state = new AppMenuState(row, index > 0, index + 1 < Apps.Items.Count, config.Rules.ContainsKey(row.Key));
        if (!state.Equals(menu.DataContext)) menu.DataContext = state;
    }

    private void MoveMenuAppUp(object sender, RoutedEventArgs e) => MoveMenuApp(sender, -1);
    private void MoveMenuAppDown(object sender, RoutedEventArgs e) => MoveMenuApp(sender, 1);

    private void MoveMenuApp(object sender, int step)
    {
        if (sender is not Wpf.MenuItem { DataContext: AppMenuState state }) return;
        int index = Apps.Items.IndexOf(state.Row);
        int destination = index + step;
        if (index >= 0 && destination >= 0 && destination < Apps.Items.Count)
            MoveApp(state.Row.Key, destination);
    }

    private void ResetMenuApp(object sender, RoutedEventArgs e)
    {
        if (sender is not Wpf.MenuItem { DataContext: AppMenuState state } ||
            !router.Config.Rules.ContainsKey(state.Row.Key)) return;
        Routing.ResetAppConfiguration(state.Row.Key, state.Row.Name);
    }
}
