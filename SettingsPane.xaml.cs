using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using Wpf = System.Windows.Controls;

namespace AudioSwitcher;

internal partial class SettingsPane : Wpf.UserControl
{
    private readonly ObservableCollection<DeviceLevel> levels = [];
    private List<Choice<string>> choices = [];
    private bool binding;
    internal Action<Action<SwitcherConfig>>? SaveEdit { get; set; }
    internal Action<string?>? SetDefaultDevice { get; set; }
    internal Action<string, int>? SetMasterVolume { get; set; }
    internal Action<string>? DeleteDevice { get; set; }

    public SettingsPane()
    {
        InitializeComponent();
        CloseBehavior.ItemsSource = new Choice<bool>[] { new(true, "最小化到托盘"), new(false, "退出程序") };
        MasterDevices.ItemsSource = levels;
        IsVisibleChanged += (_, _) => { if (IsVisible) ReadStartup(); };
    }

    internal void Bind(RouterView view, SwitcherConfig config)
    {
        binding = true;
        try
        {
            CloseBehavior.SelectedValue = config.MinimizeToTrayOnClose;
            var devices = UiDevices.Options(config, view);
            List<Choice<string>> next = [new("", "自动识别")];
            if (view.HasCurrentDeviceList)
                next.AddRange(devices.Where(d => d.Online).Select(d => new Choice<string>(d.Id, d.Name)));
            if (!next.SequenceEqual(choices))
            {
                choices = next;
                DefaultDevice.ItemsSource = choices;
            }
            DefaultDevice.SelectedItem = config.SpeakerId is { } manual
                ? choices.FirstOrDefault(choice => string.Equals(choice.Id, manual, StringComparison.OrdinalIgnoreCase))
                : choices[0];
            PendingDefault.Visibility = DefaultDevice.SelectedIndex < 0 ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; i < devices.Count; i++)
            {
                var device = devices[i];
                var row = levels.FirstOrDefault(r => string.Equals(r.Id, device.Id, StringComparison.OrdinalIgnoreCase));
                if (row == null)
                {
                    var id = device.Id;
                    row = new DeviceLevel(id);
                    row.Editor.Edited += value => SetMasterVolume?.Invoke(id, value ?? SwitcherConfig.DefaultDeviceVolume);
                    levels.Insert(i, row);
                }
                else if (levels.IndexOf(row) != i)
                {
                    levels.Move(levels.IndexOf(row), i);
                }
                int volume = config.GetMasterVolume(device.Id);
                row.Update(device, volume, view.CanForgetDevices);
            }
            while (levels.Count > devices.Count) levels.RemoveAt(levels.Count - 1);
            NoDevices.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { binding = false; }
    }

    private void OnDefaultSelected(object sender, Wpf.SelectionChangedEventArgs e)
    {
        if (binding || DefaultDevice.SelectedItem is not Choice<string> choice) return;
        SetDefaultDevice?.Invoke(choice.Id.Length == 0 ? null : choice.Id);
    }

    private void OnCloseBehaviorSelected(object sender, Wpf.SelectionChangedEventArgs e)
    {
        if (binding || CloseBehavior.SelectedItem is not Choice<bool> choice) return;
        SaveEdit?.Invoke(c => c.MinimizeToTrayOnClose = choice.Id);
    }

    private void OnDeleteDevice(object sender, RoutedEventArgs e)
    {
        if (sender is not Wpf.Button { DataContext: DeviceLevel { CanDelete: true } row }) return;
        if (!MessageDialog.Confirm(this, "删除离线设备",
                $"删除「{row.Name}」并清除它的主音量及各应用中与它关联的优先级和音量？", "删除设备")) return;
        if (!row.CanDelete || !levels.Contains(row)) return;
        row.Editor.FlushPending();
        DeleteDevice?.Invoke(row.Id);
    }

    private void ReadStartup()
    {
        try
        {
            AutoStart.IsChecked = StartupOption.Enabled;
            AutoStart.IsEnabled = true;
            StartupError.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            AutoStart.IsEnabled = false;
            ShowStartupError(ex);
        }
    }

    private void OnStartupClick(object sender, RoutedEventArgs e)
    {
        bool enabled = AutoStart.IsChecked == true;
        try
        {
            StartupOption.Set(enabled);
            StartupError.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            AutoStart.IsChecked = !enabled;
            ShowStartupError(ex);
        }
    }

    private void ShowStartupError(Exception ex)
    {
        StartupError.Text = $"无法更新开机自启动设置。{ex.Message}";
        StartupError.Visibility = Visibility.Visible;
    }

    private sealed record Choice<T>(T Id, string Label);

    private sealed class DeviceLevel : INotifyPropertyChanged
    {
        internal string Id { get; }
        public string Name { get; private set; } = "";
        public string Status { get; private set; } = "";
        public bool CanDelete { get; private set; }
        public string DeleteId => "DeleteDevice:" + Id;
        public VolumeEditor Editor { get; } = new();
        public event PropertyChangedEventHandler? PropertyChanged;

        internal DeviceLevel(string id)
        {
            Id = id;
            AutomationProperties.SetAutomationId(Editor, "MasterVolume:" + id);
        }

        internal void Update(DeviceChoice device, int volume, bool canForgetDevices)
        {
            if (Name != device.Name)
            {
                Name = device.Name;
                PropertyChanged?.Invoke(this, new(nameof(Name)));
            }
            string status = device.Online ? "在线" : "离线";
            if (device.Online && device.Volume >= 0) status += $" · 当前 {device.Volume}%";
            if (status != Status)
            {
                Status = status;
                PropertyChanged?.Invoke(this, new(nameof(Status)));
            }
            bool canDelete = !device.Online && canForgetDevices;
            if (CanDelete != canDelete)
            {
                CanDelete = canDelete;
                PropertyChanged?.Invoke(this, new(nameof(CanDelete)));
            }
            Editor.UpdateValue(volume, device.Volume, $"重置主音量为 {SwitcherConfig.DefaultDeviceVolume}%");
        }
    }
}
