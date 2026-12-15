namespace AudioSwitcher.Checks;

internal static class RouteChecks
{
    private static readonly AudioDevice Speaker = new("speaker", "内置扬声器", true, false, 50);
    private static readonly AudioDevice Headset = new("headset", "耳机", false, true, 50);
    private static readonly AudioDevice Monitor = new("monitor", "显示器", false, true, 50);
    private static readonly AudioApp Music = new(100, "music.exe", "音乐", Speaker.Id, 70);
    private static readonly AudioApp Game = new(200, "game.exe", "游戏", Speaker.Id, 80);
    private static readonly AudioApp Silent = new(300, "chat.exe", "聊天", "", -1);

    internal static void Run()
    {
        MasterVolumeDefaultsAndReset();
        RoutesAndVolumesFollowDeviceChanges();
        PinOnlyTracksSilentProcesses();
        OfflineSpeakerAndUnknownSpeaker();
        ManualSelectionExpiresOnConfirmedDisconnect();
        MultipleSpeakerCandidatesRequireSelection();
        FailuresRetryAndDoNotBlockOtherProcesses();
    }

    private static void PinOnlyTracksSilentProcesses()
    {
        var config = new SwitcherConfig { PinnedApps = [new(Silent.Key, Silent.Name)] };
        var backend = new FakeAudio { Snapshot = new([Speaker], [Silent]) };
        var engine = new RouteEngine();
        var view = engine.Reconcile(backend, config);
        Check(backend.ScannedKeys.Contains(Silent.Key) && view.Snapshot.Apps.Contains(Silent) &&
            backend.RouteWrites.Count == 0 && config.Rules.Count == 0,
            "仅置顶的应用应能识别运行状态，且不为静默进程写入输出策略");

        backend.Snapshot = new([Speaker], [Silent with { DeviceId = Speaker.Id, IsActive = true }]);
        engine.Reconcile(backend, config);
        Check(backend.Routes[Silent.Pid] == Speaker.Id, "仅置顶的应用开始播放后应使用正常的默认输出规则");
    }

    private static void MasterVolumeDefaultsAndReset()
    {
        var config = new SwitcherConfig { DeviceVolumes = { [Headset.Id] = 0 } };
        var speaker = Speaker with { Volume = 82 };
        var headset = Headset with { Volume = 71 };
        var backend = new FakeAudio { Snapshot = new([speaker, headset], [Game]) };
        var engine = new RouteEngine();
        var view = engine.Reconcile(backend, config);
        Check(view.CanForgetDevices && backend.DeviceWrites.SequenceEqual([(speaker.Id, 50), (headset.Id, 0)]),
            "首次使用默认主音量 50%，并保留设备已设定的静音");
        Check(backend.SessionWrites.Count == 0, "设备的默认主音量不能覆盖应用会话音量");

        // Simulate an external keyboard volume change, then explicitly reset the speaker.
        speaker = speaker with { Volume = 29 };
        backend.Snapshot = new([speaker, headset], [Game]);
        engine.Reconcile(backend, config);
        Check(backend.DeviceWrites.Count == 2, "轮询不应覆盖 Windows 中的手动音量调整");
        engine.InvalidateDeviceVolume(speaker.Id);
        engine.Reconcile(backend, config);
        Check(backend.DeviceWrites.Count == 3 && backend.DeviceWrites.Last() == (speaker.Id, 50),
            "主音量设定本来就是 50% 时，重置也应恢复设备实际音量");

        backend.Snapshot = new([headset], [], DevicesComplete: false);
        view = engine.Reconcile(backend, config);
        Check(!view.CanForgetDevices, "设备清单不完整时不能删除可能仍在线的设备");
        backend.Snapshot = new([speaker, headset], [], "音频会话暂不可用");
        view = engine.Reconcile(backend, config);
        Check(view.CanForgetDevices && backend.DeviceWrites.Count == 3,
            "完整的设备清单可用于判断离线，临时漏读设备不应触发音量重设");

        backend.Snapshot = new([headset], []);
        engine.Reconcile(backend, config);
        backend.Snapshot = new([speaker, headset], []);
        engine.Reconcile(backend, config);
        Check(backend.DeviceWrites.Count == 4 && backend.DeviceWrites.Last() == (speaker.Id, 50),
            "重新接入没有自定义音量的设备应恢复 50%");
    }

    private static void MultipleSpeakerCandidatesRequireSelection()
    {
        var usbSpeakers = new AudioDevice("usb-speakers", "USB 扬声器", true, true, 50);
        var backend = new FakeAudio { Snapshot = new([usbSpeakers, Speaker], [Music, Game]) };
        var config = new SwitcherConfig();
        config.Rules[Music.Key] = new AppRule { Priority = [Speaker.Id] };
        var engine = new RouteEngine();
        var view = engine.Reconcile(backend, config);
        Check(config.SpeakerId == null && view.Error?.Contains("选择默认输出设备") == true,
            "多个扬声器时不能把系统默认设备当作内置扬声器保存");
        Check(backend.Routes[Game.Pid] == usbSpeakers.Id && backend.Routes[Music.Pid] == Speaker.Id,
            "用户选择原装扬声器之前，应用规则保持生效，其他应用临时跟随系统默认设备");
        config.SpeakerId = Speaker.Id;
        view = engine.Reconcile(backend, config);
        Check(view.Error == null && backend.Routes[Game.Pid] == Speaker.Id,
            "指定原装扬声器后应立即结束临时回退");
    }

    private static void RoutesAndVolumesFollowDeviceChanges()
    {
        var backend = new FakeAudio();
        var engine = new RouteEngine();
        var config = new SwitcherConfig();
        config.DeviceVolumes[Headset.Id] = 35;
        config.Rules[Music.Key] = new AppRule
        {
            Priority = [Headset.Id, Speaker.Id],
            Volumes = { [Headset.Id] = 60, [Speaker.Id] = 20 }
        };
        config.Rules[Silent.Key] = new AppRule { Priority = [Headset.Id] };
        backend.Snapshot = new([Speaker, Headset], [Music, Game, Silent]);
        // The game is already playing on the speaker, but its persisted output is stale.
        backend.Routes[Game.Pid] = Headset.Id;
        var view = engine.Reconcile(backend, config);
        Check(view.Error == null && view.SpeakerId == Speaker.Id && config.SpeakerId == null,
            "应自动使用唯一扬声器并保持自动识别模式");
        Check(backend.Routes[Music.Pid] == Headset.Id && backend.Routes[Game.Pid] == Speaker.Id,
            "两个应用应分别分配到耳机和扬声器");
        Check(backend.ScannedKeys.SetEquals([Music.Key, Silent.Key]) && backend.Routes[Silent.Pid] == Headset.Id,
            "运行中但尚未播放的已配置应用也应设置输出");
        Check(backend.SessionWrites.Count == 0, "不应修改仍在旧设备上的应用音量");
        Check(backend.DeviceWrites.SequenceEqual([(Headset.Id, 35)]), "应首次恢复已保存的设备音量");

        var musicOnHeadset = Music with { DeviceId = Headset.Id };
        backend.Snapshot = new([Speaker, Headset], [musicOnHeadset, musicOnHeadset with { Volume = 60 }, Game]);
        engine.Reconcile(backend, config);
        Check(backend.RouteWrites.Count == 3, "不应重复写入已生效的路由");
        Check(backend.SessionWrites.SequenceEqual([(Headset.Id, Music.Pid, 60)]), "应在新设备上设置应用音量");
        Check(backend.DeviceWrites.Count == 1, "不应在轮询时覆盖用户调整的设备音量");

        backend.Snapshot = new([Speaker, Headset], [Music, musicOnHeadset with { IsActive = false, Volume = 60 }]);
        view = engine.Reconcile(backend, config);
        Check(view.Status[Music.Key].Contains("等待应用切换"), "目标设备的空闲会话不能当做切换成功");
        backend.Snapshot = new([Speaker, Headset], [Music, musicOnHeadset with { Volume = 60 }]);
        view = engine.Reconcile(backend, config);
        Check(view.Status[Music.Key].Contains("部分音频流"), "同时在多个设备播放时应提示部分会话仍待切换");

        backend.Snapshot = new([Speaker], [Music, Game, Silent]);
        engine.Reconcile(backend, config);
        Check(backend.Routes[Music.Pid] == Speaker.Id && backend.Routes[Silent.Pid] == Speaker.Id,
            "拔出耳机后应对播放中和静音的已配置应用切换输出");
        Check(backend.SessionWrites.Last() == (Speaker.Id, Music.Pid, 20), "应恢复扬声器对应的应用音量");
        Check(config.KnownDevices.ContainsKey(Headset.Id), "离线设备的记录应保留");

        backend.Snapshot = new([Headset, Speaker], [Game, Music, Silent]);
        engine.Reconcile(backend, config);
        Check(backend.Routes[Music.Pid] == Headset.Id && backend.DeviceWrites.Count == 2,
            "优先设备重新接入后应恢复路由和设备音量");
        config.Rules[Music.Key].Priority = [Speaker.Id, Headset.Id];
        engine.Reconcile(backend, config);
        Check(backend.Routes[Music.Pid] == Speaker.Id, "编辑优先级后应立即采用新顺序");
    }

    private static void OfflineSpeakerAndUnknownSpeaker()
    {
        var backend = new FakeAudio { Snapshot = new([Monitor], [Game]) };
        var engine = new RouteEngine();
        var config = new SwitcherConfig();
        var view = engine.Reconcile(backend, config);
        Check(view.SpeakerId is null && backend.Routes[Game.Pid] == Monitor.Id,
            "仅有外部输出时可临时回退，不能自动将它保存为内置扬声器");
        config.SpeakerId = Speaker.Id;
        config.Rules[Music.Key] = new AppRule();
        view = engine.Reconcile(backend, config);
        Check(config.SpeakerId is null && view.SpeakerId is null && view.Status.ContainsKey(Music.Key),
            "启动时已离线的手动选择应恢复为自动识别，未运行的应用配置应保留");
        backend.Snapshot = new([], []);
        view = engine.Reconcile(backend, config);
        Check(view.Snapshot.Devices.Count == 0 && view.Error != null && view.CanForgetDevices,
            "能完整读取空的设备清单时，应允许删除已离线设备");
        backend.Snapshot = new([Monitor, Speaker], [Game with { Pid = 201 }]);
        engine.Reconcile(backend, config);
        Check(backend.Routes[201] == Speaker.Id, "重新启动的应用应重新获得原装扬声器输出");
    }

    private static void ManualSelectionExpiresOnConfirmedDisconnect()
    {
        var config = new SwitcherConfig { SpeakerId = Headset.Id.ToUpperInvariant() };
        config.Rules[Music.Key] = new AppRule { Priority = [Monitor.Id] };
        var headset = Headset with { IsDefault = false };
        var backend = new FakeAudio { Snapshot = new([headset, Speaker, Monitor], [Game, Music]) };
        var engine = new RouteEngine();
        var view = engine.Reconcile(backend, config);
        Check(view.SpeakerId == headset.Id && backend.Routes[Game.Pid] == headset.Id,
            "设备标识大小写不同也应识别在线的手动选择");

        backend.FailScan = true;
        view = engine.Reconcile(backend, config);
        Check(config.SpeakerId == Headset.Id.ToUpperInvariant() && view.SpeakerId == headset.Id,
            "暂时无法读取设备时应保留手动选择及上次的输出状态");
        backend.FailScan = false;
        backend.Snapshot = new([Speaker, Monitor], [Game, Music], DevicesComplete: false);
        engine.Reconcile(backend, config);
        Check(config.SpeakerId == Headset.Id.ToUpperInvariant(), "不完整的设备列表不能确认手动设备离线");

        backend.Snapshot = new([Speaker, Monitor], [Game, Music]);
        view = engine.Reconcile(backend, config);
        Check(config.SpeakerId is null && view.SpeakerId == Speaker.Id && backend.Routes[Game.Pid] == Speaker.Id &&
            backend.Routes[Music.Pid] == Monitor.Id, "确认离线后应在同一轮恢复自动识别，并保留应用自己的优先级");
        backend.Snapshot = new([Speaker, Monitor, headset], [Game, Music]);
        engine.Reconcile(backend, config);
        Check(config.SpeakerId is null && backend.Routes[Game.Pid] == Speaker.Id,
            "重新接入旧的手动设备后应继续使用自动识别");
    }

    private static void FailuresRetryAndDoNotBlockOtherProcesses()
    {
        var backend = new FakeAudio
        {
            Snapshot = new([Speaker, Headset], [Music, Game]),
            FailPid = Music.Pid,
            FailDeviceVolume = true
        };
        var config = new SwitcherConfig { DeviceVolumes = { [Speaker.Id] = 15 } };
        var engine = new RouteEngine();
        var view = engine.Reconcile(backend, config);
        Check(view.Error != null && backend.Routes[Game.Pid] == Speaker.Id, "单个应用出错不能阻止其他应用切换");
        backend.FailPid = null;
        backend.FailDeviceVolume = false;
        view = engine.Reconcile(backend, config);
        Check(view.Error == null && backend.Routes[Music.Pid] == Speaker.Id && backend.DeviceWrites.Count == 1,
            "失败的路由和设备音量设置必须重试");
        backend.FailScan = true;
        view = engine.Reconcile(backend, config);
        Check(view.Error != null && engine.ScanFailed && view.Snapshot.Devices.Count == 2 && !view.CanForgetDevices,
            "设备服务中断时应保留上次读取的列表，并通知控制器重建后端");
        backend.FailScan = false;
        view = engine.Reconcile(backend, config);
        Check(view.Error == null && !engine.ScanFailed && backend.DeviceWrites.Count == 2,
            "音频服务恢复后应恢复设备音量");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class FakeAudio : IAudioBackend
    {
        public AudioSnapshot Snapshot { get; set; } = new([], []);
        public HashSet<string> ScannedKeys { get; private set; } = [];
        public Dictionary<uint, string> Routes { get; } = [];
        public List<(uint, string)> RouteWrites { get; } = [];
        public List<(string, uint, int)> SessionWrites { get; } = [];
        public List<(string, int)> DeviceWrites { get; } = [];
        public uint? FailPid { get; set; }
        public bool FailDeviceVolume { get; set; }
        public bool FailScan { get; set; }

        public AudioSnapshot Scan(IReadOnlyCollection<string> configuredKeys, IEnumerable<string> listKeys)
        {
            if (FailScan)
                throw new InvalidOperationException("Audio service stopped");
            ScannedKeys = configuredKeys.Concat(listKeys).ToHashSet();
            return Snapshot;
        }

        public string? GetRoute(uint pid) => Routes.GetValueOrDefault(pid);

        public void SetRoute(uint pid, string endpointId)
        {
            if (pid == FailPid)
                throw new InvalidOperationException("Process exited");
            RouteWrites.Add((pid, endpointId));
            Routes[pid] = endpointId;
        }

        public void SetSessionVolume(string deviceId, uint pid, int percent) =>
            SessionWrites.Add((deviceId, pid, percent));

        public void SetDeviceVolume(string deviceId, int percent)
        {
            if (FailDeviceVolume)
                throw new InvalidOperationException("Endpoint invalidated");
            DeviceWrites.Add((deviceId, percent));
        }

        public void Dispose() { }
    }
}
