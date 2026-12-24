using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using W = System.Windows;
using WC = System.Windows.Controls;

namespace AudioSwitcher.Checks;

internal static partial class UiChecks
{
    // Inspect the actual dialog inside ShowDialog's nested dispatcher. All
    // controls and the native owner belong to this isolated test form.
    private static void WithDialog(ShellView shell, string title, Action open, Action<W.Window> inspect)
    {
        var host = (HwndSource)W.PresentationSource.FromVisual(shell)!;
        var owner = Control.FromChildHandle(host.Handle)!.FindForm()!;
        Exception? error = null;
        bool ran = false;
        using var deadline = new System.Threading.Timer(_ =>
        {
            Console.Error.WriteLine($"The test window did not return from {title}.");
            Environment.Exit(1);
        }, null, TimeSpan.FromSeconds(15), Timeout.InfiniteTimeSpan);
        shell.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            W.Window? dialog = null;
            try
            {
                dialog = W.PresentationSource.CurrentSources.Cast<W.PresentationSource>()
                    .Select(source => source.RootVisual).OfType<W.Window>().Single(w => w.IsVisible);
                Assert(dialog.Title == title, $"Expected dialog {title}, found {dialog.Title}.");
                Assert(new WindowInteropHelper(dialog).Owner == owner.Handle, $"{title} has the wrong native owner.");
                var buttons = Nodes(dialog).OfType<WC.Button>().Where(button => button.IsVisible).ToArray();
                if (buttons.SingleOrDefault(button => button.IsCancel) is { } cancel)
                {
                    var confirm = buttons.Single(button => W.Automation.AutomationProperties.GetAutomationId(button)
                        .EndsWith("Confirm", StringComparison.Ordinal));
                    var right = confirm.TranslatePoint(new W.Point(confirm.ActualWidth, confirm.ActualHeight / 2), dialog);
                    var left = cancel.TranslatePoint(new W.Point(0, cancel.ActualHeight / 2), dialog);
                    Assert(left.X >= right.X && Math.Abs(left.Y - right.Y) < 1,
                        $"{title} should place Cancel to the right of the primary action on the same row.");
                }
                inspect(dialog);
                Assert(!dialog.IsVisible, $"{title} stayed open after its action.");
            }
            catch (Exception ex) { error = ex; }
            finally
            {
                if (dialog?.IsVisible == true) dialog.Close();
                ran = true;
            }
        }));
        open();
        Wait(() => ran, $"{title} did not open.");
        if (error != null) throw new InvalidOperationException($"Could not complete {title}.", error);
    }

    private static void CheckAppPicker(ShellView shell, SettingsStore store)
    {
        string path = Environment.ProcessPath!;
        var add = ById<WC.Button>(shell, "AddApplication");
        WithDialog(shell, "添加应用程序", () => Click(add), dialog =>
        {
            var pathBox = ById<WC.TextBox>(dialog, "AppPickerPath");
            Assert(ById<WC.Button>(dialog, "AppPickerBrowse").IsEnabled, "The executable browser was unavailable.");
            Snapshot(dialog, "add-app-dialog.png");
            pathBox.Text = Path.ChangeExtension(path, ".dll");
            var editMenu = pathBox.ContextMenu;
            editMenu.PlacementTarget = pathBox;
            editMenu.IsOpen = true;
            Pump();
            var selectAll = editMenu.Items.OfType<WC.MenuItem>().Single(item => item.Command == ApplicationCommands.SelectAll);
            Assert(selectAll.IsEnabled && selectAll.CommandTarget == pathBox, "The edit menu did not target its text field.");
            var action = UIElementAutomationPeer.CreatePeerForElement(selectAll)!.GetPattern(PatternInterface.Invoke);
            ((IInvokeProvider)action!).Invoke();
            Wait(() => pathBox.SelectionLength == pathBox.Text.Length, "The themed edit menu did not select the path.");
            editMenu.IsOpen = false;
            Click(ById<WC.Button>(dialog, "AppPickerConfirm"));
            Assert(dialog.IsVisible && ById<WC.TextBlock>(dialog, "AppPickerError").Text.Length > 0,
                "An invalid file was accepted without inline feedback.");
            pathBox.Text = path;
            var cancel = ById<WC.Button>(dialog, "AppPickerCancel");
            Assert(cancel.IsCancel, "The app picker is missing its Escape action.");
            Click(cancel);
        });
        Assert(!store.Read().Rules.ContainsKey(path), "Cancelling the app picker added an app.");
        WithDialog(shell, "添加应用程序", () => Click(add), dialog =>
        {
            ById<WC.TextBox>(dialog, "AppPickerPath").Text = $"\"{path}\"";
            Click(ById<WC.Button>(dialog, "AppPickerConfirm"));
        });
        Wait(() => store.Read().Rules.ContainsKey(path), "Adding an executable did not create its rule.");
        var reset = ById<WC.Button>(shell, "RouteReset");
        WithDialog(shell, "恢复默认配置", () => Click(reset), dialog =>
        {
            dialog.RaiseEvent(new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice,
                W.PresentationSource.FromVisual(dialog)!, Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent });
        });
        Assert(store.Read().Rules.ContainsKey(path), "Cancelling reset removed the newly added app.");
        WithDialog(shell, "恢复默认配置", () => Click(reset), dialog => Click(ById<WC.Button>(dialog, "DialogConfirm")));
        Wait(() => !store.Read().Rules.ContainsKey(path), "Confirming reset did not remove the app rule.");
    }

    private static void CheckErrorPrompt(ShellView shell)
    {
        const string message = "无法保存当前配置。";
        WithDialog(shell, "设置保存失败", () => MessageDialog.ShowError(shell, "设置保存失败", message), dialog =>
        {
            Assert(ById<WC.TextBlock>(dialog, "DialogMessage").Text == message, "The error prompt lost the error details.");
            var ok = ById<WC.Button>(dialog, "DialogConfirm");
            Assert(ok.IsDefault, "Enter does not acknowledge the error dialog.");
            Click(ok);
        });
    }

    private static void CheckTrayMenu(MainForm form)
    {
        var menu = form.TrayMenu;
        void Open()
        {
            // A real tray click arrives in a later Windows message, after the
            // hidden host has released focus and mouse capture.
            Wait(() => !form.Visible && !form.ContainsFocus && !form.Capture && Mouse.Captured is null,
                "The hidden form did not release focus and mouse capture.");
            form.BeginInvoke(new Action(form.OpenTrayMenu));
            Wait(() => menu.IsOpen && menu.IsVisible, "The hidden form's tray menu did not open.");
            Assert(!form.Visible, "Opening the tray menu also reopened the main window.");
        }
        void Invoke(string id)
        {
            var item = AppAction(menu, id);
            var peer = UIElementAutomationPeer.CreatePeerForElement(item);
            Assert(peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider, $"The tray action {id} cannot be invoked.");
            ((IInvokeProvider)peer!.GetPattern(PatternInterface.Invoke)!).Invoke();
        }
        Open();
        Assert(AppAction(menu, "TrayShow").IsEnabled && AppAction(menu, "TrayExit").IsEnabled,
            "The tray menu did not expose both actions.");
        Snapshot(menu, "tray-menu.png");
        Invoke("TrayShow");
        Wait(() => form.Visible && !menu.IsOpen && !menu.IsVisible && !menu.IsMouseCaptureWithin,
            "Opening from the tray did not restore the main window and dismiss its menu.");
        form.Close();
        Open();
        Invoke("TrayExit");
        Wait(() => form.IsDisposed, "The tray Exit action did not dispose the test form.");
    }
}
