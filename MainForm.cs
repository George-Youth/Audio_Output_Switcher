using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms.Integration;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Wpf = System.Windows.Controls;

namespace AudioSwitcher;

internal sealed class MainForm : Form
{
    private readonly RouterController router;
    private readonly NotifyIcon tray;
    private readonly Icon appIcon;
    private bool quitting, released;
    internal ShellView Shell { get; }
    internal Wpf.ContextMenu TrayMenu { get; }

    public MainForm(RouterController router, bool startInTray = false)
    {
        this.router = router;
        Text = "音频输出切换器";
        BackColor = Color.FromArgb(235, 228, 246);
        AutoScaleMode = AutoScaleMode.None; // The hosted WPF layout uses device-independent units.
        StartPosition = FormStartPosition.CenterScreen;
        var working = Screen.FromPoint(Cursor.Position).WorkingArea.Size;
        Size WindowSize(int width, int height) => new(Math.Min(working.Width, LogicalToDeviceUnits(width)),
            Math.Min(working.Height, LogicalToDeviceUnits(height)));
        MinimumSize = WindowSize(570, 435);
        Size = WindowSize(1110, 714);
        appIcon = MakeIcon();
        Icon = appIcon;
        if (startInTray) Opacity = 0;
        Shell = new ShellView(router);
        Controls.Add(new ElementHost { Dock = DockStyle.Fill, Child = Shell });
        router.Changed += Shell.Render;

        TrayMenu = new Wpf.ContextMenu
        {
            Style = (System.Windows.Style)Shell.FindResource("GlassContextMenu"),
            Placement = PlacementMode.MousePoint
        };
        AutomationProperties.SetAutomationId(TrayMenu, "TrayMenu");
        AddTrayAction("打开音频输出切换器", "\uE8A7", "TrayShow", ShowFromTray);
        AddTrayAction("退出", "\uE7E8", "TrayExit", () => { quitting = true; Close(); });
        TrayMenu.Opened += (_, _) =>
        {
            // The main window may be hidden. Activate the popup itself so it can
            // accept keyboard input and dismiss when the user clicks elsewhere.
            if (System.Windows.PresentationSource.FromVisual(TrayMenu) is HwndSource popup)
                SetForegroundWindow(popup.Handle);
            TrayMenu.Focus();
        };
        tray = new NotifyIcon { Icon = appIcon, Text = Text, Visible = true };
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) ShowFromTray();
            else if (e.Button == MouseButtons.Right) OpenTrayMenu();
        };
        if (IsHandleCreated) ApplyCaptionTheme();
        FormClosing += (_, e) =>
        {
            Shell.FlushEdits();
            if (e.CloseReason == CloseReason.UserClosing && !quitting && router.Config.MinimizeToTrayOnClose)
            {
                e.Cancel = true;
                Hide();
            }
        };
        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized) { Shell.FlushEdits(); Hide(); }
        };
        Shown += (_, _) =>
        {
            if (startInTray) { Hide(); Opacity = 1; }
            router.Refresh();
        };
    }

    private void AddTrayAction(string title, string glyph, string id, Action run)
    {
        var item = new Wpf.MenuItem
        {
            Header = title, Icon = glyph, Style = (System.Windows.Style)Shell.FindResource("GlassMenuItem")
        };
        AutomationProperties.SetAutomationId(item, id);
        item.Click += (_, _) =>
        {
            TrayMenu.IsOpen = false;
            run();
        };
        TrayMenu.Items.Add(item);
    }

    internal void OpenTrayMenu() => TrayMenu.IsOpen = true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyCaptionTheme();
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        if (IsHandleCreated) ApplyCaptionTheme();
    }

    private void ApplyCaptionTheme()
    {
        if (Shell == null || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        void SetColor(int attribute, string resource)
        {
            int color = -1; // DWMWA_COLOR_DEFAULT restores the OS high-contrast colors.
            if (!SystemInformation.HighContrast && Shell.FindResource(resource) is System.Windows.Media.SolidColorBrush brush)
                color = brush.Color.R | brush.Color.G << 8 | brush.Color.B << 16;
            DwmSetWindowAttribute(Handle, attribute, ref color, sizeof(int));
        }
        SetColor(35, "SoftAccent"); // DWMWA_CAPTION_COLOR
        SetColor(36, "Ink");        // DWMWA_TEXT_COLOR
    }

    internal void ShowFromTray()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !released)
        {
            released = true;
            router.Changed -= Shell.Render;
            TrayMenu.IsOpen = false;
            tray.Visible = false;
            tray.Dispose();
            appIcon.Dispose();
        }
        base.Dispose(disposing);
    }

    private static Icon MakeIcon()
    {
        using var image = new Bitmap(32, 32);
        using var graphics = Graphics.FromImage(image);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var fill = new LinearGradientBrush(new Rectangle(0, 0, 32, 32),
            Color.FromArgb(91, 54, 155), Color.FromArgb(153, 118, 197), 45);
        graphics.FillEllipse(fill, 0, 0, 32, 32);
        using var pen = new Pen(Color.White, 2.3f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        foreach (var (x, height) in new[] { (6, 5), (11, 12), (16, 19), (21, 10), (26, 5) })
            graphics.DrawLine(pen, x, 16f - height / 2f, x, 16f + height / 2f);
        var handle = image.GetHicon();
        try { using var icon = Icon.FromHandle(handle); return (Icon)icon.Clone(); }
        finally { DestroyIcon(handle); }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
