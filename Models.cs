namespace AudioSwitcher;

internal sealed record AudioDevice(string Id, string Name, bool IsSpeakers, bool IsDefault, int Volume = -1);
internal sealed record AudioApp(uint Pid, string Key, string Name, string DeviceId, int Volume, bool IsActive = true);
internal sealed record PinnedApp(string Key, string Name);
internal sealed record AudioSnapshot(IReadOnlyList<AudioDevice> Devices, IReadOnlyList<AudioApp> Apps,
    string? Warning = null, bool DevicesComplete = true);
internal sealed record RouterView(AudioSnapshot Snapshot, string? SpeakerId,
    IReadOnlyDictionary<string, string> Status, string? Error)
{
    internal long ScanId { get; init; }
    public bool HasCurrentDeviceList { get; init; }
    public bool CanForgetDevices => HasCurrentDeviceList && Snapshot.DevicesComplete;
}

internal interface IAudioBackend : IDisposable
{
    AudioSnapshot Scan(IReadOnlyCollection<string> configuredKeys, IEnumerable<string> listKeys);
    void SetRoute(uint pid, string endpointId);
    string? GetRoute(uint pid);
    void SetSessionVolume(string deviceId, uint pid, int percent);
    void SetDeviceVolume(string deviceId, int percent);
}

internal sealed class AppRule
{
    public string Name { get; set; } = "";
    public List<string> Priority { get; set; } = [];
    public Dictionary<string, int> Volumes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class SwitcherConfig
{
    internal const int DefaultDeviceVolume = 50;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public string? SpeakerId { get; set; }
    public Dictionary<string, string> KnownDevices { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, AppRule> Rules { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> AppAliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<PinnedApp> PinnedApps { get; set; } = [];
    public List<string> AppOrder { get; set; } = [];
    public Dictionary<string, int> DeviceVolumes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    internal int GetMasterVolume(string id) => DeviceVolumes.GetValueOrDefault(id, DefaultDeviceVolume);

    internal IEnumerable<string> AppListKeys() =>
        PinnedApps.Select(app => app.Key).Concat(AppOrder).Concat(AppAliases.Keys);

    internal bool ReferencesDevice(string id) =>
        KnownDevices.ContainsKey(id) || DeviceVolumes.ContainsKey(id) || StringComparer.OrdinalIgnoreCase.Equals(SpeakerId, id) ||
        Rules.Values.Any(rule => rule.Priority.Contains(id, StringComparer.OrdinalIgnoreCase) || rule.Volumes.ContainsKey(id));

    internal void ForgetDevice(string id)
    {
        KnownDevices.Remove(id);
        DeviceVolumes.Remove(id);
        if (StringComparer.OrdinalIgnoreCase.Equals(SpeakerId, id)) SpeakerId = null;
        foreach (var rule in Rules.Values)
        {
            rule.Priority.RemoveAll(device => StringComparer.OrdinalIgnoreCase.Equals(device, id));
            rule.Volumes.Remove(id);
        }
    }

    // JSON dictionaries use the default comparer. Normalize both disk reads and editable copies.
    public SwitcherConfig Copy()
    {
        if (KnownDevices is null || Rules is null || DeviceVolumes is null)
            throw new InvalidDataException("配置文件缺少设备或应用列表。");

        var copy = new SwitcherConfig
        {
            MinimizeToTrayOnClose = MinimizeToTrayOnClose,
            SpeakerId = string.IsNullOrWhiteSpace(SpeakerId) ? null : SpeakerId
        };
        copy.AppOrder.AddRange((AppOrder ?? []).Where(key => !string.IsNullOrWhiteSpace(key))
            .Distinct(StringComparer.OrdinalIgnoreCase));
        copy.PinnedApps.AddRange((PinnedApps ?? []).Where(app => !string.IsNullOrWhiteSpace(app?.Key))
            .DistinctBy(app => app.Key, StringComparer.OrdinalIgnoreCase));
        foreach (var (key, alias) in AppAliases ?? [])
            if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(alias))
                copy.AppAliases[key] = alias.Trim();
        foreach (var (id, name) in KnownDevices)
            copy.KnownDevices[id] = string.IsNullOrWhiteSpace(name) ? id : name;
        CopyVolumes(DeviceVolumes, copy.DeviceVolumes);
        foreach (var (key, rule) in Rules)
        {
            if (rule?.Priority is null || rule.Volumes is null || string.IsNullOrWhiteSpace(key))
                throw new InvalidDataException("应用配置缺少名称、设备顺序或音量列表。");
            var entry = new AppRule { Name = string.IsNullOrWhiteSpace(rule.Name) ? key : rule.Name };
            entry.Priority.AddRange(rule.Priority.Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase));
            CopyVolumes(rule.Volumes, entry.Volumes);
            copy.Rules[key] = entry;
        }
        return copy;
    }

    private static void CopyVolumes(Dictionary<string, int> from, Dictionary<string, int> to)
    {
        foreach (var (id, percent) in from)
        {
            if (percent is < 0 or > 100)
                throw new InvalidDataException("音量必须在 0 到 100 之间。");
            to[id] = percent;
        }
    }
}
