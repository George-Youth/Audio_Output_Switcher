using System.Diagnostics;

namespace AudioSwitcher.Checks;

internal static class ControllerChecks
{
    internal static void Run()
    {
        var folder = Directory.CreateTempSubdirectory("AudioSwitcher.Worker.").FullName;
        var file = Path.Combine(folder, "settings.json");
        var store = new SettingsStore(file);
        var backend = new ChangingDevices();
        try
        {
            store.Write(new SwitcherConfig { KnownDevices = { ["usb"] = "USB" }, DeviceVolumes = { ["usb"] = 29 } });
            using var ui = new Control();
            _ = ui.Handle;
            using var controller = new RouterController(store, ui, changed =>
            {
                backend.DevicesChanged = changed;
                return backend;
            });
            int changes = 0;
            controller.Changed += () => changes++;
            if (Forget(controller, "usb"))
                throw new InvalidOperationException("Forgot a known device before checking whether it is connected.");
            controller.Start();
            WaitUntil(() => changes > 0 && backend.Target == "speaker" && backend.UsbVolume == 29);
            if (Forget(controller, "USB"))
                throw new InvalidOperationException("The controller accepted a request to forget an online device.");
            controller.SetDefaultDevice("usb");
            WaitUntil(() => backend.Target == "usb" && controller.View.SpeakerId == "usb");
            if (store.Read().SpeakerId != "usb")
                throw new InvalidOperationException("Selecting an online default was not persisted.");
            controller.SetDefaultDevice(null);
            WaitUntil(() => backend.Target == "speaker" && controller.View.SpeakerId == "speaker");
            if (store.Read().SpeakerId is not null)
                throw new InvalidOperationException("Automatic detection was saved as a manual device selection.");
            var settings = controller.Config;
            settings.Rules["player"] = new AppRule { Name = "播放器", Priority = ["usb"] };
            controller.Save(settings);
            WaitUntil(() => backend.Target == "usb");
            controller.SetDefaultDevice("usb");
            WaitUntil(() => controller.View.SpeakerId == "usb");
            backend.SetConnected(false);
            WaitUntil(() => backend.Target == "speaker" && controller.View.SpeakerId == "speaker" &&
                controller.Config.SpeakerId is null);
            if (store.Read().SpeakerId is not null)
                throw new InvalidOperationException("Disconnecting the manual default did not persist automatic detection.");
            controller.SetDefaultDevice("usb");
            if (controller.Config.SpeakerId is not null)
                throw new InvalidOperationException("An offline device was accepted as the manual default.");
            backend.SetConnected(true);
            WaitUntil(() => backend.Target == "usb" && controller.View.Snapshot.Devices.Any(device => device.Id == "usb"));
            var saved = store.Read();
            if (saved.SpeakerId is not null || controller.View.SpeakerId != "speaker" ||
                !saved.Rules["player"].Priority.SequenceEqual(["usb"]))
                throw new InvalidOperationException("Reconnection changed automatic detection or the application's priority.");
            CheckForgetAndReconnect(controller, store, backend);
        }
        finally
        {
            File.Delete(file);
            Directory.Delete(folder);
        }
    }

    private static void CheckForgetAndReconnect(RouterController controller, SettingsStore store, ChangingDevices backend)
    {
        var config = controller.Config;
        config.Rules["player"].Priority = ["USB", "speaker"];
        config.Rules["player"].Volumes["usb"] = 67;
        config.Rules["player"].Volumes["speaker"] = 18;
        controller.Save(config);
        backend.SetConnected(false);
        WaitUntil(() => controller.View.Snapshot.Devices.All(device => device.Id != "usb"));
        // Simulate a reconnect before the notification reaches the controller.
        backend.SetConnected(true, notify: false);
        if (Forget(controller, "usb") || !store.Read().Rules["player"].Volumes.ContainsKey("usb"))
            throw new InvalidOperationException("An out-of-date view allowed a reconnected device to be forgotten.");
        backend.SetConnected(false);
        WaitUntil(() => controller.View.Snapshot.Devices.All(device => device.Id != "usb"));
        if (!Forget(controller, "USB"))
            throw new InvalidOperationException("The controller refused to forget a disconnected device.");
        WaitUntil(() => controller.View.SpeakerId == "speaker");
        var stored = store.Read();
        if (stored.SpeakerId is not null || stored.KnownDevices.ContainsKey("usb") || stored.DeviceVolumes.ContainsKey("usb") ||
            !stored.Rules["player"].Priority.SequenceEqual(["speaker"]) || stored.Rules["player"].Volumes.ContainsKey("usb") ||
            stored.Rules["player"].Volumes["speaker"] != 18 ||
            UiDevices.Options(stored, controller.View).Any(device => device.Id.Equals("usb", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Forgetting an offline device left a stale reference or changed another device.");

        backend.SetConnected(true);
        WaitUntil(() => controller.Config.KnownDevices.ContainsKey("usb") && backend.UsbVolume == 50);
        if (controller.Config.Rules["player"].Volumes.ContainsKey("usb") || backend.Target != "speaker")
            throw new InvalidOperationException("Reconnecting a forgotten device restored a previous routing preference.");
        backend.UsbVolume = 88;
        controller.SetMasterVolume("usb", 50);
        WaitUntil(() => backend.UsbVolume == 50);
    }

    private static bool Forget(RouterController controller, string id)
    {
        var result = controller.ForgetOfflineDeviceAsync(id);
        WaitUntil(() => result.IsCompleted);
        return result.GetAwaiter().GetResult();
    }

    private static void WaitUntil(Func<bool> condition)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            Application.DoEvents();
            if (elapsed.Elapsed > TimeSpan.FromSeconds(4))
                throw new TimeoutException("Controller did not apply the expected route.");
            Thread.Sleep(10);
        }
    }

    private sealed class ChangingDevices : IAudioBackend
    {
        internal Action? DevicesChanged;
        internal volatile string? Target;
        internal volatile int UsbVolume = 79;
        private volatile bool connected = true;
        private static readonly AudioDevice Speaker = new("speaker", "扬声器", true, true);
        private static readonly AudioDevice Usb = new("usb", "USB", false, false);

        internal void SetConnected(bool value, bool notify = true)
        {
            connected = value;
            if (notify) DevicesChanged!();
        }

        public AudioSnapshot Scan(IReadOnlyCollection<string> keys, IEnumerable<string> listKeys) =>
            new(connected ? [Speaker, Usb with { Volume = UsbVolume }] : [Speaker], [new(2, "player", "播放器", "speaker", 50)]);
        public string? GetRoute(uint pid) => Target;
        public void SetRoute(uint pid, string endpointId) => Target = endpointId;
        public void SetSessionVolume(string deviceId, uint pid, int percent) { }
        public void SetDeviceVolume(string deviceId, int percent)
        {
            if (deviceId == "usb") UsbVolume = percent;
        }
        public void Dispose() { }
    }
}
