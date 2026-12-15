namespace AudioSwitcher;

internal enum AppActivity { Stopped, Running, Playing }

internal sealed class AppListOrder
{
    private static readonly StringComparer Keys = StringComparer.OrdinalIgnoreCase;
    private List<string> regularOrder = [];
    private List<string> pinnedOrder = [];
    private Dictionary<string, AppActivity>? previous;

    internal static AppActivity Activity(IEnumerable<AudioApp> sessions)
    {
        var state = AppActivity.Stopped;
        foreach (var app in sessions)
        {
            if (app.IsActive && !string.IsNullOrEmpty(app.DeviceId)) return AppActivity.Playing;
            state = AppActivity.Running;
        }
        return state;
    }

    internal static string Label(AppActivity activity) => activity switch
    {
        AppActivity.Playing => "播放中",
        AppActivity.Running => "运行中",
        _ => "未运行"
    };

    internal void Observe(Dictionary<string, AppActivity> current, SwitcherConfig config,
        IEnumerable<string>? sortDisplayed = null)
    {
        var pins = config.PinnedApps.Select(app => app.Key).ToHashSet(Keys);
        if (sortDisplayed != null)
        {
            // A manual refresh changes only the display order. Keep ties in their
            // existing order, including unranked rows already displayed by name.
            var ranks = Ranks(config);
            List<string> ByStatus(IEnumerable<string> keys) => keys
                .OrderByDescending(key => current.GetValueOrDefault(key))
                .ThenBy(key => ranks.GetValueOrDefault(key, int.MaxValue)).ToList();
            pinnedOrder = ByStatus(pins);
            regularOrder = ByStatus(sortDisplayed.Concat(current.Keys).Concat(config.Rules.Keys).Except(pins, Keys)
                .Where(key => current.ContainsKey(key) || config.Rules.ContainsKey(key)));
        }
        // The first successful scan establishes a baseline for already-running apps.
        else if (previous != null)
        {
            regularOrder.RemoveAll(key => !current.ContainsKey(key) && !config.Rules.ContainsKey(key));
            foreach (var (key, state) in current)
            {
                if (state <= previous.GetValueOrDefault(key) || pins.Contains(key)) continue;
                regularOrder.RemoveAll(other => Keys.Equals(other, key));
                regularOrder.Insert(0, key);
            }
        }
        previous = current;
    }

    internal Dictionary<string, int> Ranks(SwitcherConfig config)
    {
        var pins = config.PinnedApps.Select(app => app.Key);
        if (pinnedOrder.Count > 0)
        {
            // Pin changes are possible even when there is no valid audio scan.
            // Newly pinned apps precede the group sorted by the previous click.
            var current = pins.ToHashSet(Keys);
            pinnedOrder.RemoveAll(key => !current.Contains(key));
            pins = pins.Except(pinnedOrder, Keys).Concat(pinnedOrder);
        }
        return pins.Union(regularOrder, Keys).Union(config.AppOrder, Keys)
            .Select((key, index) => (key, index)).ToDictionary(item => item.key, item => item.index, Keys);
    }

    internal void SaveMove(SwitcherConfig config, IReadOnlyList<string> visible, string sourceKey, int destination)
    {
        if (config.PinnedApps.Any(app => Keys.Equals(app.Key, sourceKey)))
        {
            var byKey = config.PinnedApps.ToDictionary(app => app.Key, Keys);
            var app = byKey[sourceKey];
            config.PinnedApps = visible.Where(key => !Keys.Equals(key, sourceKey)).Select(key => byKey[key]).ToList();
            config.PinnedApps.Insert(destination, app);
            return;
        }

        // An explicit move starts from the displayed order, including recent activity.
        config.AppOrder = regularOrder.Union(config.AppOrder, Keys).ToList();
        Move(config, visible, sourceKey, destination);
    }

    internal void ClearOverride(bool pinned) => (pinned ? pinnedOrder : regularOrder).Clear();

    internal static void Move(SwitcherConfig config, IReadOnlyList<string> visible, string sourceKey, int destination)
    {
        if (destination < 0 || destination >= visible.Count) return;
        var keys = StringComparer.OrdinalIgnoreCase;
        string targetKey = visible[destination];
        if (keys.Equals(sourceKey, targetKey) || !visible.Contains(sourceKey, keys)) return;

        // Keep the place of apps that are temporarily absent. Newly discovered
        // apps enter the saved list in the same order the user sees on screen.
        var order = config.AppOrder.Union(visible, keys).ToList();
        int from = order.FindIndex(key => keys.Equals(key, sourceKey));
        int to = order.FindIndex(key => keys.Equals(key, targetKey));
        string app = order[from];
        order.RemoveAt(from);
        order.Insert(to, app);
        config.AppOrder = order;
    }
}
