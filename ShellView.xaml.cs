using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Controls = System.Windows.Controls;
using Visibility = System.Windows.Visibility;
using MediaBrush = System.Windows.Media.Brush;

namespace AudioSwitcher;

internal partial class ShellView : Controls.UserControl
{
    private static readonly StringComparer Keys = StringComparer.OrdinalIgnoreCase;
    private readonly RouterController router;
    private static readonly DependencyPropertyKey IsSidebarExpandedPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsSidebarExpanded), typeof(bool), typeof(ShellView), new PropertyMetadata(false));
    public static readonly DependencyProperty IsSidebarExpandedProperty = IsSidebarExpandedPropertyKey.DependencyProperty;
    public bool IsSidebarExpanded => (bool)GetValue(IsSidebarExpandedProperty);
    private readonly ObservableCollection<AppRow> rows = [];
    private readonly ReorderList<AppRow> appReorder;
    private bool showingSettings, rendering, renderPosted;
    private string? preferredKey;
    private DateTime savedAt;

    internal ShellView(RouterController router)
    {
        this.router = router;
        InitializeComponent();
        Apps.ItemsSource = rows;
        appReorder = new ReorderList<AppRow>(Apps, rows, ReadDraggedApp, SaveAppMove, scrollAtEdge: true);
        Apps.AddHandler(Mouse.LostMouseCaptureEvent,
            new System.Windows.Input.MouseEventHandler((_, _) => appReorder.ReleasePress()), true);
        Routing.SaveEdit = Save;
        Settings.SaveEdit = Save;
        Settings.SetDefaultDevice = id => SaveChanges(() => router.SetDefaultDevice(id));
        Settings.SetMasterVolume = (id, value) => SaveChanges(() => router.SetMasterVolume(id, value));
        Settings.DeleteDevice = DeleteOfflineDevice;
        SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            ShellLayout.Margin = e.NewSize.Width < 800 ? new Thickness(8, 12, 8, 0) : new Thickness(17, 18, 20, 0);
            TrayHint.Visibility = e.NewSize.Width < 700 ? Visibility.Collapsed : Visibility.Visible;
        };
        Render();
    }

    private sealed class AppRow(string key, ImageSource icon) : ReorderRow
    {
        public string Key { get; } = key;
        public ImageSource Icon { get; } = icon;
        public string Name { get; private set; } = "";
        public string State { get; private set; } = "";
        public MediaBrush Dot { get; private set; } = System.Windows.Media.Brushes.DarkGray;

        internal void Update(string name, string state, MediaBrush dot)
        {
            if (Name == name && State == state && Dot == dot) return;
            Name = name;
            State = state;
            Dot = dot;
            Changed();
        }
    }

    internal void Render()
    {
        if (rendering) { PostRender(); return; }
        rendering = true;
        try
        {
            var config = router.Config;
            var view = router.View;
            TrayHint.Text = config.MinimizeToTrayOnClose ? "关闭窗口后在托盘运行" : "关闭窗口时退出程序";
            string saved = DateTime.UtcNow - savedAt < TimeSpan.FromSeconds(3) ? "更改已保存    ·    " : "";
            string appCount = showingSettings ? "" : $"    ·    {config.Rules.Count} 个已配置应用";
            Footer.Text = view.Error ?? $"{saved}{view.Snapshot.Devices.Count} 个在线输出设备{appCount}";
            Footer.ToolTip = Footer.Text;
            FooterDot.Fill = view.Error == null ? System.Windows.Media.Brushes.SeaGreen : System.Windows.Media.Brushes.DarkOrange;
            if (showingSettings)
            {
                Settings.Bind(view, config);
                return;
            }

            var live = view.Snapshot.Apps.GroupBy(a => a.Key, Keys).ToDictionary(g => g.Key, g => g.ToList(), Keys);
            var byKey = rows.ToDictionary(row => row.Key, Keys);
            var ranks = config.AppOrder.Select((key, index) => (key, index)).ToDictionary(p => p.key, p => p.index, Keys);
            var next = live.Keys.Concat(config.Rules.Keys).Distinct(Keys).Select(key =>
            {
                var sessions = live.GetValueOrDefault(key);
                string name = config.Rules.GetValueOrDefault(key)?.Name ?? sessions?.FirstOrDefault()?.Name ?? key;
                bool active = sessions?.Any(s => s.IsActive && !string.IsNullOrEmpty(s.DeviceId)) == true;
                string state = active ? "播放中" : sessions != null ? "运行中" : "未运行";
                var dot = active ? System.Windows.Media.Brushes.SeaGreen : sessions != null
                    ? (MediaBrush)FindResource("Accent") : System.Windows.Media.Brushes.DarkGray;
                var row = byKey.GetValueOrDefault(key) ?? new AppRow(key, AppIcons.Get(key, name, sessions?.FirstOrDefault()?.Pid));
                row.Update(name, state, dot);
                return row;
            }).OrderBy(a => ranks.GetValueOrDefault(a.Key, int.MaxValue))
              .ThenByDescending(a => live.ContainsKey(a.Key)).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
              .ThenBy(a => a.Key, Keys).ToArray();

            string? key = preferredKey ?? (Apps.SelectedItem as AppRow)?.Key;
            int selectedIndex = Math.Max(0, Apps.SelectedIndex);
            // The drag keeps its original slots while other sessions appear or
            // disappear. A vanished source is removed immediately.
            if (!rows.SequenceEqual(next) && (appReorder.ActiveSource is not { } source || !next.Contains(source)))
            {
                appReorder.ClearPreview(animate: false);
                var keep = next.ToHashSet();
                for (int i = rows.Count - 1; i >= 0; i--)
                    if (!keep.Contains(rows[i])) rows.RemoveAt(i);
                for (int i = 0; i < next.Length; i++)
                {
                    if (i < rows.Count && ReferenceEquals(rows[i], next[i])) continue;
                    int current = rows.IndexOf(next[i]);
                    if (current < 0) rows.Insert(i, next[i]);
                    else rows.Move(current, i);
                }
            }
            RefreshOpenAppMenu(config);
            var selected = rows.FirstOrDefault(r => Keys.Equals(r.Key, key)) ??
                (rows.Count == 0 ? null : rows[Math.Min(selectedIndex, rows.Count - 1)]);
            preferredKey = null;
            if (!Equals(Apps.SelectedItem, selected)) Apps.SelectedItem = selected;
            AppCount.Text = rows.Count.ToString();
            EmptyList.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Routing.Bind(selected?.Key, selected?.Name, selected?.Icon, view, config);
        }
        finally { rendering = false; }
    }

    private void PostRender()
    {
        if (renderPosted) return;
        renderPosted = true;
        Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() =>
        {
            renderPosted = false;
            Render();
        }));
    }

    private void Save(Action<SwitcherConfig> edit) => SaveChanges(() => router.Save(edit));

    private void SaveChanges(Action write)
    {
        try
        {
            write();
            savedAt = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            MessageDialog.ShowError(this, "设置保存失败", ex.Message);
        }
        PostRender();
    }

    private async void DeleteOfflineDevice(string id)
    {
        try
        {
            if (await router.ForgetOfflineDeviceAsync(id)) savedAt = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            MessageDialog.ShowError(this, "删除设备失败", ex.Message);
        }
        PostRender();
    }

    internal void FlushEdits()
    {
        static void Flush(DependencyObject parent)
        {
            if (parent is VolumeEditor editor) { editor.FlushPending(); return; }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                if (VisualTreeHelper.GetChild(parent, i) is UIElement { IsVisible: true } child) Flush(child);
        }
        Flush(WorkArea);
    }

    private void Navigate(bool settings)
    {
        if (settings == showingSettings) return;
        FlushEdits();
        showingSettings = settings;
        AppPanel.Visibility = settings ? Visibility.Collapsed : Visibility.Visible;
        Settings.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
        Routing.Visibility = settings ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(WorkArea, settings ? 1 : 2);
        Grid.SetColumnSpan(WorkArea, settings ? 2 : 1);
        var active = (MediaBrush)FindResource("SoftAccent");
        HomeButton.Background = settings ? System.Windows.Media.Brushes.Transparent : active;
        SettingsButton.Background = settings ? active : System.Windows.Media.Brushes.Transparent;
        Render();
    }

    private void AppChanged(object sender, SelectionChangedEventArgs e)
    {
        if (showingSettings || rendering || appReorder.Moving || Apps.SelectedItem == null) return;
        FlushEdits();
        Render();
    }

    private void AddAppClick(object sender, RoutedEventArgs e)
    {
        var dialog = new AddAppDialog();
        dialog.AttachOwner(this);
        if (dialog.ShowDialog() != true || dialog.SelectedPath is not { } key) return;
        string name = Path.GetFileNameWithoutExtension(key);
        try { name = FileVersionInfo.GetVersionInfo(key).FileDescription?.Trim() is { Length: > 0 } title ? title : name; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        preferredKey = key;
        Save(config => config.Rules.TryAdd(key, new AppRule { Name = name }));
    }

    private void SideClick(object sender, RoutedEventArgs e)
    {
        SetValue(IsSidebarExpandedPropertyKey, !IsSidebarExpanded);
        RailColumn.Width = new GridLength(IsSidebarExpanded ? 168 : 60);
    }

    private void SettingsClick(object sender, RoutedEventArgs e) => Navigate(true);
    private void HomeClick(object sender, RoutedEventArgs e) => Navigate(false);
    private void RefreshClick(object sender, RoutedEventArgs e) => router.Refresh();
}
