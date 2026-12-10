using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Forms = System.Windows.Forms;

namespace AudioSwitcher;

internal class GlassDialog : Window
{
    public GlassDialog()
    {
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AudioSwitcher;component/DialogTheme.xaml", UriKind.Relative)
        });
        Style = (Style)FindResource("DialogWindow");
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 48,
            GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(0),
            UseAeroCaptionButtons = false
        });
        CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => Close()));
    }

    internal void AttachOwner(Visual opener)
    {
        if (GetWindow(opener) is { } window) Owner = window;
        else if (PresentationSource.FromVisual(opener) is HwndSource host)
            new WindowInteropHelper(this).Owner = GetAncestor(host.Handle, 2); // GA_ROOT, the WinForms host.
        if (new WindowInteropHelper(this).Owner != 0) WindowStartupLocation = WindowStartupLocation.CenterOwner;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var interop = new WindowInteropHelper(this);
        var handle = interop.Owner != 0 ? interop.Owner : interop.Handle;
        LimitToWorkArea(handle, GetDpiForWindow(handle) / 96.0);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != 0) LimitToWorkArea(handle, newDpi.DpiScaleY);
    }

    private void LimitToWorkArea(nint handle, double scale)
    {
        var area = Forms.Screen.FromHandle(handle).WorkingArea;
        if (scale <= 0) return;
        MaxWidth = area.Width / scale;
        MaxHeight = area.Height / scale;
    }

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }

    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
}
