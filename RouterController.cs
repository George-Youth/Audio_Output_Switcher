namespace AudioSwitcher;

internal sealed class RouterController : IDisposable
{
    private readonly object gate = new();
    private readonly SettingsStore store;
    private readonly Func<Action, IAudioBackend> openAudio;
    private readonly Control ui;
    private readonly Thread thread;
    private SwitcherConfig config;
    private RouterView view;
    private long revision;
    private long scanId;
    private readonly HashSet<string> pendingVolumeChanges = new(StringComparer.OrdinalIgnoreCase);
    private volatile Control? worker;
    private int refreshPosted;
    private volatile bool stopped;

    public event Action? Changed;
    public RouterView View { get { lock (gate) return view; } }
    public SwitcherConfig Config { get { lock (gate) return config.Copy(); } }

    internal RouterController(SettingsStore store, Control ui, Func<Action, IAudioBackend>? openAudio = null)
    {
        this.store = store;
        this.ui = ui;
        this.openAudio = openAudio ?? (changed => new WindowsAudioBackend(changed));
        config = store.Read();
        view = new(new([], []), null, new Dictionary<string, string>(), null);
        thread = new Thread(Run) { IsBackground = true, Name = "Windows audio routing" };
        thread.SetApartmentState(ApartmentState.STA);
    }

    public void Start() => thread.Start();

    internal void Save(Action<SwitcherConfig> edit)
    {
        lock (gate)
        {
            var next = config.Copy();
            edit(next);
            Commit(next);
        }
        Refresh();
    }

    public void Save(SwitcherConfig edited)
    {
        var next = edited.Copy();
        lock (gate)
        {
            foreach (var (id, name) in config.KnownDevices)
                next.KnownDevices.TryAdd(id, name);
            Commit(next);
        }
        Refresh();
    }

    private void Commit(SwitcherConfig next)
    {
        // Callers hold the gate so the file, current settings and revision change together.
        store.Write(next);
        config = next;
        revision++;
    }

    internal void SetMasterVolume(string id, int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 100);
        lock (gate)
        {
            if (!config.ReferencesDevice(id) && !IsOnline(id)) return;
            var next = config.Copy();
            next.DeviceVolumes[id] = value;
            Commit(next);
            pendingVolumeChanges.Add(id);
        }
        Refresh();
    }

    private bool IsOnline(string id) =>
        view.Snapshot.Devices.Any(device => StringComparer.OrdinalIgnoreCase.Equals(device.Id, id));

    internal void SetDefaultDevice(string? id)
    {
        lock (gate)
        {
            if (id != null && (!view.HasCurrentDeviceList || !IsOnline(id))) return;
            if (StringComparer.OrdinalIgnoreCase.Equals(config.SpeakerId, id)) return;
            var next = config.Copy();
            next.SpeakerId = id;
            Commit(next);
        }
        Refresh();
    }

    internal Task<bool> ForgetOfflineDeviceAsync(string id)
    {
        var dispatcher = worker;
        lock (gate)
        {
            if (stopped || dispatcher is null || !view.CanForgetDevices || IsOnline(id)) return Task.FromResult(false);
        }

        return dispatcher.InvokeAsync(() =>
        {
            try
            {
                // Recheck after confirmation and commit on the audio thread before another scan.
                var current = Config;
                var snapshot = backend?.Scan(current.Rules.Keys, current.AppListKeys());
                if (snapshot is not { DevicesComplete: true } ||
                    snapshot.Devices.Any(device => StringComparer.OrdinalIgnoreCase.Equals(device.Id, id))) return false;
                lock (gate)
                {
                    if (stopped || !config.ReferencesDevice(id)) return false;
                    var next = config.Copy();
                    next.ForgetDevice(id);
                    Commit(next);
                }
                return true;
            }
            finally { Refresh(); }
        });
    }

    internal long RequestFreshScan()
    {
        // A scan already in progress may have read the sessions before the click.
        lock (gate)
        {
            Refresh();
            return scanId + 1;
        }
    }

    public void Refresh()
    {
        // Called by Windows device notifications as well as the UI. Never run COM work
        // or wait for the UI in the notification itself.
        var dispatcher = worker;
        if (stopped || dispatcher is null || Interlocked.Exchange(ref refreshPosted, 1) != 0) return;
        try { dispatcher.BeginInvoke((Action)RefreshOnWorker); }
        catch (InvalidOperationException) { Interlocked.Exchange(ref refreshPosted, 0); }
    }

    private IAudioBackend? backend;
    private readonly RouteEngine engine = new();

    private void Run()
    {
        using var dispatcher = new Control();
        _ = dispatcher.Handle;
        lock (gate)
        {
            if (stopped) return;
            worker = dispatcher;
        }
        using var timer = new System.Windows.Forms.Timer { Interval = 2000 };
        timer.Tick += (_, _) => Refresh();
        timer.Start();
        Refresh();
        try { Application.Run(); }
        finally
        {
            lock (gate) worker = null;
            backend?.Dispose();
        }
    }

    private void RefreshOnWorker()
    {
        SwitcherConfig next;
        long version;
        lock (gate)
        {
            Interlocked.Exchange(ref refreshPosted, 0);
            if (stopped) return;
            scanId++;
            foreach (var id in pendingVolumeChanges) engine.InvalidateDeviceVolume(id);
            pendingVolumeChanges.Clear();
            next = config.Copy();
            version = revision;
        }

        try
        {
            backend ??= openAudio(Refresh);
            var result = engine.Reconcile(backend, next);
            if (engine.ScanFailed)
            {
                backend.Dispose();
                backend = null;
            }
            lock (gate)
            {
                // A save during enumeration already queued a pass with the newer rules.
                if (stopped || revision != version) return;
                view = result with { ScanId = scanId };
                if (config.SpeakerId != next.SpeakerId || config.KnownDevices.Count != next.KnownDevices.Count ||
                    next.KnownDevices.Any(pair => config.KnownDevices.GetValueOrDefault(pair.Key) != pair.Value))
                {
                    store.Write(next);
                    config = next;
                }
            }
        }
        catch (Exception ex)
        {
            lock (gate)
            {
                if (stopped || revision != version) return;
                view = view with { Error = $"音频配置更新失败：{ex.Message}", HasCurrentDeviceList = false };
            }
        }
        lock (gate)
        {
            if (!stopped) ui.BeginInvoke((Action)(() => Changed?.Invoke()));
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (stopped) return;
            stopped = true;
            worker?.BeginInvoke((Action)Application.ExitThread);
        }
        if (thread.IsAlive) thread.Join(TimeSpan.FromSeconds(3));
    }
}
