using System.Windows;

namespace AudioSwitcher;

internal partial class AddDeviceDialog : GlassDialog
{
    internal string? SelectedId => (Devices.SelectedItem as DeviceChoice)?.Id;

    internal AddDeviceDialog(IReadOnlyList<DeviceChoice> options)
    {
        InitializeComponent();
        Devices.ItemsSource = options;
        Devices.SelectedIndex = options.Count > 0 ? 0 : -1;
        Loaded += (_, _) => Devices.Focus();
    }

    private void Confirm(object sender, RoutedEventArgs e)
    {
        if (SelectedId != null) DialogResult = true;
    }
}
