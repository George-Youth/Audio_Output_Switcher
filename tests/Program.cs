using System.Text.Json;
using System.Media;
using System.Text;
using System.Diagnostics;

namespace AudioSwitcher.Checks;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            System.Windows.Forms.Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            if (args is ["--silent-peer", var endpoint]) return RunPeer(endpoint);
            RouteChecks.Run();
            CheckStorage();
            Console.WriteLine("PASS: route reconciliation, volumes and settings persistence");
            ControllerChecks.Run();
            Console.WriteLine("PASS: background worker, UI-thread notification and hotplug configuration updates");
            if (args.Contains("--ui")) UiChecks.Run();
            bool testRoute = args.Contains("--native-route");
            if (args.Contains("--native") || testRoute)
            {
                using var backend = new WindowsAudioBackend(() => { });
                var snapshot = backend.Scan([Environment.ProcessPath!]);
                var pid = (uint)Environment.ProcessId;
                if (!snapshot.Apps.Any(a => a.Pid == pid))
                    throw new InvalidOperationException("The native scan did not resolve the test process.");
                _ = backend.GetRoute(pid);
                Console.WriteLine($"PASS: native endpoint notification registration, scan and policy query. " +
                    $"{snapshot.Devices.Count} online endpoints, {snapshot.Apps.Count} app entries");
                if (testRoute) CheckNativeRoute(backend, snapshot, pid);
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    // Exercise real Windows policy and session controls on this test executable only.
    private static void CheckNativeRoute(WindowsAudioBackend backend, AudioSnapshot snapshot, uint pid)
    {
        if (!string.Equals(Path.GetFileName(Environment.ProcessPath), "AudioSwitcher.Checks.exe",
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Run the checks executable directly to isolate its Windows policy.");
        var target = snapshot.Devices.FirstOrDefault(d => !d.IsDefault) ?? snapshot.Devices.First();
        using var policy = new AppAudioPolicy();
        string? previous = policy.Get(pid);
        using var wave = SilentWave();
        using var player = new SoundPlayer(wave);
        int? originalVolume = null;
        try
        {
            backend.SetRoute(pid, target.Id);
            if (!string.Equals(backend.GetRoute(pid), target.Id, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Windows did not return the assigned endpoint.");
            player.PlayLooping();
            var session = AwaitSession(backend, pid, target.Id);
            originalVolume = session.Volume;
            int testVolume = originalVolume == 25 ? 26 : 25;
            backend.SetSessionVolume(target.Id, pid, testVolume);
            _ = AwaitSession(backend, pid, target.Id, testVolume);
            Console.WriteLine("PASS: assigned and read back the test app's Windows policy; " +
                "opened a silent playback stream on the selected endpoint and verified its session volume");
            var second = snapshot.Devices.FirstOrDefault(d => d.Id != target.Id);
            if (second != null) CheckTwoLiveApps(backend, target.Id, second.Id);
            else Console.WriteLine("SKIP: concurrent hardware playback requires two online endpoints");
        }
        finally
        {
            try
            {
                if (originalVolume.HasValue) backend.SetSessionVolume(target.Id, pid, originalVolume.Value);
            }
            finally
            {
                player.Stop();
                policy.Set(pid, previous);
            }
        }
    }

    private static int RunPeer(string deviceId)
    {
        using var backend = new WindowsAudioBackend(() => { });
        uint pid = (uint)Environment.ProcessId;
        backend.Scan([Environment.ProcessPath!]);
        using var policy = new AppAudioPolicy();
        string? previous = policy.Get(pid);
        using var wave = SilentWave();
        using var player = new SoundPlayer(wave);
        try
        {
            backend.SetRoute(pid, deviceId);
            player.PlayLooping();
            _ = AwaitSession(backend, pid, deviceId);
            Console.WriteLine("READY");
            Console.ReadLine();  // EOF also releases the stream if the parent exits early.
        }
        finally
        {
            player.Stop();
            policy.Set(pid, previous);
        }
        return 0;
    }

    private static void CheckTwoLiveApps(WindowsAudioBackend backend, string first, string second)
    {
        // A separate executable path gives Windows a separate, temporary app identity.
        string folder = Directory.CreateTempSubdirectory("AudioSwitcher.Peer.").FullName;
        string executable = Path.Combine(folder, "SecondAudioApp.exe");
        string[] dependencies = ["AudioSwitcher.Checks.dll", "AudioSwitcher.Checks.deps.json",
            "AudioSwitcher.Checks.runtimeconfig.json", "AudioSwitcher.dll"];
        try
        {
            File.Copy(Environment.ProcessPath!, executable);
            foreach (string name in dependencies) File.Copy(Path.Combine(AppContext.BaseDirectory, name), Path.Combine(folder, name));
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
            };
            start.ArgumentList.Add("--silent-peer");
            start.ArgumentList.Add(second);
            using var peer = Process.Start(start) ?? throw new InvalidOperationException("Could not launch second app.");
            try
            {
                var ready = peer.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                if (ready != "READY") throw new InvalidOperationException("Second application did not start playback.");
                var apps = backend.Scan([]).Apps;
                if (!apps.Any(a => a.Pid == Environment.ProcessId && a.DeviceId == first && a.IsActive) ||
                    !apps.Any(a => a.Pid == peer.Id && a.DeviceId == second && a.IsActive))
                    throw new InvalidOperationException("Did not find both playback sessions on separate endpoints.");
                Console.WriteLine("PASS: observed two independent apps actively playing on two different Windows endpoints at the same time");
            }
            finally
            {
                peer.StandardInput.Close();
                if (!peer.WaitForExit(10000)) throw new TimeoutException("Second app did not finish restoring its route.");
            }
            if (peer.ExitCode != 0) throw new InvalidOperationException("Second app failed to restore its settings.");
        }
        finally
        {
            File.Delete(executable);
            foreach (string name in dependencies) File.Delete(Path.Combine(folder, name));
            Directory.Delete(folder);
        }
    }

    private static AudioApp AwaitSession(WindowsAudioBackend backend, uint pid, string deviceId, int? volume = null)
    {
        for (int attempt = 0; attempt < 40; attempt++)
        {
            var match = backend.Scan([Environment.ProcessPath!]).Apps.FirstOrDefault(a =>
                a.Pid == pid && a.DeviceId == deviceId && a.IsActive && (volume == null || a.Volume == volume));
            if (match != null) return match;
            Thread.Sleep(125);
        }
        throw new TimeoutException("The test playback session did not reach the expected endpoint/volume.");
    }

    private static MemoryStream SilentWave()
    {
        var wave = new MemoryStream();
        using var writer = new BinaryWriter(wave, Encoding.ASCII, leaveOpen: true);
        byte[] samples = new byte[9600]; // 100 ms of signed 16-bit mono silence at 48 kHz.
        writer.Write("RIFF"u8);
        writer.Write(36 + samples.Length);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(48000);
        writer.Write(96000);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples.Length);
        writer.Write(samples);
        wave.Position = 0;
        return wave;
    }

    private static void CheckStorage()
    {
        string directory = Directory.CreateTempSubdirectory("AudioSwitcher.Checks.").FullName;
        string path = Path.Combine(directory, "settings.json");
        try
        {
            var store = new SettingsStore(path);
            var settings = store.Read();
            if (!settings.MinimizeToTrayOnClose)
                throw new InvalidDataException("New configurations should close to the tray by default.");
            settings.MinimizeToTrayOnClose = false;
            settings.SpeakerId = "Speaker";
            settings.KnownDevices["Speaker"] = "原装扬声器";
            settings.DeviceVolumes["Speaker"] = 0;
            settings.AppAliases[@"C:\Apps\音乐.exe"] = "背景音乐";
            settings.Rules[@"C:\Apps\音乐.exe"] = new AppRule
            {
                Name = "音乐", Priority = ["USB", "SPEAKER"],
                Volumes = new() { ["USB"] = 35 }
            };
            store.Write(settings);
            var loaded = store.Read();
            var rule = loaded.Rules[@"c:\apps\音乐.exe"];
            if (loaded.MinimizeToTrayOnClose || loaded.SpeakerId != "Speaker" || loaded.KnownDevices["speaker"] != "原装扬声器" ||
                loaded.DeviceVolumes["speaker"] != 0 || rule.Volumes["usb"] != 35 || rule.Name != "音乐" ||
                loaded.AppAliases.GetValueOrDefault(@"c:\apps\音乐.exe") != "背景音乐" ||
                !rule.Priority.SequenceEqual(["USB", "SPEAKER"]))
                throw new InvalidDataException("Settings round-trip failed.");
            loaded.DeviceVolumes["Speaker"] = 60;
            store.Write(loaded);
            if (store.Read().DeviceVolumes["speaker"] != 60)
                throw new InvalidDataException("Could not replace saved settings.");
            var copy = loaded.Copy();
            copy.Rules.Clear();
            copy.AppAliases.Clear();
            if (loaded.Rules.Count != 1 || loaded.AppAliases.Count != 1)
                throw new InvalidDataException("An editable copy changed the original.");
            CheckAppOrder(store, path);
            File.WriteAllText(path, "{");
            try { _ = store.Read(); }
            catch (JsonException) { return; }
            throw new InvalidDataException("Damaged settings were silently accepted.");
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(directory);
        }
    }

    private static void CheckAppOrder(SettingsStore store, string path)
    {
        File.WriteAllText(path, """{"Rules":{"Browser":{"Name":"Browser","Priority":["USB"]}}}""");
        var config = store.Read();
        if (!config.MinimizeToTrayOnClose)
            throw new InvalidDataException("A configuration without a close preference must keep closing to the tray.");
        if (config.AppAliases.Count != 0 || config.AppOrder.Count != 0 || config.PinnedApps.Count != 0 ||
            config.Rules["browser"].Priority.Single() != "USB")
            throw new InvalidDataException("Could not load app rules saved before sidebar ordering and aliases.");

        AppListOrder.Move(config, ["Player", "Meeting", "Browser"], "BROWSER", 0);
        store.Write(config);
        var reloaded = store.Read();
        if (!reloaded.AppOrder.SequenceEqual(["Browser", "Player", "Meeting"]))
            throw new InvalidDataException("The initial sidebar order did not survive a reload.");

        // Player has stopped. Give a newly discovered app a position without losing Player.
        AppListOrder.Move(reloaded, ["browser", "Meeting", "Game"], "GAME", 1);
        store.Write(reloaded);
        var result = store.Read();
        if (!result.AppOrder.SequenceEqual(["Browser", "Player", "Game", "Meeting"]) ||
            result.Rules.Count != 1 || result.Rules["browser"].Priority.Single() != "USB")
            throw new InvalidDataException("Ordering visible apps changed a hidden entry or its audio settings.");

        var copy = result.Copy();
        copy.AppOrder.Clear();
        if (result.AppOrder.Count != 4)
            throw new InvalidDataException("A settings copy shares the original sidebar order.");
    }
}
