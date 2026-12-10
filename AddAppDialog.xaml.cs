using System.Windows;
using Wpf = System.Windows.Controls;

namespace AudioSwitcher;

internal partial class AddAppDialog : GlassDialog
{
    internal string? SelectedPath { get; private set; }

    internal AddAppDialog()
    {
        InitializeComponent();
        Loaded += (_, _) => AppPath.Focus();
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择应用程序", Filter = "应用程序 (*.exe)|*.exe", CheckFileExists = true
        };
        if (ReadPath() is { } path) picker.FileName = path;
        if (picker.ShowDialog(this) == true) AppPath.Text = picker.FileName;
    }

    private string? ReadPath()
    {
        string path = Environment.ExpandEnvironmentVariables(AppPath.Text.Trim().Trim('"'));
        try
        {
            if (!Path.IsPathFullyQualified(path)) return null;
            string fullPath = Path.GetFullPath(path);
            return string.Equals(Path.GetExtension(fullPath), ".exe", StringComparison.OrdinalIgnoreCase)
                && File.Exists(fullPath) ? fullPath : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    private void PathChanged(object sender, Wpf.TextChangedEventArgs e)
    {
        if (PathError != null) PathError.Visibility = Visibility.Collapsed;
    }

    private void Confirm(object sender, RoutedEventArgs e)
    {
        if (ReadPath() is { } path)
        {
            SelectedPath = path;
            DialogResult = true;
            return;
        }
        PathError.Text = "请输入现有 .exe 文件的完整路径，或点击“浏览…”选择文件。";
        PathError.Visibility = Visibility.Visible;
        AppPath.Focus();
    }
}
