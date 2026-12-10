namespace AudioSwitcher;

internal sealed record DeviceChoice(string Id, string Name, bool Online, int Volume)
{
    public override string ToString() => Online ? Name : $"{Name}（离线）";
}

internal static class UiDevices
{
    public static IReadOnlyList<DeviceChoice> Options(SwitcherConfig config, RouterView view)
    {
        var names = new Dictionary<string, string>(config.KnownDevices, StringComparer.OrdinalIgnoreCase);
        var online = view.Snapshot.Devices.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var device in online.Values) names[device.Id] = device.Name;
        foreach (string id in config.Rules.Values.SelectMany(r => r.Priority.Concat(r.Volumes.Keys)).Concat(config.DeviceVolumes.Keys))
            names.TryAdd(id, id);
        if (config.SpeakerId is { } manualDefault) names.TryAdd(manualDefault, manualDefault);

        var options = new List<DeviceChoice>();
        foreach (var group in names.OrderBy(d => d.Key, StringComparer.OrdinalIgnoreCase)
                     .GroupBy(d => d.Value, StringComparer.CurrentCultureIgnoreCase))
        {
            int n = 0;
            bool duplicate = group.Count() > 1;
            foreach (var pair in group)
            {
                var device = online.GetValueOrDefault(pair.Key);
                options.Add(new(pair.Key, duplicate ? $"{pair.Value} ({++n})" : pair.Value,
                    device != null, device?.Volume ?? -1));
            }
        }
        return options.OrderByDescending(d => d.Online).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
}
