using Microsoft.Win32;

namespace AudioSwitcher;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // The installer runs the published x64 apphost from its temporary folder.
        // Probe the desktop runtime without touching audio, configuration or an existing instance.
        if (args is ["--check-runtime"])
        {
            Environment.ExitCode = Environment.Version.Major == 10 &&
                typeof(System.Windows.Application).Assembly.GetName().Version?.Major == 10 &&
                typeof(Form).Assembly.GetName().Version?.Major == 10 ? 0 : 1;
            return;
        }

        ApplicationConfiguration.Initialize();
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            ShowStartupError("此程序需要 Windows 11。");
            return;
        }
        bool startInTray = args.Contains("--tray", StringComparer.OrdinalIgnoreCase);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\AudioSwitcher.Show.3ff65d46");
        using var single = new Mutex(true, @"Local\AudioSwitcher.3ff65d46", out bool first);
        if (!first)
        {
            if (!startInTray) show.Set();
            return;
        }
        try
        {
            using var dispatcher = new Control();
            _ = dispatcher.Handle;
            using var router = new RouterController(new SettingsStore(SettingsStore.DefaultPath), dispatcher);
            using var window = new MainForm(router, startInTray);
            var showRegistration = ThreadPool.RegisterWaitForSingleObject(show, (_, _) =>
            {
                try { dispatcher.BeginInvoke((Action)window.ShowFromTray); }
                catch (InvalidOperationException) { /* The window has closed. */ }
            }, null, Timeout.Infinite, false);
            try
            {
                router.Start();
                Application.Run(window);
            }
            finally { showRegistration.Unregister(null); }
        }
        catch (Exception ex)
        {
            ShowStartupError($"程序无法启动。\n{ex.Message}\n\n配置文件位置\n{SettingsStore.DefaultPath}");
        }
    }

    private static void ShowStartupError(string message)
    {
        try { MessageDialog.ShowError(null, "音频输出切换器", message); }
        catch (Exception)
        {
            // Startup failures can prevent WPF itself from loading the themed window.
            MessageBox.Show(message, "音频输出切换器", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

internal static class StartupOption
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "AudioOutputSwitcher";
    private static string Command => $"\"{Application.ExecutablePath}\" --tray";

    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return string.Equals(key?.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void Set(bool value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (value) key.SetValue(ValueName, Command);
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
