namespace AudioSwitcher;

internal sealed class RouteEngine
{
    private static readonly StringComparer IdComparer = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, int> appliedDeviceVolumes = new(IdComparer);
    private RouterView lastView = new(new([], []), null, new Dictionary<string, string>(IdComparer), null);
    internal bool ScanFailed { get; private set; }

    internal void InvalidateDeviceVolume(string id) => appliedDeviceVolumes.Remove(id);

    public RouterView Reconcile(IAudioBackend backend, SwitcherConfig config)
    {
        AudioSnapshot snapshot;
        try
        {
            snapshot = backend.Scan(config.Rules.Keys, config.AppListKeys());
            ScanFailed = false;
        }
        catch (Exception ex)
        {
            // The audio service may restart with the same endpoint IDs but new device state.
            ScanFailed = true;
            appliedDeviceVolumes.Clear();
            return lastView with { Error = $"读取 Windows 音频设备失败：{ex.Message}", HasCurrentDeviceList = false };
        }

        var online = snapshot.Devices.ToDictionary(device => device.Id, IdComparer);
        foreach (var device in snapshot.Devices)
            config.KnownDevices[device.Id] = device.Name;

        // The form factor can describe both USB speakers and the built-in speakers.
        // A system-default flag or a PnP container alone cannot resolve that ambiguity.
        var errors = new List<string>();
        if (snapshot.Warning is { } warning) errors.Add(warning);
        var speaker = config.SpeakerId is { } id ? online.GetValueOrDefault(id) : null;
        if (speaker is null && snapshot.DevicesComplete)
        {
            // A confirmed disconnect ends the manual selection. Auto detection is
            // resolved for this scan and never becomes a saved manual preference.
            if (config.SpeakerId is { } disconnected)
            {
                config.KnownDevices.TryAdd(disconnected, disconnected);
                config.SpeakerId = null;
            }
            var candidates = snapshot.Devices.Where(device => device.IsSpeakers).Take(2).ToArray();
            if (candidates.Length == 1)
                speaker = candidates[0];
            else if (candidates.Length > 1)
                errors.Add("检测到多个扬声器，请在“设置”中选择默认输出设备。");
        }

        var systemDefault = snapshot.Devices.FirstOrDefault(device => device.IsDefault);
        ApplyDeviceVolumes(backend, config, online, snapshot.DevicesComplete, errors);

        var status = config.Rules.Keys.ToDictionary(key => key, _ => "等待应用运行", IdComparer);
        var apps = snapshot.Apps.Where(app => app.Pid != 0 && !string.IsNullOrWhiteSpace(app.Key));
        foreach (var group in apps.GroupBy(app => app.Key, IdComparer))
        {
            config.Rules.TryGetValue(group.Key, out var rule);
            // A saved list position or alias can identify a silent process before it has an audio session.
            if (rule == null && group.All(app => string.IsNullOrEmpty(app.DeviceId))) continue;
            AudioDevice? preferred = null;
            if (rule != null)
            {
                foreach (var deviceId in rule.Priority)
                    if (online.TryGetValue(deviceId, out preferred))
                        break;
            }

            var target = preferred ?? speaker ?? systemDefault;
            if (target is null)
            {
                status[group.Key] = "等待可用输出设备";
                continue;
            }

            bool temporary = preferred is null && speaker is null;
            int? volume = null;
            if (rule != null && rule.Volumes.TryGetValue(target.Id, out var saved))
                volume = saved;

            status[group.Key] = ApplyApp(backend, group, target, volume, temporary, errors);
        }

        if (online.Count == 0)
            errors.Add("Windows 当前没有可用的播放设备。");

        string? summary = errors.Count == 0 ? null : errors[0];
        if (errors.Count > 1)
            summary += $"（另有 {errors.Count - 1} 项异常）";
        lastView = new RouterView(snapshot, speaker?.Id, status, summary) { HasCurrentDeviceList = true };
        return lastView;
    }

    private void ApplyDeviceVolumes(IAudioBackend backend, SwitcherConfig config,
        Dictionary<string, AudioDevice> online, bool devicesComplete, List<string> errors)
    {
        if (devicesComplete)
            foreach (var id in appliedDeviceVolumes.Keys.Where(id => !online.ContainsKey(id)).ToArray())
                appliedDeviceVolumes.Remove(id);

        foreach (var device in online.Values)
        {
            int desired = config.GetMasterVolume(device.Id);
            if (appliedDeviceVolumes.TryGetValue(device.Id, out var applied) && applied == desired)
                continue;

            try
            {
                // Restore on startup, reconnection or rule change, leaving keyboard volume
                // controls usable between those events.
                if (device.Volume != desired)
                    backend.SetDeviceVolume(device.Id, desired);
                appliedDeviceVolumes[device.Id] = desired;
            }
            catch (Exception ex)
            {
                errors.Add($"{device.Name} 的设备音量设置失败：{ex.Message}");
            }
        }
    }

    private static string ApplyApp(IAudioBackend backend, IEnumerable<AudioApp> apps,
        AudioDevice target, int? volume, bool temporary, List<string> errors)
    {
        bool activeOnTarget = false;
        bool activeElsewhere = false;
        var problems = new List<string>();
        foreach (var process in apps.GroupBy(app => app.Pid))
        {
            var sessionsOnTarget = process.Where(app => IdComparer.Equals(app.DeviceId, target.Id)).ToList();
            activeOnTarget |= sessionsOnTarget.Any(session => session.IsActive);
            activeElsewhere |= process.Any(session => session.IsActive && !string.IsNullOrEmpty(session.DeviceId)
                && !IdComparer.Equals(session.DeviceId, target.Id));

            try
            {
                // A session playing on this device can still have a different persisted
                // preference. Read Windows' policy so new sessions inherit the desired route.
                if (!IdComparer.Equals(backend.GetRoute(process.Key), target.Id))
                    backend.SetRoute(process.Key, target.Id);
            }
            catch (Exception ex)
            {
                problems.Add($"切换输出失败：{ex.Message}");
            }

            if (volume is { } percent && sessionsOnTarget.Any(session => session.Volume != percent))
            {
                try
                {
                    backend.SetSessionVolume(target.Id, process.Key, percent);
                }
                catch (Exception ex)
                {
                    problems.Add($"设置应用音量失败：{ex.Message}");
                }
            }
        }

        if (problems.Count > 0)
        {
            string detail = string.Join("；", problems.Distinct());
            errors.Add($"{apps.First().Name}：{detail}");
            return detail;
        }

        string state = activeOnTarget && !activeElsewhere ? $"正在使用 {target.Name}" : $"已指定 {target.Name}";
        if (temporary)
            state += "（临时使用系统默认设备）";
        if (!activeOnTarget && !activeElsewhere)
            state += "，等待播放";
        else if (!activeOnTarget)
            state += "，等待应用切换音频流";
        else if (activeElsewhere)
            state += "，部分音频流仍在其他设备";
        return state;
    }
}
