using System.Windows.Automation;
using W = System.Windows;
using WC = System.Windows.Controls;

namespace AudioSwitcher.Checks;

internal static partial class UiChecks
{
    private static void CheckAppList(MainForm form, RouterController controller, SettingsStore store, SampleAudio audio)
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

        CheckAppActivity(shell, controller, store, audio);
        CheckLongAppList(form, controller, store, list);
        controller.Save(original);
        Wait(() => list.Items.Count == 3, "The temporary apps were not removed.");
        CheckRefreshOrder(shell, controller, audio);
        Console.WriteLine("PASS: sidebar drag animation, cancel, saved order, menu moves, app reset and long-list scrolling");
    }

    private static void CheckAppActivity(ShellView shell, RouterController controller, SettingsStore store, SampleAudio audio)
    {
        var list = ById<WC.ListBox>(shell, "AppsList");
        var selected = list.SelectedItem;
        var original = controller.Config;
        void TogglePin(string key, string label)
        {
            var menu = OpenAppMenu(list, key);
            Assert(Equals(AppAction(menu, "AppTogglePin").Header, label), $"Missing {label} for {key}.");
            InvokeAppAction(menu, "AppTogglePin");
        }

        TogglePin("meeting", "置顶");
        TogglePin("browser", "置顶");
        Wait(() => HasAppOrder(list, "browser", "meeting", "player"), "The newest pin did not come first.");
        Assert(store.Read().PinnedApps.Select(app => app.Key).SequenceEqual(["browser", "meeting"]),
            "Pinned apps were not saved in their displayed order.");
        InvokeAppAction(OpenAppMenu(list, "meeting"), "AppMoveUp");
        Wait(() => HasAppOrder(list, "meeting", "browser", "player") &&
            store.Read().PinnedApps[0].Key == "meeting", "Manual order within the pinned group did not persist.");
        InvokeAppAction(OpenAppMenu(list, "meeting"), "AppMoveDown");
        Wait(() => HasAppOrder(list, "browser", "meeting", "player"), "Could not restore pin order.");
        var lastPin = OpenAppMenu(list, "meeting");
        Assert(!AppAction(lastPin, "AppMoveDown").IsEnabled, "A pinned app could move below the pinned group.");
        lastPin.IsOpen = false;
        var firstRegular = OpenAppMenu(list, "player");
        Assert(!AppAction(firstRegular, "AppMoveUp").IsEnabled, "An app could move above the pinned group.");
        firstRegular.IsOpen = false;
        var top = ById<WC.ListBoxItem>(list, "AppRow_browser");
        var drag = new W.DataObject("AudioSwitcher.SidebarAppKey", "player");
        SendDrag(top, drag, W.DragDrop.PreviewDragOverEvent);
        SendDrag(top, drag, W.DragDrop.DropEvent);
        Pump();
        Assert(HasAppOrder(list, "browser", "meeting", "player"), "Dragging displaced a pinned app.");

        var radio = new AudioApp(104, "radio", "电台", "speaker", 70, false);
        audio.ExtraApps = [radio];
        controller.Refresh();
        Wait(() => HasAppOrder(list, "browser", "meeting", "radio", "player"),
            "Launching an app did not move it immediately below the pins.");
        InvokeAppAction(OpenAppMenu(list, "radio"), "AppMoveDown");
        Refresh(controller);
        Assert(HasAppOrder(list, "browser", "meeting", "player", "radio"),
            "An unchanged running app jumped back after a manual move.");
        audio.ExtraApps = [radio with { IsActive = true }];
        controller.Refresh();
        Wait(() => HasAppOrder(list, "browser", "meeting", "radio", "player"),
            "Starting playback did not move the app immediately below the pins.");
        InvokeAppAction(OpenAppMenu(list, "radio"), "AppMoveDown");
        Refresh(controller);
        Assert(HasAppOrder(list, "browser", "meeting", "player", "radio"),
            "An unchanged playing app jumped back after a manual move.");
        audio.ExtraApps = [radio];
        controller.Refresh();
        Wait(() => Nodes(ById<WC.ListBoxItem>(list, "AppRow_radio")).OfType<WC.TextBlock>().Any(t => t.Text == "运行中"),
            "The paused app did not return to the running state.");
        Assert(HasAppOrder(list, "browser", "meeting", "player", "radio"), "Pausing playback promoted the app.");

        Click(ById<WC.Button>(shell, "OpenSettings"));
        audio.ExtraApps = [radio, radio with { DeviceId = "usb", IsActive = true }];
        Refresh(controller);
        Click(ById<WC.Button>(shell, "Home"));
        Wait(() => HasAppOrder(list, "browser", "meeting", "radio", "player"),
            "Resuming playback on another endpoint while on the settings page was missed.");

        TogglePin("radio", "置顶");
        audio.ExtraApps = [];
        controller.Refresh();
        Wait(() => HasAppOrder(list, "radio", "browser", "meeting", "player") &&
            Nodes(ById<WC.ListBoxItem>(list, "AppRow_radio")).OfType<WC.TextBlock>().Any(t => t.Text == "未运行"),
            "An exited pinned app did not remain visible at the top.");
        Snapshot(shell, "pinned-apps.png");
        TogglePin("radio", "取消置顶");
        Wait(() => HasAppOrder(list, "browser", "meeting", "player"), "Unpinning left a stale offline app.");
        Assert(ReferenceEquals(selected, list.SelectedItem) && store.Read().PinnedApps.All(app => app.Key != "radio"),
            "Activity or pinning changed the selected app, or unpinning was not saved.");
        controller.Save(original);
        Wait(() => HasAppOrder(list, "player", "browser", "meeting"), "Could not restore the original app list.");
        Console.WriteLine("PASS: app launch and playback ordering, pin persistence, drag boundary and offline pins");
    }

    private static void CheckRefreshOrder(ShellView shell, RouterController controller, SampleAudio audio)
    {
        var list = ById<WC.ListBox>(shell, "AppsList");
        var refresh = ById<WC.Button>(shell, "Refresh");
        var original = controller.Config;
        var radio = new AudioApp(104, "radio", "电台", "speaker", 70);
        controller.Save(config =>
        {
            config.PinnedApps = [new("recorder", "录音机"), new("radio", "电台"), new("chat", "聊天"), new("browser", "浏览器")];
            config.AppOrder = ["video", "meeting", "game", "player"];
            config.Rules["video"] = new AppRule { Name = "视频播放器" };
            config.Rules["game"] = new AppRule { Name = "游戏" };
        });
        audio.ExtraApps = [radio];
        Refresh(controller);
        Wait(() => HasAppOrder(list, "recorder", "radio", "chat", "browser", "video", "meeting", "game", "player") &&
            Nodes(ById<WC.ListBoxItem>(list, "AppRow_radio")).OfType<WC.TextBlock>().Any(t => t.Text == "播放中"),
            "A background scan reordered the two app groups before an explicit refresh.");
        SelectApp(shell, "音乐播放器");
        var selected = list.SelectedItem;
        var manual = controller.Config;

        // The scan triggered by the click sees the radio pause. Equal-state rows keep their prior order.
        audio.ExtraApps = [radio with { IsActive = false }];
        Click(refresh);
        bool Sorted() => HasAppOrder(list, "browser", "radio", "recorder", "chat", "player", "meeting", "video", "game");
        Wait(Sorted, "Refresh did not stably sort each app group using the new audio snapshot.");
        Assert(ReferenceEquals(selected, list.SelectedItem), "Refreshing changed the selected app.");
        Assert(controller.Config.PinnedApps.SequenceEqual(manual.PinnedApps) &&
            controller.Config.AppOrder.SequenceEqual(manual.AppOrder), "Refresh overwrote saved manual positions.");
        Nodes(list).OfType<WC.ScrollViewer>().First().ScrollToTop();
        Pump();
        Snapshot(shell, "refresh-order.png");

        foreach (var (key, name, state, dotColor, textColor) in new[]
        {
            ("browser", "浏览器", "播放中", "#FF0BC45A", "#FF007B32"),
            ("radio", "电台", "运行中", "#FFF2C000", "#FF805E00"),
            ("recorder", "录音机", "未运行", "#FF8B919C", "#FF5D626B")
        })
        {
            SelectApp(shell, name);
            var row = ById<WC.ListBoxItem>(list, "AppRow_" + key);
            var dot = Nodes(row).OfType<System.Windows.Shapes.Ellipse>().Single();
            var label = Nodes(row).OfType<WC.TextBlock>().Single(t => t.Name == "AppState");
            var pin = Nodes(row).OfType<WC.Border>().Single(b => b.Name == "PinMark");
            Assert(dot.Fill.ToString() == dotColor && shell.Routing.StateDot.Fill.ToString() == dotColor
                && label.Foreground.ToString() == textColor && shell.Routing.StateLabel.Foreground.ToString() == textColor
                && shell.Routing.StateLabel.Text == state, "Inconsistent activity indicators for " + key);
            Assert(pin.IsVisible && pin.HorizontalAlignment == W.HorizontalAlignment.Right &&
                pin.VerticalAlignment == W.VerticalAlignment.Top, "The pin is not on the top right of the app icon.");
            if (key == "radio") Snapshot(shell, "pinned-running.png");
        }
        SelectApp(shell, "音乐播放器");
        InvokeAppAction(OpenAppMenu(list, "meeting"), "AppTogglePin");
        Wait(() => HasAppOrder(list, "meeting", "browser", "radio", "recorder", "chat", "player", "video", "game"),
            "A new pin did not precede the last refresh order.");
        var pinnedMenu = OpenAppMenu(list, "meeting");
        Snapshot(pinnedMenu, "pinned-menu.png");
        InvokeAppAction(pinnedMenu, "AppTogglePin");
        Wait(Sorted, "Unpinning an app disrupted the previous refresh order.");

        InvokeAppAction(OpenAppMenu(list, "radio"), "AppMoveUp");
        InvokeAppAction(OpenAppMenu(list, "meeting"), "AppMoveUp");
        Refresh(controller);
        Assert(HasAppOrder(list, "radio", "browser", "recorder", "chat", "meeting", "player", "video", "game"),
            "A background scan undid manual moves after refreshing.");
        Click(ById<WC.Button>(shell, "OpenSettings"));
        var before = controller.View;
        Click(refresh);
        Wait(() => !ReferenceEquals(before, controller.View), "Refresh from settings did not complete a scan.");
        CheckSettingsPage(shell);
        Click(ById<WC.Button>(shell, "Home"));
        Wait(Sorted, "Refreshing from settings did not sort both groups on the home page.");
        audio.ExtraApps = [];
        controller.Save(original);
        Wait(() => list.Items.Count == 3, "Temporary apps remained after the refresh checks.");
        Console.WriteLine("PASS: stable refresh sorting within pinned and regular apps from home and settings");
    }

    private static void CheckLongAppList(MainForm form, RouterController controller, SettingsStore store, WC.ListBox list)
    {
        var config = controller.Config;
        var extra = Enumerable.Range(0, 18).Select(i => $"offline-{i:00}").ToArray();
        foreach (string key in extra)
            config.Rules[key] = new AppRule { Name = key };
        config.AppAliases["player"] = new string('音', 60);
        config.AppOrder = ["player", "browser", "meeting", ..extra];
        controller.Save(config);
        var scroll = Nodes(list).OfType<WC.ScrollViewer>().First();
        Wait(() => list.Items.Count == extra.Length + 3 && scroll.ComputedVerticalScrollBarVisibility == W.Visibility.Visible,
            "The long app list did not show a scrollbar.");
        scroll.ScrollToTop();
        Wait(() => scroll.VerticalOffset < 1, "The long app list did not reach its top.");
        double EditRight(string key)
        {
            var edit = ById<WC.Button>(list, "AppEditAlias_" + key);
            var grip = ById<WC.Button>(list, "AppHandle_" + key);
            double right = edit.TranslatePoint(new W.Point(edit.ActualWidth, 0), list).X;
            Assert(edit.ActualWidth > 0 && right <= grip.TranslatePoint(default, list).X,
                "The sidebar edit button overlaps the reorder handle for " + key);
            return right;
        }
        Assert(Math.Abs(EditRight("player") - EditRight("browser")) < 1,
            "Long and short app names should align their edit buttons at the same right edge.");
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
        foreach (var (id, caption) in new[] { ("AppMoveUp", "上移"), ("AppMoveDown", "下移"),
            ("AppEditAliasMenu", "修改备注名"), ("AppDeleteConfig", "恢复默认配置") })
        {
            var item = AppAction(menu, id);
            Assert(Nodes(item).OfType<WC.TextBlock>().Any(text => text.IsVisible && text.Text == caption &&
                text.ActualWidth > 0 && text.ActualHeight > 0),
                $"The open context menu did not display the label {caption}.");
        }

        Assert(Equals(AppAction(menu, "AppDeleteConfig").Icon, "\uE74D"), "The app reset menu item lost its trash icon.");
        var up = AppAction(menu, "AppMoveUp");
        Assert(up.Focus() && up.IsKeyboardFocusWithin, "The enabled move action could not receive keyboard focus.");
        var edit = AppAction(menu, "AppEditAliasMenu");
        var editIcon = Nodes(edit).OfType<System.Windows.Shapes.Path>().Single();
        Assert(edit.Opacity == 1 && editIcon.Opacity == (edit.IsMouseOver ? 1 : 0.5),
            "The edit menu should dim only its icon.");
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

    private static void CheckAppAliases(ShellView shell, SettingsStore store)
    {
        const string original = "浏览器";
        SelectApp(shell, "音乐播放器");
        var list = ById<WC.ListBox>(shell, "AppsList");
        var selected = list.SelectedItem;
        var menu = OpenAppMenu(list, "browser");
        Edit(() => InvokeAppAction(menu, "AppEditAliasMenu"), "", "  工作浏览器  ", save: true);
        Assert(store.Read().AppAliases.GetValueOrDefault("browser") == "工作浏览器" &&
            !store.Read().Rules.ContainsKey("browser") && ReferenceEquals(selected, list.SelectedItem),
            "Editing an unselected live app's alias selected it or created an audio rule.");

        SelectApp(shell, "工作浏览器");
        Assert(shell.Routing.AppTitle.Text == "工作浏览器", "The routing pane did not display the selected alias.");
        AddDevice(shell, "speaker");
        var rowButton = ById<WC.Button>(list, "AppEditAlias_browser");
        var headerButton = ById<WC.Button>(shell, "RouteEditAlias");
        Assert(rowButton.ToolTip != null && headerButton.ToolTip != null, "An alias edit icon has no tooltip.");
        var rowIcon = Nodes(rowButton).OfType<System.Windows.Shapes.Path>().Single();
        var headerIcon = Nodes(headerButton).OfType<System.Windows.Shapes.Path>().Single();
        // Mouse capture directs WPF hover to the test control without moving the desktop pointer.
        foreach (var hovered in new WC.Button[] { rowButton, headerButton })
        {
            Assert(hovered.CaptureMouse(), "Could not direct the mouse to the alias button.");
            try
            {
                Pump();
                Assert(rowIcon.Opacity == (hovered == rowButton ? 1 : 0.5) &&
                       headerIcon.Opacity == (hovered == headerButton ? 1 : 0.5),
                    "Only the hovered alias icon should be fully opaque.");
            }
            finally { hovered.ReleaseMouseCapture(); }
        }
        Edit(() => Click(rowButton), "工作浏览器", "会议专用", save: true);
        var configured = store.Read().Rules["browser"];
        Assert(configured.Name == original && configured.Priority.SequenceEqual(["speaker"]) &&
            store.Read().AppAliases["browser"] == "会议专用" && shell.Routing.AppTitle.Text == "会议专用",
            "Editing the row alias changed the original app name or routing rule, or left a stale title.");

        Edit(() => Click(headerButton), "会议专用", "未保存", save: false);
        Assert(store.Read().AppAliases["browser"] == "会议专用", "Cancelling the header editor saved a new alias.");
        var reset = ById<WC.Button>(shell, "RouteReset");
        WithDialog(shell, "恢复默认配置", () => Click(reset),
            dialog => Click(ById<WC.Button>(dialog, "DialogConfirm")));
        Assert(!store.Read().Rules.ContainsKey("browser") && store.Read().AppAliases["browser"] == "会议专用",
            "Resetting the audio rule discarded the display alias.");

        Edit(() => Click(headerButton), "会议专用", "   ", save: true);
        SelectApp(shell, original);
        Assert(!store.Read().AppAliases.ContainsKey("browser") && shell.Routing.AppTitle.Text == original,
            "Clearing the alias did not restore the original name in both views.");
        SelectApp(shell, "音乐播放器");
        Console.WriteLine("PASS: all alias edit entry points, persistence, selection, cancel, reset and clear");

        void Edit(Action open, string previous, string draft, bool save)
        {
            WithDialog(shell, "修改备注名", open, dialog =>
            {
                var input = ById<WC.TextBox>(dialog, "AppAliasInput");
                Assert(input.Text == previous, $"Alias for {((AppAliasDialog)dialog).OriginalName.Text}: " +
                    $"expected “{previous}”, got “{input.Text}”.");
                input.Text = draft;
                Click(ById<WC.Button>(dialog, save ? "AppAliasConfirm" : "AppAliasCancel"));
            });
            Pump();
        }
    }
}
