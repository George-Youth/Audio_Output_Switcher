using System.Windows;
using System.Windows.Input;
using Wpf = System.Windows.Controls;

namespace AudioSwitcher;

internal partial class ShellView
{
    private sealed record AppMenuState(AppRow Row, bool CanMoveUp, bool CanMoveDown, bool CanReset, bool Pinned)
    {
        public string PinLabel => Pinned ? "取消置顶" : "置顶";
    }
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
        bool up = index > 0 && rows[index - 1].IsPinned == row.IsPinned;
        bool down = index + 1 < rows.Count && rows[index + 1].IsPinned == row.IsPinned;
        var state = new AppMenuState(row, up, down, config.Rules.ContainsKey(row.Key), row.IsPinned);
        if (!state.Equals(menu.DataContext)) menu.DataContext = state;
    }

    private void ToggleMenuPin(object sender, RoutedEventArgs e)
    {
        if (sender is not Wpf.MenuItem { DataContext: AppMenuState state } || !rows.Contains(state.Row)) return;
        var row = state.Row;
        Save(config =>
        {
            config.PinnedApps.RemoveAll(app => Keys.Equals(app.Key, row.Key));
            if (!state.Pinned) config.PinnedApps.Insert(0, new PinnedApp(row.Key, row.OriginalName));
        });
    }

    private void MoveMenuAppUp(object sender, RoutedEventArgs e) => MoveMenuApp(sender, -1);
    private void MoveMenuAppDown(object sender, RoutedEventArgs e) => MoveMenuApp(sender, 1);

    private void EditMenuAlias(object sender, RoutedEventArgs e)
    {
        if (sender is Wpf.MenuItem { DataContext: AppMenuState state }) EditAppAlias(state.Row);
    }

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
