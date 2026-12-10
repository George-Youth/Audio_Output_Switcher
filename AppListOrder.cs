namespace AudioSwitcher;

internal static class AppListOrder
{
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
