using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using Wpf = System.Windows;
using Controls = System.Windows.Controls;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace AudioSwitcher;

internal partial class RoutingPane : Controls.UserControl
{
    private const string AppFormat = "AudioSwitcher.AppKey";
    private const string DeviceFormat = "AudioSwitcher.EndpointId";
    private static readonly StringComparer Ids = StringComparer.OrdinalIgnoreCase;
    private readonly ObservableCollection<DeviceRow> rows = [];
    private string? currentKey;
    private string currentName = "";
    private IReadOnlyList<DeviceChoice> available = [];
    private readonly ReorderList<DeviceRow> reorder;

    internal Action<Action<SwitcherConfig>>? SaveEdit { get; set; }
    internal Action<string>? EditAlias { get; set; }

    public RoutingPane()
    {
        InitializeComponent();
        DeviceRows.ItemsSource = rows;
        reorder = new ReorderList<DeviceRow>(DeviceRows, rows, ReadDragSource,
            (source, target, after) => MovePriority(currentKey!, source.Id, target.Id, after));
    }

    internal void Bind(string? appKey, string? appName, ImageSource? icon, RouterView view, SwitcherConfig config)
    {
        if (!Ids.Equals(currentKey, appKey))
        {
            FlushEditors();
            reorder.ClearPreview(animate: false);
            rows.Clear();
            PriorityScroll.ScrollToTop();
        }
        currentKey = appKey;
        currentName = appName ?? appKey ?? "";
        EmptyPanel.Visibility = appKey is null ? Visibility.Visible : Visibility.Collapsed;
        Details.Visibility = appKey is null ? Visibility.Collapsed : Visibility.Visible;
        if (appKey is null) return;

        var sessions = view.Snapshot.Apps.Where(a => Ids.Equals(a.Key, appKey)).ToList();
        string? alias = config.AppAliases.GetValueOrDefault(appKey);
        AppTitle.Text = alias ?? currentName;
        AppTitle.ToolTip = alias is null ? appKey : $"{alias}\n{appKey}";
        AppIcon.Source = icon;
        GenericIcon.Visibility = icon is null ? Visibility.Visible : Visibility.Hidden;
        StateLabel.Text = AppListOrder.Label(AppListOrder.Activity(sessions));
        RouteStatus.Text = view.Status.TryGetValue(appKey, out var status) && status != "等待应用运行" ? status : "";
        var options = UiDevices.Options(config, view);
        var byId = options.ToDictionary(d => d.Id, Ids);
        var rule = config.Rules.GetValueOrDefault(appKey);
        IReadOnlyList<string> priority = rule?.Priority ?? [];
        available = options.Where(d => !priority.Contains(d.Id, Ids)).ToList();
        AddButton.IsEnabled = available.Count > 0;
        AddButton.ToolTip = available.Count == 0 ? "没有其他已知的输出设备" : null;
        ResetButton.IsEnabled = rule is not null;
        NoDevice.Visibility = priority.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Keep the same editor while a user types, even as device notifications arrive.
        if (reorder.ActiveSource != null && !priority.SequenceEqual(rows.Select(row => row.Id), Ids))
            reorder.ClearPreview(animate: false);
        for (int i = rows.Count - 1; i >= 0; i--)
        {
            if (priority.Contains(rows[i].Id, Ids)) continue;
            rows[i].Editor.FlushPending();
            rows.RemoveAt(i);
        }
        for (int i = 0; i < priority.Count; i++)
        {
            string id = priority[i];
            var row = rows.FirstOrDefault(r => Ids.Equals(id, r.Id));
            if (row is null)
            {
                row = new DeviceRow(id);
                row.Editor.Edited += value => EditVolume(appKey, id, value);
                row.Editor.MuteRequested += level => SaveEdit?.Invoke(config =>
                {
                    if (config.Rules.TryGetValue(appKey, out var current) && current.Priority.Contains(id, Ids))
                        current.ToggleMute(id, level ?? config.GetDefaultVolume(id));
                });
                rows.Insert(i, row);
            }
            else if (rows.IndexOf(row) != i) rows.Move(rows.IndexOf(row), i);

            var d = byId.GetValueOrDefault(id);
            var appSessions = sessions.Where(s => Ids.Equals(s.DeviceId, id)).OrderByDescending(s => s.IsActive).ToList();
            string deviceName = d?.Name ?? config.KnownDevices.GetValueOrDefault(id) ?? id;
            string state = appSessions.Any(s => s.IsActive) ? "正在播放" : d?.Online == true ? "在线" : "离线";
            row.Update(deviceName, $"优先级 {i + 1}  ·  {state}");
            int? saved = rule != null && rule.Volumes.TryGetValue(id, out var percent) ? percent : null;
            int observed = appSessions.FirstOrDefault(s => s.Volume >= 0)?.Volume ?? -1;
            row.Editor.UpdateValue(saved, observed, $"重置为此设备的默认音量（{config.GetDefaultVolume(id)}%）",
                rule?.MutedDevices.Contains(id) == true);
        }
    }

    internal void FlushEditors()
    {
        foreach (var row in rows.ToArray()) row.Editor.FlushPending();
    }

    private void EditVolume(string key, string id, int? level)
    {
        SaveEdit?.Invoke(config =>
        {
            if (!config.Rules.TryGetValue(key, out var rule) || !rule.Priority.Contains(id, Ids)) return;
            rule.SetVolume(id, level ?? config.GetDefaultVolume(id));
        });
    }

    private void AddDevice(object sender, RoutedEventArgs e)
    {
        if (currentKey is not { } key || available.Count == 0) return;
        string name = currentName;
        var dialog = new AddDeviceDialog(available);
        dialog.AttachOwner(this);
        if (dialog.ShowDialog() != true || dialog.SelectedId is not { } id) return;
        SaveEdit?.Invoke(config =>
        {
            if (!config.ReferencesDevice(id)) return;
            if (!config.Rules.TryGetValue(key, out var rule))
                config.Rules[key] = rule = new AppRule { Name = name };
            rule.AddDevice(id, config.GetDefaultVolume(id));
        });
    }

    private void RemoveDevice(object sender, RoutedEventArgs e)
    {
        if (currentKey is not { } key || sender is not FrameworkElement { DataContext: DeviceRow row }) return;
        row.Editor.FlushPending();
        SaveEdit?.Invoke(c => c.Rules.GetValueOrDefault(key)?.Priority.RemoveAll(id => Ids.Equals(id, row.Id)));
    }

    private void ResetApp(object sender, RoutedEventArgs e)
    {
        if (currentKey is { } key) ResetAppConfiguration(key, AppTitle.Text);
    }

    private void EditCurrentAlias(object sender, RoutedEventArgs e)
    {
        if (currentKey is { } key) EditAlias?.Invoke(key);
    }

    internal void ResetAppConfiguration(string key, string name)
    {
        const string action = "恢复默认配置";
        if (!MessageDialog.Confirm(this, action,
                $"清除「{name}」的输出优先级和专属音量，恢复使用默认输出设备？", action)) return;
        FlushEditors();
        SaveEdit?.Invoke(c => c.Rules.Remove(key));
    }

    private DeviceRow? ReadDragSource(Wpf.IDataObject data)
    {
        if (currentKey == null || !Ids.Equals(currentKey, data.GetData(AppFormat, false) as string) ||
            data.GetData(DeviceFormat, false) is not string id) return null;
        return rows.FirstOrDefault(row => Ids.Equals(row.Id, id));
    }

    private void GripDown(object sender, MouseButtonEventArgs e) => reorder.Press(sender, e);
    private void GripMove(object sender, MouseEventArgs e)
    {
        if (currentKey == null) return;
        reorder.TryDrag(sender, e, row =>
        {
            var data = new Wpf.DataObject();
            data.SetData(AppFormat, currentKey);
            data.SetData(DeviceFormat, row.Id);
            return data;
        });
    }

    private void GripFeedback(object sender, Wpf.GiveFeedbackEventArgs e) => ReorderList<DeviceRow>.Feedback(e);
    private void RowsDragOver(object sender, Wpf.DragEventArgs e) => reorder.Over(e);
    private void RowsDragLeave(object sender, Wpf.DragEventArgs e) => reorder.Leave();
    private void RowsDrop(object sender, Wpf.DragEventArgs e) => reorder.Drop(e);

    private void GripKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers != ModifierKeys.Alt || key is not (Key.Up or Key.Down) ||
            currentKey is null || sender is not FrameworkElement { DataContext: DeviceRow row }) return;
        int index = rows.IndexOf(row) + (key == Key.Up ? -1 : 1);
        if (index >= 0 && index < rows.Count)
            MovePriority(currentKey, row.Id, rows[index].Id, key == Key.Down);
        e.Handled = true;
    }

    internal void MovePriority(string appKey, string sourceId, string targetId, bool after)
    {
        if (!Ids.Equals(currentKey, appKey) || Ids.Equals(sourceId, targetId)) return;
        SaveEdit?.Invoke(c =>
        {
            if (!c.Rules.TryGetValue(appKey, out var rule)) return;
            int from = rule.Priority.FindIndex(id => Ids.Equals(sourceId, id));
            int to = rule.Priority.FindIndex(id => Ids.Equals(targetId, id));
            if (from < 0 || to < 0) return;
            int destination = ReorderList<DeviceRow>.Destination(from, to, after);
            if (destination == from) return;
            string device = rule.Priority[from];
            rule.Priority.RemoveAt(from);
            rule.Priority.Insert(destination, device);
        });
    }

    private sealed class DeviceRow : ReorderRow
    {
        internal DeviceRow(string id)
        {
            Id = id;
            AutomationProperties.SetAutomationId(Editor, "RouteVolume_" + id);
        }

        public string Id { get; }
        public string RowId => "RouteDeviceRow_" + Id;
        public string GripId => "RouteHandle_" + Id;
        public string RemoveId => "RouteRemove_" + Id;
        public VolumeEditor Editor { get; } = new();
        public string Name { get; private set; } = "";
        public string Status { get; private set; } = "";
        public string Symbol => Name.Contains("耳") || Name.Contains("head", StringComparison.OrdinalIgnoreCase)
            ? "\uE7F6" : "\uE767";
        internal void Update(string name, string status)
        {
            if (Name == name && Status == status) return;
            Name = name;
            Status = status;
            Changed();
        }
    }
}
