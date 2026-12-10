using System.Windows.Automation;
using W = System.Windows;
using WC = System.Windows.Controls;

namespace AudioSwitcher.Checks;

internal static partial class UiChecks
{
    private static void CheckAppList(MainForm form, RouterController controller, SettingsStore store)
    {
        var shell = form.Shell;
        var list = ById<WC.ListBox>(shell, "AppsList");
        var original = controller.Config;
        var config = original.Copy();
        config.AppOrder = ["player", "browser", "meeting"];
        config.Rules["browser"] = new AppRule { Name = "浏览器", Priority = ["usb"], Volumes = { ["usb"] = 23 } };
        controller.Save(config);
        Wait(() => HasAppOrder(list, "player", "browser", "meeting"), "The sidebar did not restore the configured order.");
        var selected = list.SelectedItem;

        var first = ById<WC.ListBoxItem>(list, "AppRow_player");
        var middleHandle = ById<W.FrameworkElement>(list, "AppHandle_browser");
        var meetingHandle = ById<W.FrameworkElement>(list, "AppHandle_meeting");
        Assert(ReferenceEquals(meetingHandle.Cursor, System.Windows.Input.Cursors.Hand),
            "The sidebar reorder handle is missing the system hand cursor.");
        double middleY = middleHandle.TranslatePoint(default, list).Y;
        double slotHeight = meetingHandle.TranslatePoint(default, list).Y - middleY;
        Assert(slotHeight > 1, "The app rows did not receive distinct layout slots.");
        var drag = new W.DataObject("AudioSwitcher.SidebarAppKey", "meeting");
        var over = SendDrag(first, drag, W.DragDrop.PreviewDragOverEvent);
        Assert(over.Handled && over.Effects == W.DragDropEffects.Move, "The sidebar rejected a valid app drag.");
        if (W.SystemParameters.ClientAreaAnimation)
            Assert(HasAnimatedAncestor(middleHandle, list), "The crossed app did not start a WPF translation animation.");
        bool Shifted() => middleHandle.TranslatePoint(default, list).Y > middleY + slotHeight / 2;
        Wait(Shifted, "The crossed app did not slide into the next slot.");
        Refresh(controller);
        Assert(Shifted() && store.Read().AppOrder.SequenceEqual(config.AppOrder),
            "Refreshing the sidebar altered or committed a drag preview.");
        SendDrag(first, drag, W.DragDrop.DragLeaveEvent, new W.Point(-500, -500));
        Wait(() => Math.Abs(middleHandle.TranslatePoint(default, list).Y - middleY) < 1,
            "Leaving the sidebar did not restore the original positions.");
        Assert(store.Read().AppOrder.SequenceEqual(config.AppOrder), "Leaving a drag changed the saved order.");

        SendDrag(first, drag, W.DragDrop.PreviewDragOverEvent);
        SendDrag(first, drag, W.DragDrop.DropEvent);
        Wait(() => store.Read().AppOrder.SequenceEqual(["meeting", "player", "browser"])
            && HasAppOrder(list, "meeting", "player", "browser"), "Dropping an app did not save and display the new order.");
        Assert(ReferenceEquals(selected, list.SelectedItem), "Reordering changed the selected application.");

        var menu = OpenAppMenu(list, "meeting");
        Assert(!AppAction(menu, "AppMoveUp").IsEnabled && !AppAction(menu, "AppDeleteConfig").IsEnabled,
            "The first app with no audio rule offered an invalid menu action.");
        InvokeAppAction(menu, "AppMoveDown");
        Wait(() => store.Read().AppOrder.SequenceEqual(["player", "meeting", "browser"]), "Move down did not save the clicked app's position.");
        menu = OpenAppMenu(list, "browser");
        Assert(!AppAction(menu, "AppMoveDown").IsEnabled, "The bottom app offered to move down.");
        CheckAppMenuPresentation(menu);
        InvokeAppAction(menu, "AppMoveUp");
        Wait(() => store.Read().AppOrder.SequenceEqual(["player", "browser", "meeting"])
            && HasAppOrder(list, "player", "browser", "meeting"), "Move up did not save the clicked app's position.");
        Assert(ReferenceEquals(selected, list.SelectedItem), "Using another app's menu changed the selection.");

        AnswerAppReset(form, OpenAppMenu(list, "browser"), confirm: false);
        var cancelled = store.Read();
        Assert(cancelled.Rules["browser"].Volumes["usb"] == 23 && cancelled.Rules["browser"].Priority.SequenceEqual(["usb"])
            && cancelled.AppOrder.SequenceEqual(config.AppOrder), "Cancelling reset changed the rule or sidebar order.");
        AnswerAppReset(form, OpenAppMenu(list, "browser"), confirm: true);
        Wait(() => !store.Read().Rules.ContainsKey("browser"), "Reset did not clear the clicked app's audio rule.");
        Assert(HasAppOrder(list, "player", "browser", "meeting") && store.Read().AppOrder.SequenceEqual(config.AppOrder)
            && ReferenceEquals(selected, list.SelectedItem) && store.Read().Rules.ContainsKey("player"),
            "Resetting another app changed the sidebar order, selection or selected app's rule.");

        CheckLongAppList(form, controller, store, list);
        controller.Save(original);
        Wait(() => list.Items.Count == 3, "The temporary apps were not removed.");
        Console.WriteLine("PASS: sidebar drag animation, cancel, saved order, menu moves, app reset and long-list scrolling");
    }

    private static void CheckLongAppList(MainForm form, RouterController controller, SettingsStore store, WC.ListBox list)
    {
        var config = controller.Config;
        var extra = Enumerable.Range(0, 18).Select(i => $"offline-{i:00}").ToArray();
        foreach (string key in extra)
            config.Rules[key] = new AppRule { Name = key };
        config.AppOrder = ["player", "browser", "meeting", ..extra];
        controller.Save(config);
        var scroll = Nodes(list).OfType<WC.ScrollViewer>().First();
        Wait(() => list.Items.Count == extra.Length + 3 && scroll.ComputedVerticalScrollBarVisibility == W.Visibility.Visible,
            "The long app list did not show a scrollbar.");
        scroll.ScrollToTop();
        Wait(() => scroll.VerticalOffset < 1, "The long app list did not reach its top.");
        var viewport = Nodes(scroll).OfType<WC.ScrollContentPresenter>().First();
        var edgeDrag = new W.DataObject("AudioSwitcher.SidebarAppKey", "player");
        var bottomEdge = viewport.TranslatePoint(new W.Point(8, viewport.ActualHeight - 2), list);
        SendDrag(list, edgeDrag, W.DragDrop.PreviewDragOverEvent, bottomEdge);
        Wait(() => scroll.VerticalOffset > 40, "Hovering at the bottom edge did not scroll the app list.");
        double offset = scroll.VerticalOffset;
        var topEdge = viewport.TranslatePoint(new W.Point(8, 2), list);
        SendDrag(list, edgeDrag, W.DragDrop.PreviewDragOverEvent, topEdge);
        Wait(() => scroll.VerticalOffset < offset - 10, "Hovering at the top edge did not reverse the scroll.");
        SendDrag(list, edgeDrag, W.DragDrop.DragLeaveEvent, new W.Point(-500, -500));
        Pump();
        Assert(store.Read().AppOrder.SequenceEqual(config.AppOrder),
            "Leaving after edge scrolling committed the temporary reorder.");
        scroll.ScrollToBottom();
        Wait(() => scroll.VerticalOffset > 0 && Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 1,
            "The app list did not reach its bottom.");
        var target = ById<WC.ListBoxItem>(list, "AppRow_" + extra[^2]);
        double top = target.TranslatePoint(default, scroll).Y;
        Assert(top >= -1 && top + target.ActualHeight <= scroll.ActualHeight + 1,
            "The drop target was not visible after scrolling.");
        var drag = new W.DataObject("AudioSwitcher.SidebarAppKey", extra[^1]);
        SendDrag(target, drag, W.DragDrop.PreviewDragOverEvent);
        SendDrag(target, drag, W.DragDrop.DropEvent);
        Wait(() => store.Read().AppOrder.TakeLast(2).SequenceEqual([extra[^1], extra[^2]]),
            "The scrolled sidebar dropped onto the wrong app.");
        var savedOrder = store.Read().AppOrder;
        SelectApp(form.Shell, extra[^1]);
        var reset = ById<WC.Button>(form.Shell, "RouteReset");
        Assert(Equals(reset.Content, "恢复默认配置"), "The routing pane shows a different reset action.");
        WithDialog(form.Shell, "恢复默认配置", () => Click(reset), dialog =>
        {
            var action = ById<WC.Button>(dialog, "DialogConfirm");
            Assert(Equals(action.Content, "恢复默认配置"), "The routing pane reset prompt uses a different action label.");
            Click(action);
        });
        Wait(() => !store.Read().Rules.ContainsKey(extra[^1]) && list.Items.Count == extra.Length + 2,
            "Resetting an offline app's only rule left a stale row in the list.");
        Assert(store.Read().AppOrder.SequenceEqual(savedOrder), "Reset from the routing pane discarded the saved order.");
    }

    private static bool HasAppOrder(WC.ListBox list, params string[] keys) =>
        list.Items.Count == keys.Length && keys.Select((key, i) =>
            list.ItemContainerGenerator.ContainerFromIndex(i) is WC.ListBoxItem row
            && AutomationProperties.GetAutomationId(row) == "AppRow_" + key).All(correct => correct);

    private static WC.ContextMenu OpenAppMenu(WC.ListBox list, string key)
    {
        var row = ById<WC.ListBoxItem>(list, "AppRow_" + key);
        var menu = row.ContextMenu ?? throw new InvalidOperationException("Missing app menu for " + key);
        menu.PlacementTarget = row;
        menu.IsOpen = true;
        Pump();
        return menu;
    }

    private static WC.MenuItem AppAction(WC.ContextMenu menu, string id) =>
        menu.Items.OfType<WC.MenuItem>().Single(item => AutomationProperties.GetAutomationId(item) == id);

    private static void CheckAppMenuPresentation(WC.ContextMenu menu)
    {
        foreach (var (id, caption) in new[] { ("AppMoveUp", "上移"), ("AppMoveDown", "下移"), ("AppDeleteConfig", "恢复默认配置") })
        {
            var item = AppAction(menu, id);
            Assert(Nodes(item).OfType<WC.TextBlock>().Any(text => text.IsVisible && text.Text == caption &&
                text.ActualWidth > 0 && text.ActualHeight > 0),
                $"The open context menu did not display the label {caption}.");
        }

        Assert(Equals(AppAction(menu, "AppDeleteConfig").Icon, "\uE74D"), "The app reset menu item lost its trash icon.");
        var up = AppAction(menu, "AppMoveUp");
        Assert(up.Focus() && up.IsKeyboardFocusWithin, "The enabled move action could not receive keyboard focus.");
        Snapshot(menu, "app-menu.png");
    }

    private static void InvokeAppAction(WC.ContextMenu menu, string id)
    {
        var item = AppAction(menu, id);
        Assert(item.IsEnabled, "Expected enabled menu action " + id);
        item.RaiseEvent(new W.RoutedEventArgs(WC.MenuItem.ClickEvent, item));
        menu.IsOpen = false;
        Pump();
    }

    private static void AnswerAppReset(MainForm form, WC.ContextMenu menu, bool confirm)
    {
        WithDialog(form.Shell, "恢复默认配置", () => InvokeAppAction(menu, "AppDeleteConfig"), dialog =>
        {
            var message = ById<WC.TextBlock>(dialog, "DialogMessage");
            Assert(message.Text.Contains("浏览器"), "The reset prompt did not identify the right-clicked app.");
            var action = ById<WC.Button>(dialog, "DialogConfirm");
            Assert(Equals(action.Content, "恢复默认配置"), "The app menu reset prompt uses a different action label.");
            var cancel = ById<WC.Button>(dialog, "DialogCancel");
            Assert(cancel.IsDefault && cancel.IsCancel, "The reset prompt did not default to cancel.");
            if (!confirm) Snapshot(dialog, "confirm-dialog.png");
            Click(confirm ? action : cancel);
        });
    }
}
