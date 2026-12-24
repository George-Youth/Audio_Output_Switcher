global using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using W = System.Windows;
using WC = System.Windows.Controls;

namespace AudioSwitcher.Checks;

internal static partial class UiChecks
{
    internal static void Run()
    {
        string folder = Directory.CreateTempSubdirectory("AudioSwitcher.UI.").FullName;
        string path = Path.Combine(folder, "settings.json");
        var store = new SettingsStore(path);
        var settings = new SwitcherConfig { SpeakerId = "speaker" };
        settings.KnownDevices["monitor"] = "显示器音频";
        settings.DeviceVolumes["speaker"] = 23;
        settings.Rules["player"] = new AppRule
        {
            Name = "音乐播放器", Priority = ["speaker"], Volumes = { ["speaker"] = 55, ["monitor"] = 30 }
        };
        try
        {
            store.Write(settings);
            using var ui = new Control();
            _ = ui.Handle;
            var audio = new SampleAudio();
            using var controller = new RouterController(store, ui, _ => audio);
            using var form = CreateTestForm(controller);
            form.Show();
            var shell = form.Shell;
            SetClientSize(form, shell, 1110, 690);
            controller.Start();
            Wait(() => controller.View.Snapshot.Devices.Count == 2, "The fake device list did not load.");
            SelectApp(shell, "音乐播放器");
            CheckRows(shell, "speaker");
            AddDevice(shell, "monitor");
            CheckRows(shell, "speaker", "monitor");
            Click(ById<WC.Primitives.ButtonBase>(shell, "RouteRemove_monitor"));
            Refresh(controller);
            CheckRows(shell, "speaker");
            Click(ById<WC.Primitives.ButtonBase>(shell, "RouteRemove_speaker"));
            Refresh(controller);
            CheckRows(shell);
            Assert(store.Read().Rules["player"].Priority.Count == 0, "Removing the last priority did not persist.");

            AddDevice(shell, "monitor");
            CheckRows(shell, "monitor");
            var legacy = ById<VolumeEditor>(shell, "RouteVolume_monitor");
            Assert(ById<WC.TextBox>(legacy, "VolumeNumber").Text == "30",
                "Re-adding an endpoint did not restore its remembered volume.");
            ResetPlayerVolume(shell, store, "monitor", 50);
            Assert(store.Read().Rules["player"].Volumes["speaker"] == 55,
                "Resetting an offline output also changed the player's speaker volume.");
            Click(ById<WC.Primitives.ButtonBase>(shell, "RouteRemove_monitor"));
            AddDevice(shell, "speaker");
            ResetPlayerVolume(shell, store, "speaker", 23);
            AddDevice(shell, "usb");
            Wait(() => store.Read().Rules["player"].Priority.SequenceEqual(["speaker", "usb"]), "Adding a device did not persist the priority.");
            DropBefore(shell, "usb", "speaker");
            Wait(() => store.Read().Rules["player"].Priority.SequenceEqual(["usb", "speaker"]), "Dragging the device did not persist the order.");

            Assert(store.Read().Rules["player"].Volumes["usb"] == 50, "New USB output did not inherit the default.");
            ResetPlayerVolume(shell, store, "usb", 50);
            Wait(() => audio.PlayerUsbVolume == 50, "Reset did not apply to the player's active USB session.");
            var volume = ById<VolumeEditor>(shell, "RouteVolume_usb");
            var slider = ById<WC.Slider>(volume, "VolumeSlider");
            var mute = ById<WC.Button>(volume, "ToggleMute");
            var originalIcon = mute.Content;
            Click(mute);
            Wait(() => audio.PlayerUsbVolume == 0, "Mute did not silence the player's session.");
            Assert(slider.Value == 50 && ById<WC.TextBox>(volume, "VolumeNumber").Text == "50" &&
                !Equals(originalIcon, mute.Content) && store.Read().Rules["player"].MutedDevices.Contains("USB"),
                "Mute did not preserve the displayed volume and persist its state.");
            Click(mute);
            Wait(() => audio.PlayerUsbVolume == 50, "Unmute did not restore the saved level.");
            Click(mute);
            Wait(() => audio.PlayerUsbVolume == 0, "Second mute failed.");
            slider.RaiseEvent(new WC.Primitives.DragStartedEventArgs(0, 0) { RoutedEvent = WC.Primitives.Thumb.DragStartedEvent });
            slider.Value = 17;
            Wait(() => audio.PlayerUsbVolume == 17, "Dragging did not immediately unmute.");
            Assert(!Equals(originalIcon, mute.Content), "Volume icon did not follow the slider.");
            controller.Refresh();
            Pump();
            slider.Value = 34;
            slider.RaiseEvent(new WC.Primitives.DragCompletedEventArgs(0, 0, false) { RoutedEvent = WC.Primitives.Thumb.DragCompletedEvent });
            Wait(() => store.Read().Rules["player"].Volumes.GetValueOrDefault("usb") == 34, "The app slider did not automatically save.");
            var number = ById<WC.TextBox>(ById<VolumeEditor>(shell, "RouteVolume_usb"), "VolumeNumber");
            Click(mute);
            Wait(() => audio.PlayerUsbVolume == 0, "Mute before typing failed.");
            number.Focus();
            number.Text = "42";
            Assert(!store.Read().Rules["player"].MutedDevices.Contains("usb"), "Typing did not immediately unmute.");
            controller.Refresh();
            Wait(() => store.Read().Rules["player"].Volumes.GetValueOrDefault("usb") == 42,
                "The numeric draft was lost during refresh or did not automatically save.");
            number.Text = "46";
            SelectApp(shell, "浏览器");
            Wait(() => store.Read().Rules["player"].Volumes.GetValueOrDefault("usb") == 46,
                "An in-progress edit was not saved to its original application during selection.");
            Assert(!store.Read().Rules.ContainsKey("browser"), "Switching apps applied a draft to the wrong app.");
            CheckRows(shell);
            SelectApp(shell, "音乐播放器");
            Snapshot(shell, "routing.png");
            CheckScrolling(shell, controller);
            CheckDragPreview(shell, controller, store);
            CheckAppList(form, controller, store, audio);
            CheckAppAliases(shell, store);
            CheckAppPicker(shell, store);
            CheckErrorPrompt(shell);

            Click(ById<WC.Primitives.ButtonBase>(shell, "OpenSettings"));
            var master = ById<VolumeEditor>(shell, "DefaultVolume:usb");
            Assert(ById<WC.TextBox>(master, "VolumeNumber").Text == "50" &&
                ById<WC.TextBox>(ById<VolumeEditor>(shell, "DefaultVolume:monitor"), "VolumeNumber").Text == "50",
                "An online or offline device without a saved default volume did not default to 50%.");
            Assert(ById<WC.TextBox>(ById<VolumeEditor>(shell, "DefaultVolume:speaker"), "VolumeNumber").Text == "23",
                "The new default replaced an explicitly saved default volume.");
            ById<WC.Slider>(master, "VolumeSlider").Value = 61;
            Wait(() => store.Read().DeviceVolumes.GetValueOrDefault("usb") == 61, "Default slider did not save.");
            number = ById<WC.TextBox>(ById<VolumeEditor>(shell, "DefaultVolume:usb"), "VolumeNumber");
            number.Focus();
            number.Text = "0";
            var defaults = ById<WC.ComboBox>(shell, "DefaultDevice");
            defaults.Focus();
            Wait(() => store.Read().DeviceVolumes.TryGetValue("usb", out var percent) && percent == 0,
                "Default volume did not save zero on end of editing.");
            var startup = ById<W.FrameworkElement>(shell, "AutoStart");
            Assert(startup.IsEnabled, "Startup setting is unavailable.");
            CheckDefaultOutput(shell, defaults, controller, store, audio);
            Snapshot(shell, "settings.png");
            controller.Save(c => c.Rules["browser"] = new AppRule
            {
                Name = "浏览器", Priority = ["usb"], Volumes = { ["usb"] = 73 }
            });
            Click(ById<WC.Button>(shell, "Home"));
            SelectApp(shell, "音乐播放器");
            Assert(ById<WC.Slider>(ById<VolumeEditor>(shell, "RouteVolume_usb"), "VolumeSlider").Value == 46,
                "Changing the device's default volume overwrote a saved app volume before reset.");
            var priority = store.Read().Rules["player"].Priority;
            ResetPlayerVolume(shell, store, "usb", 0);
            var reset = store.Read();
            Assert(reset.Rules["browser"].Volumes["usb"] == 73 && reset.Rules["player"].Volumes["speaker"] == 23 &&
                reset.Rules["player"].Priority.SequenceEqual(priority) && reset.DeviceVolumes["usb"] == 0,
                "Resetting the player's USB volume changed another volume or its output priorities.");
            Click(ById<WC.Button>(shell, "OpenSettings"));
            Click(ById<WC.Primitives.ButtonBase>(ById<VolumeEditor>(shell, "DefaultVolume:usb"), "InheritVolume"));
            Refresh(controller);
            Assert(store.Read().DeviceVolumes.GetValueOrDefault("usb", 50) == 50 &&
                ById<WC.TextBox>(master, "VolumeNumber").Text == "50" && ById<WC.Slider>(master, "VolumeSlider").Value == 50,
                "Resetting default volume did not restore 50% across the saved preference, number and slider.");
            CheckDeleteDevice(shell, controller, store);
            Click(ById<WC.Primitives.ButtonBase>(shell, "OpenSettings"));
            CheckSettingsPage(shell);
            Click(ById<WC.Button>(shell, "Refresh"));
            Refresh(controller);
            CheckSettingsPage(shell);
            Click(ById<WC.Button>(shell, "Home"));
            SelectApp(shell, "音乐播放器");
            Assert(ById<WC.Slider>(ById<VolumeEditor>(shell, "RouteVolume_usb"), "VolumeSlider").Value == 0,
                "The application's reset value did not persist independently of later default volume changes.");
            CheckNavigationRail(form, shell);
            CheckCloseBehavior(form, controller, store);
            Console.WriteLine("PASS: WPF device picker, drag preview and drop order, live slider/numeric autosave, settings, sidebar and tray");
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(folder);
        }
    }

    private static void CheckDefaultOutput(ShellView shell, WC.ComboBox picker, RouterController controller,
        SettingsStore store, SampleAudio audio)
    {
        Assert(picker.Items.Count == 3 && Equals(picker.SelectedValue, "speaker"),
            "Expected the saved speaker, USB headset and automatic mode in the default output picker.");
        SelectDevice(picker, "usb");
        Wait(() => store.Read().SpeakerId == "usb", "Default output selection did not persist.");
        Assert(Nodes(picker).OfType<WC.TextBlock>().Any(t => t.IsVisible && t.Text == "USB 耳机"),
            "The default device picker did not display its selected device name.");

        audio.UsbConnected = false;
        controller.Refresh();
        Wait(() => picker.Items.Count == 2 && Equals(picker.SelectedValue, "") && store.Read().SpeakerId == null,
            "Disconnecting the default output did not remove its option and save automatic mode.");
        Assert(Nodes(picker).OfType<WC.TextBlock>().Any(t => t.IsVisible && t.Text == "自动识别"),
            "The default output picker did not display automatic mode after disconnection.");
        Assert(ById<WC.Button>(shell, "DeleteDevice:usb").IsEnabled,
            "The disconnected headset should still be listed with the offline default volumes.");

        audio.UsbConnected = true;
        controller.Refresh();
        Wait(() => picker.Items.Count == 3, "The reconnected headset was not offered again.");
        Assert(Equals(picker.SelectedValue, "") && store.Read().SpeakerId == null,
            "Reconnecting the old default changed the saved automatic mode.");
        SelectDevice(picker, "usb");
        SelectDevice(picker, "");
        Wait(() => store.Read().SpeakerId == null, "Manually selecting automatic mode did not persist.");
    }

    private static void ResetPlayerVolume(ShellView shell, SettingsStore store, string deviceId, int expected)
    {
        var editor = ById<VolumeEditor>(shell, "RouteVolume_" + deviceId);
        var button = ById<WC.Button>(editor, "InheritVolume");
        Assert(button.IsEnabled, $"Reset was unavailable on the player's {deviceId} output.");
        Click(button);
        Wait(() => store.Read().Rules["player"].Volumes.TryGetValue(deviceId, out int saved) && saved == expected,
            $"Reset did not save the device default volume of {expected}% on the player's {deviceId} output.");
        Assert(ById<WC.TextBox>(editor, "VolumeNumber").Text == expected.ToString() &&
            ById<WC.Slider>(editor, "VolumeSlider").Value == expected, "The reset did not update both volume controls.");
    }

    private static void CheckDeleteDevice(ShellView shell, RouterController controller, SettingsStore store)
    {
        foreach (string id in new[] { "speaker", "usb" })
            Assert(!ById<WC.Button>(shell, "DeleteDevice:" + id).IsEnabled, "An online device can be deleted: " + id);
        var remove = ById<WC.Button>(shell, "DeleteDevice:monitor");
        Assert(remove.IsEnabled, "The offline device cannot be deleted.");
        remove.BringIntoView();
        Pump();
        Snapshot(shell, "master-devices.png");
        WithDialog(shell, "删除离线设备", () => Click(remove), dialog =>
        {
            Assert(ById<WC.TextBlock>(dialog, "DialogMessage").Text.Contains("显示器音频"),
                "The deletion prompt did not identify the offline device.");
            Click(ById<WC.Button>(dialog, "DialogCancel"));
        });
        Assert(store.Read().KnownDevices.ContainsKey("monitor") && remove.IsVisible, "Cancelling deleted the device.");
        WithDialog(shell, "删除离线设备", () => Click(remove), dialog => Click(ById<WC.Button>(dialog, "DialogConfirm")));
        Wait(() => !Visible<WC.Button>(shell, "DeleteDevice:monitor").Any(), "The deleted device is still listed.");
        Refresh(controller);
        Assert(!store.Read().KnownDevices.ContainsKey("monitor") && !Visible<VolumeEditor>(shell, "DefaultVolume:monitor").Any(),
            "The deleted offline device reappeared after refresh.");
    }

    private static MainForm CreateTestForm(RouterController controller, bool startInTray = false) =>
        new(controller, startInTray)
        {
            ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
            Location = new System.Drawing.Point(SystemInformation.VirtualScreen.Right + 80, 0)
        };

    private static void CheckCloseBehavior(MainForm form, RouterController controller, SettingsStore store)
    {
        static object? StartupCommand() => Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run", "AudioOutputSwitcher", null);
        var initialStartupCommand = StartupCommand();
        form.Close();
        Assert(!form.Visible && !form.IsDisposed, "The default close action did not hide the window to the tray.");
        form.ShowFromTray();
        Click(ById<WC.Button>(form.Shell, "OpenSettings"));
        var startup = ById<WC.CheckBox>(form.Shell, "AutoStart");
        bool? initialStartup = startup.IsChecked;
        var behavior = ById<WC.ComboBox>(form.Shell, "CloseBehavior");
        Assert(behavior.SelectedValue is true, "The close selector did not show the default tray behavior.");
        behavior.SelectedValue = false;
        Wait(() => !store.Read().MinimizeToTrayOnClose, "Selecting Exit did not save the close preference.");
        Assert(startup.IsChecked == initialStartup && Equals(StartupCommand(), initialStartupCommand),
            "Selecting Exit changed the logon startup setting.");
        form.Close();
        Wait(() => form.IsDisposed, "Closing the main window in Exit mode did not dispose it.");

        using var loginForm = CreateTestForm(controller, startInTray: true);
        loginForm.Show();
        Wait(() => !loginForm.Visible && !loginForm.IsDisposed, "Starting in the tray was affected by Exit mode.");
        loginForm.ShowFromTray();
        Click(ById<WC.Button>(loginForm.Shell, "OpenSettings"));
        behavior = ById<WC.ComboBox>(loginForm.Shell, "CloseBehavior");
        Assert(behavior.SelectedValue is false, "Reopening settings did not show the saved Exit mode.");
        behavior.SelectedValue = true;
        Wait(() => store.Read().MinimizeToTrayOnClose, "The change back to closing to tray was not saved.");
        Assert(ById<WC.CheckBox>(loginForm.Shell, "AutoStart").IsChecked == initialStartup &&
            Equals(StartupCommand(), initialStartupCommand), "Selecting the tray behavior changed the logon startup setting.");
        loginForm.Close();
        Assert(!loginForm.Visible && !loginForm.IsDisposed, "Closing in tray mode did not keep the app running.");
        CheckTrayMenu(loginForm);
    }

    private static void CheckRows(ShellView shell, params string[] expected)
    {
        Pump();
        const string prefix = "RouteDeviceRow_";
        var actual = Nodes(shell).OfType<W.FrameworkElement>().Where(e => e.IsVisible)
            .Select(AutomationProperties.GetAutomationId).Where(id => id?.StartsWith(prefix, StringComparison.Ordinal) == true)
            .Select(id => id[prefix.Length..]).ToArray();
        Assert(actual.SequenceEqual(expected), $"Expected priority rows [{string.Join(", ", expected)}], found [{string.Join(", ", actual)}].");
    }

    private static void Refresh(RouterController controller)
    {
        bool changed = false;
        void OnChanged() => changed = true;
        controller.Changed += OnChanged;
        try
        {
            controller.Refresh();
            Wait(() => changed, "The refreshed audio snapshot did not reach the UI.");
        }
        finally { controller.Changed -= OnChanged; }
    }

    private static void CheckScrolling(ShellView shell, RouterController controller)
    {
        var scroll = ById<WC.ScrollViewer>(shell, "PriorityScroll");
        double shortHeight = scroll.ActualHeight;
        Assert(scroll.ComputedVerticalScrollBarVisibility != W.Visibility.Visible,
            "Two devices should fit at normal window size.");
        var config = controller.Config;
        var longList = Enumerable.Range(1, 15).Select(i => $"test-output-{i}").ToList();
        config.Rules["player"].Priority = longList;
        controller.Save(config);
        Wait(() => scroll.ComputedVerticalScrollBarVisibility == W.Visibility.Visible && scroll.ScrollableHeight > 0,
            "The priority list did not show a scrollbar when the configured rows exceeded its viewport.");
        Assert(scroll.ActualHeight > shortHeight, "The list did not expand as priorities were added.");
        scroll.ScrollToBottom();
        Wait(() => scroll.VerticalOffset > 0 && Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 1,
            "Could not scroll to the bottom of the priority list.");
        var last = ById<W.FrameworkElement>(scroll, "RouteDeviceRow_" + longList[^1]);
        var top = last.TranslatePoint(new W.Point(), scroll).Y;
        Assert(top >= -1 && top + last.ActualHeight <= scroll.ActualHeight + 1,
            "The last configured device is outside the viewport after scrolling to the bottom.");

        DropBefore(shell, longList[^1], longList[^3]);
        string[] scrolledOrder = [.. longList.Take(longList.Count - 3), longList[^1], longList[^3], longList[^2]];
        Assert(controller.Config.Rules["player"].Priority.SequenceEqual(scrolledOrder),
            "Dropping near the bottom of a scrolled list selected the wrong slot.");

        config.Rules["player"].Priority = ["usb", "speaker"];
        controller.Save(config);
        Wait(() => scroll.ScrollableHeight == 0 && scroll.ComputedVerticalScrollBarVisibility != W.Visibility.Visible,
            "The priority scrollbar did not disappear after the list was shortened.");
        CheckRows(shell, "usb", "speaker");
        Assert(Math.Abs(scroll.ActualHeight - shortHeight) < 1, "The shorter list kept excess vertical space.");
    }

    private static void AddDevice(ShellView shell, string id)
    {
        var add = ById<WC.Primitives.ButtonBase>(shell, "RouteAddDevice");
        WithDialog(shell, "添加输出设备", () => Click(add), dialog =>
        {
            var picker = ById<WC.ComboBox>(dialog, "DevicePicker");
            SelectDevice(picker, id);
            if (id == "usb")
            {
                Snapshot(dialog, "add-device-dialog.png");
                picker.IsDropDownOpen = true;
                Wait(() => picker.ItemContainerGenerator.ContainerFromItem(picker.SelectedItem) is WC.ComboBoxItem { IsVisible: true },
                    "The selected output was not visible in the open dropdown.");
                picker.IsDropDownOpen = false;
            }
            Click(ById<WC.Primitives.ButtonBase>(dialog, "DevicePickerConfirm"));
        });
    }

    private static void DropBefore(ShellView shell, string sourceId, string targetId)
    {
        var row = ById<W.FrameworkElement>(shell, "RouteDeviceRow_" + targetId);
        Assert(row.AllowDrop, "The device row does not accept drag-and-drop.");
        var grip = ById<W.FrameworkElement>(shell, "RouteHandle_" + sourceId);
        var systemHand = System.Windows.Input.Cursors.Hand;
        Assert(ReferenceEquals(grip.Cursor, systemHand),
            "Hovering over the reorder handle should use the Windows hand cursor.");
        var data = new W.DataObject();
        data.SetData("AudioSwitcher.AppKey", "player");
        data.SetData("AudioSwitcher.EndpointId", sourceId);
        var sourceRow = ById<W.FrameworkElement>(shell, "RouteDeviceRow_" + sourceId);
        var over = SendDrag(sourceRow, data, W.DragDrop.PreviewDragOverEvent);
        Assert(over.Handled && over.Effects == W.DragDropEffects.Move,
            "Starting a drag within its original row should offer move feedback.");
        var previousCursor = System.Windows.Forms.Cursor.Current;
        try
        {
            // An offscreen host does not always own the pointer. If it does, compare the
            // active native handle after feedback with WPF's standard Windows hand.
            bool ownsCursor = Mouse.SetCursor(systemHand);
            var handHandle = System.Windows.Forms.Cursor.Current?.Handle;
            if (ownsCursor) Mouse.SetCursor(System.Windows.Input.Cursors.Arrow);
            var move = SendFeedback(grip, over.Effects);
            Assert(move.Handled && !move.UseDefaultCursors,
                "Moving a device should use the grip's hand cursor instead of the OLE move cursor.");
            if (ownsCursor)
                Assert(handHandle.HasValue && System.Windows.Forms.Cursor.Current?.Handle == handHandle,
                    "Drag feedback did not select the Windows hand cursor.");
            var outside = SendFeedback(grip, W.DragDropEffects.None);
            Assert(outside.UseDefaultCursors, "An invalid drop should use system drag feedback.");
        }
        finally { System.Windows.Forms.Cursor.Current = previousCursor; }
        SendDrag(row, data, W.DragDrop.DropEvent);
        Pump();
        Assert(ReferenceEquals(ById<W.FrameworkElement>(shell, "RouteHandle_" + sourceId).Cursor, systemHand),
            "After the drop, hovering over the handle should use the Windows hand cursor.");
    }

    private static void CheckDragPreview(ShellView shell, RouterController controller, SettingsStore store)
    {
        AddDevice(shell, "monitor");
        CheckRows(shell, "usb", "speaker", "monitor");
        var scroll = ById<WC.ScrollViewer>(shell, "PriorityScroll");
        var first = ById<W.FrameworkElement>(scroll, "RouteDeviceRow_usb");
        var last = ById<W.FrameworkElement>(scroll, "RouteDeviceRow_monitor");
        var middleGrip = ById<W.FrameworkElement>(scroll, "RouteHandle_speaker");
        var lastGrip = ById<W.FrameworkElement>(scroll, "RouteHandle_monitor");
        double Top(W.FrameworkElement grip) => grip.TranslatePoint(new W.Point(), scroll).Y;
        double middleTop = Top(middleGrip), lastTop = Top(lastGrip);
        double halfSlot = (lastTop - middleTop) / 2;
        Assert(halfSlot > 1, "Priority rows have no measurable height.");
        bool Shifted() => Top(middleGrip) < middleTop - halfSlot && Top(lastGrip) < lastTop - halfSlot;
        bool Restored() => Math.Abs(Top(middleGrip) - middleTop) < 1 && Math.Abs(Top(lastGrip) - lastTop) < 1;
        bool OriginalSaved() => store.Read().Rules["player"].Priority.SequenceEqual(["usb", "speaker", "monitor"]);

        var data = new W.DataObject();
        data.SetData("AudioSwitcher.AppKey", "player");
        data.SetData("AudioSwitcher.EndpointId", "usb");
        var bottom = new W.Point(4, last.ActualHeight - 1);
        SendDrag(first, data, W.DragDrop.PreviewDragOverEvent);
        SendDrag(last, data, W.DragDrop.PreviewDragOverEvent, bottom);
        if (W.SystemParameters.ClientAreaAnimation)
        {
            Assert(HasAnimatedAncestor(middleGrip, scroll), "Hovering a new slot did not start a card translation animation.");
            Assert(!Shifted(), $"The crossed cards jumped before the first animation frame. " +
                $"Start Y: {middleTop:F1}, {lastTop:F1}; current Y: {Top(middleGrip):F1}, {Top(lastGrip):F1}.");
        }
        Wait(Shifted, "The two crossed device cards did not visibly make room for the dragged device.");
        Refresh(controller);
        Assert(Shifted() && OriginalSaved(), "Refreshing the device list disturbed the drag preview or saved it prematurely.");

        SendDrag(first, data, W.DragDrop.PreviewDragOverEvent);
        Wait(Restored, "Dragging back to the original slot did not restore the other cards.");
        SendDrag(last, data, W.DragDrop.PreviewDragOverEvent, bottom);
        Wait(Shifted, "The preview did not follow the pointer on the second crossing.");
        SendDrag(last, data, W.DragDrop.DragLeaveEvent, new W.Point(-500, -500));
        Wait(Restored, "Leaving the priority list did not return the cards to their saved slots.");
        Assert(OriginalSaved(), "Leaving the drag preview changed the saved order.");

        SendDrag(last, data, W.DragDrop.PreviewDragOverEvent, bottom);
        // Release before the visual transition finishes.
        SendDrag(last, data, W.DragDrop.DropEvent, bottom);
        Wait(() => store.Read().Rules["player"].Priority.SequenceEqual(["speaker", "monitor", "usb"]),
            "The drop did not persist the order shown by the preview.");
        CheckRows(shell, "speaker", "monitor", "usb");
        var movedGrip = ById<W.FrameworkElement>(scroll, "RouteHandle_usb");
        Wait(() => Math.Abs(Top(movedGrip) - lastTop) < 1, "The dropped device card did not settle in its final slot.");
        Click(ById<WC.Primitives.ButtonBase>(shell, "RouteRemove_monitor"));
    }

    private static bool IsAnimated(Transform transform) => transform.HasAnimatedProperties ||
        transform is TransformGroup group && group.Children.Any(IsAnimated);

    private static bool HasAnimatedAncestor(W.DependencyObject child, W.DependencyObject list)
    {
        for (W.DependencyObject? v = child; v != null && v != list; v = VisualTreeHelper.GetParent(v))
            if (v is W.UIElement { RenderTransform: { } transform } && IsAnimated(transform)) return true;
        return false;
    }

    private static W.DragEventArgs SendDrag(W.FrameworkElement row, W.DataObject data, W.RoutedEvent routedEvent, W.Point? point = null)
    {
        // WPF only exposes a framework-internal constructor for OLE drag events. Build the
        // same routed event to exercise the actual target without moving the user's mouse.
        var args = (W.DragEventArgs)Activator.CreateInstance(typeof(W.DragEventArgs),
            BindingFlags.Instance | BindingFlags.NonPublic, null,
            [data, W.DragDropKeyStates.LeftMouseButton, W.DragDropEffects.Move, row, point ?? new W.Point(4, 1)], null)!;
        args.RoutedEvent = routedEvent;
        row.RaiseEvent(args);
        return args;
    }

    private static W.GiveFeedbackEventArgs SendFeedback(W.FrameworkElement grip, W.DragDropEffects effect)
    {
        var args = (W.GiveFeedbackEventArgs)Activator.CreateInstance(typeof(W.GiveFeedbackEventArgs),
            BindingFlags.Instance | BindingFlags.NonPublic, null, [effect, true], null)!;
        args.RoutedEvent = W.DragDrop.PreviewGiveFeedbackEvent;
        grip.RaiseEvent(args);
        return args;
    }

    private static void SelectDevice(WC.ComboBox combo, string id)
    {
        combo.SelectedValue = id;
        Assert(Equals(combo.SelectedValue, id), "Device is missing from picker: " + id);
    }

    private static void SelectApp(ShellView shell, string label)
    {
        var list = ById<WC.ListBox>(shell, "AppsList");
        for (int i = 0; i < list.Items.Count; i++)
        {
            list.ScrollIntoView(list.Items[i]);
            list.UpdateLayout();
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is not WC.ListBoxItem row) continue;
            if (!Nodes(row).OfType<WC.TextBlock>().Any(t => t.Text == label)) continue;
            list.SelectedIndex = i;
            Pump();
            return;
        }
        throw new InvalidOperationException("Application is missing from the sidebar: " + label);
    }

    private static void Click(WC.Primitives.ButtonBase button)
    {
        var peer = UIElementAutomationPeer.CreatePeerForElement(button);
        if (peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke) invoke.Invoke();
        else if (peer?.GetPattern(PatternInterface.Toggle) is IToggleProvider toggle) toggle.Toggle();
        else throw new InvalidOperationException("No click action for " + AutomationProperties.GetAutomationId(button));
        Pump();
    }

    private static T ById<T>(W.DependencyObject root, string id) where T : W.FrameworkElement
    {
        Pump();
        var found = Visible<T>(root, id).SingleOrDefault();
        if (found != null) return found;
        var available = Nodes(root).OfType<W.FrameworkElement>()
            .Where(e => !string.IsNullOrEmpty(AutomationProperties.GetAutomationId(e)))
            .Select(e => $"{AutomationProperties.GetAutomationId(e)}={e.IsVisible}").Take(14);
        var host = root as W.FrameworkElement;
        if (host is { ActualWidth: > 0, ActualHeight: > 0 }) Snapshot(host, "missing-control.png");
        throw new InvalidOperationException($"Could not find visible UI control {id}. " +
            $"Host {host?.ActualWidth:F0}×{host?.ActualHeight:F0}, visible={host?.IsVisible}, loaded={host?.IsLoaded}. " +
            string.Join(", ", available));
    }

    private static IEnumerable<T> Visible<T>(W.DependencyObject root, string id) where T : W.FrameworkElement =>
        Nodes(root).OfType<T>().Where(e => e.IsVisible && AutomationProperties.GetAutomationId(e) == id);

    private static IEnumerable<W.DependencyObject> Nodes(W.DependencyObject parent)
    {
        yield return parent;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var child in Nodes(VisualTreeHelper.GetChild(parent, i)))
                yield return child;
    }

    private static void Pump()
    {
        System.Windows.Forms.Application.DoEvents();
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
    }

    private static void Wait(Func<bool> ready, string message)
    {
        var timer = Stopwatch.StartNew();
        while (!ready())
        {
            Pump();
            if (timer.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException(message);
            Thread.Sleep(15);
        }
        Pump();
    }

    private static void Assert(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void SetClientSize(MainForm form, W.FrameworkElement shell, int width, int height)
    {
        var dpi = VisualTreeHelper.GetDpi(shell);
        form.ClientSize = new System.Drawing.Size((int)Math.Ceiling(width * dpi.DpiScaleX),
            (int)Math.Ceiling(height * dpi.DpiScaleY));
        Pump();
    }

    private static void Snapshot(W.FrameworkElement element, string name)
    {
        string? directory = Environment.GetEnvironmentVariable("AUDIOSWITCHER_PREVIEW_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        element.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth),
            (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        Directory.CreateDirectory(directory);
        using var file = File.Create(Path.Combine(directory, name));
        encoder.Save(file);
    }

    private sealed class SampleAudio : IAudioBackend
    {
        private readonly Dictionary<uint, string> routes = [];
        internal volatile int PlayerUsbVolume = 42;
        internal volatile bool UsbConnected = true;
        internal volatile AudioApp[] ExtraApps = [];
        public AudioSnapshot Scan(IReadOnlyCollection<string> _, IEnumerable<string> listKeys)
        {
            bool connected = UsbConnected;
            List<AudioDevice> devices = [new("speaker", "内置扬声器", true, true)];
            if (connected) devices.Add(new("usb", "USB 耳机", false, false));
            return new(devices,
                [new(101, "player", "音乐播放器", connected ? "usb" : "", PlayerUsbVolume),
                 new(102, "browser", "浏览器", "speaker", 80), new(103, "meeting", "会议", "speaker", 70, false),
                 ..ExtraApps]);
        }
        public string? GetRoute(uint pid) => routes.GetValueOrDefault(pid);
        public void SetRoute(uint pid, string endpointId) => routes[pid] = endpointId;
        public void SetSessionVolume(string deviceId, uint pid, int percent)
        {
            if (deviceId == "usb" && pid == 101) PlayerUsbVolume = percent;
        }
        public void Dispose() { }
    }
}
