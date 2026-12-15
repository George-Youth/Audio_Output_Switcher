using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AudioSwitcher;

internal sealed class WindowsAudioBackend : IAudioBackend
{
    private static readonly PropertyKey FriendlyName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
    private static readonly PropertyKey FormFactor = new(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0);
    private readonly IMMDeviceEnumerator _enumerator;
    private readonly EndpointNotifications _notifications;
    private readonly int _sessionId;
    private readonly Dictionary<uint, string> _observedKeys = new();
    private AppAudioPolicy? _policy;
    private bool _disposed;

    public WindowsAudioBackend(Action onDevicesChanged)
    {
        using var self = Process.GetCurrentProcess();
        _sessionId = self.SessionId;
        _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        _notifications = new EndpointNotifications(onDevicesChanged);
        try
        {
            _enumerator.RegisterEndpointNotificationCallback(_notifications);
        }
        catch
        {
            Marshal.ReleaseComObject(_enumerator);
            throw;
        }
    }

    public AudioSnapshot Scan(IReadOnlyCollection<string> configuredKeys, IEnumerable<string>? listKeys = null)
    {
        var devices = new List<AudioDevice>();
        var apps = new List<AudioApp>();
        var identities = new Dictionary<uint, AppIdentity?>();
        var keys = configuredKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var warnings = new HashSet<string>();
        uint count;
        var defaultId = DefaultDeviceId();
        _enumerator.EnumAudioEndpoints(0, 1, out var endpoints); // eRender, DEVICE_STATE_ACTIVE
        try
        {
            endpoints.GetCount(out count);
            for (uint i = 0; i < count; i++)
            {
                IMMDevice? endpoint = null;
                string name = $"设备 {i + 1}";
                try
                {
                    endpoints.Item(i, out endpoint);
                    endpoint.GetId(out var id);
                    name = id;
                    bool speakers = false;
                    try { (name, speakers) = Describe(endpoint, id); }
                    catch (Exception ex) when (IsAudioInteropError(ex))
                    {
                        warnings.Add($"无法读取设备名称或类型 (0x{ex.HResult:X8})");
                    }
                    devices.Add(new AudioDevice(id, name, speakers,
                        string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase), ReadDeviceVolume(endpoint)));
                    VisitSessions(endpoint, (pid, volume, active) =>
                    {
                        if (!identities.TryGetValue(pid, out var identity))
                            identities[pid] = identity = IdentifyProcess(pid);
                        if (identity is null) return;

                        volume.GetMasterVolume(out var scalar);
                        apps.Add(new AudioApp(pid, identity.RuleKey(keys), identity.Name, id, Percent(scalar), active));
                    }, ex => warnings.Add($"{name} 的音频会话无法读取 (0x{ex.HResult:X8})"));
                }
                catch (COMException ex) when (IsTransientEndpointError(ex))
                {
                    // The next endpoint notification or poll observes the new topology.
                }
                catch (Exception ex) when (IsAudioInteropError(ex))
                {
                    warnings.Add($"{name} 的音频信息无法读取 (0x{ex.HResult:X8})");
                }
                finally { if (endpoint != null) Marshal.ReleaseComObject(endpoint); }
            }
        }
        finally { Marshal.ReleaseComObject(endpoints); }

        AddConfiguredProcesses(keys, listKeys, apps, identities);
        _observedKeys.Clear();
        foreach (var app in apps) _observedKeys[app.Pid] = app.Key;
        var warning = warnings.Count == 0 ? null : string.Join("；", warnings) + "。请在当前登录用户的桌面运行，并检查设备连接和 Windows 音频服务。";
        return new AudioSnapshot(devices, apps, warning, DevicesComplete: devices.Count == count);
    }

    private string? DefaultDeviceId()
    {
        var hr = _enumerator.GetDefaultAudioEndpoint(0, 1, out var device);
        if (hr == unchecked((int)0x80070490)) return null; // No active playback device.
        Marshal.ThrowExceptionForHR(hr);
        try
        {
            device.GetId(out var id);
            return id;
        }
        finally { Marshal.ReleaseComObject(device); }
    }

    private static (string Name, bool Speakers) Describe(IMMDevice device, string id)
    {
        device.OpenPropertyStore(0, out var store);
        try
        {
            store.GetValue(FriendlyName, out var name);
            string? friendlyName;
            try { friendlyName = name.Type == 31 ? Marshal.PtrToStringUni(name.Pointer) : null; } // VT_LPWSTR
            finally { AudioNative.PropVariantClear(ref name); }

            store.GetValue(FormFactor, out var form);
            try
            {
                // EndpointFormFactor.Speakers, not an assertion that a USB device is built-in.
                return (friendlyName ?? id, (form.Type is 19 or 3) && form.Number == 1);
            }
            finally { AudioNative.PropVariantClear(ref form); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    private static int ReadDeviceVolume(IMMDevice device)
    {
        try
        {
            var volume = Activate<IAudioEndpointVolume>(device);
            try
            {
                volume.GetMasterVolumeLevelScalar(out var scalar);
                return Percent(scalar);
            }
            finally { Marshal.ReleaseComObject(volume); }
        }
        catch (Exception ex) when (IsAudioInteropError(ex)) { return -1; }
    }

    public void SetDeviceVolume(string deviceId, int percent)
    {
        var scalar = ToScalar(percent);
        _enumerator.GetDevice(deviceId, out var device);
        try
        {
            var volume = Activate<IAudioEndpointVolume>(device);
            try { volume.SetMasterVolumeLevelScalar(scalar, IntPtr.Zero); }
            finally { Marshal.ReleaseComObject(volume); }
        }
        finally { Marshal.ReleaseComObject(device); }
    }

    public void SetSessionVolume(string deviceId, uint pid, int percent)
    {
        var scalar = ToScalar(percent);
        using var process = OpenObservedProcess(pid);
        _enumerator.GetDevice(deviceId, out var endpoint);
        try
        {
            VisitSessions(endpoint, (sessionPid, volume, _) =>
            {
                if (sessionPid == pid) volume.SetMasterVolume(scalar, IntPtr.Zero);
            });
        }
        finally { Marshal.ReleaseComObject(endpoint); }
    }

    private static void VisitSessions(IMMDevice device, Action<uint, ISimpleAudioVolume, bool> visit,
        Action<Exception>? reportReadFailure = null)
    {
        var manager = Activate<IAudioSessionManager2>(device);
        try
        {
            manager.GetSessionEnumerator(out var sessions);
            try
            {
                sessions.GetCount(out var count);
                for (int i = 0; i < count; i++)
                {
                    object? item = null;
                    try
                    {
                        sessions.GetSession(i, out item);
                        var control = (IAudioSessionControl2)item;
                        control.GetState(out var state);
                        // Only sessions with an unambiguous owner can receive per-app rules.
                        if (state == 2 || control.IsSystemSoundsSession() != 1 ||
                            control.GetProcessId(out var pid) != 0 || pid == 0) continue;
                        visit(pid, (ISimpleAudioVolume)item, state == 1);
                    }
                    catch (COMException ex) when (IsTransientEndpointError(ex)) { }
                    catch (Exception ex) when (reportReadFailure != null && IsAudioInteropError(ex))
                    {
                        reportReadFailure(ex);
                    }
                    finally { if (item != null) Marshal.ReleaseComObject(item); }
                }
            }
            finally { Marshal.ReleaseComObject(sessions); }
        }
        finally { Marshal.ReleaseComObject(manager); }
    }

    private static bool IsAudioInteropError(Exception ex) => ex is COMException or UnauthorizedAccessException or InvalidCastException;

    private static bool IsTransientEndpointError(COMException ex) => ex.HResult is
        unchecked((int)0x88890004) or // AUDCLNT_E_DEVICE_INVALIDATED
        unchecked((int)0x88890026) or // AUDCLNT_E_RESOURCES_INVALIDATED
        unchecked((int)0x80070490) or // ERROR_NOT_FOUND
        unchecked((int)0x80010108);   // RPC_E_DISCONNECTED

    private static T Activate<T>(IMMDevice device) where T : class
    {
        device.Activate(typeof(T).GUID, 23, IntPtr.Zero, out var value); // CLSCTX_ALL
        try { return (T)value; }
        catch { Marshal.ReleaseComObject(value); throw; }
    }

    private static int Percent(float level) => Math.Clamp((int)MathF.Round(level * 100), 0, 100);

    private static float ToScalar(int percent)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(percent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100);
        return percent / 100f;
    }

    private void AddConfiguredProcesses(HashSet<string> keys, IEnumerable<string>? listKeys, List<AudioApp> apps,
        Dictionary<uint, AppIdentity?> identities)
    {
        // Policy is persisted per application. One PID suffices for applications without a session.
        var missing = new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase);
        // List preferences can also identify a running app, but must never change
        // which audio rule wins when its executable has a packaged identity.
        if (listKeys != null) missing.UnionWith(listKeys);
        missing.ExceptWith(apps.Select(a => a.Key));
        if (missing.Count == 0) return;
        var exeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasPackages = false;
        foreach (var key in missing)
        {
            if (key.StartsWith("aumid:", StringComparison.OrdinalIgnoreCase)) hasPackages = true;
            else exeNames.Add(Path.GetFileNameWithoutExtension(key));
        }

        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    uint pid = (uint)process.Id;
                    if (missing.Count == 0 || identities.ContainsKey(pid) || (!hasPackages && !exeNames.Contains(process.ProcessName)) ||
                        process.SessionId != _sessionId) continue;
                    var identity = IdentifyProcess(pid);
                    if (identity == null) continue;
                    var key = identity.RuleKey(keys);
                    if (missing.Remove(key))
                        apps.Add(new AudioApp(pid, key, identity.Name, string.Empty, -1, false));
                }
                catch (InvalidOperationException) { } // Exited during enumeration.
                catch (Win32Exception) { } // Protected process.
            }
        }
    }

    private sealed record AppIdentity(string Key, string Path, string Name)
    {
        // A manually added executable can belong to a packaged app. Keep AUMID when both rules exist.
        public string RuleKey(HashSet<string> keys) => !keys.Contains(Key) && keys.Contains(Path) ? Path : Key;
        public bool Matches(string key) => string.Equals(Key, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path, key, StringComparison.OrdinalIgnoreCase);
    }

    private static AppIdentity? IdentifyProcess(uint pid)
    {
        using var process = AudioNative.OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        return process.IsInvalid ? null : IdentifyProcess(process);
    }

    private static AppIdentity? IdentifyProcess(SafeProcessHandle process)
    {
        var buffer = new StringBuilder(512);
        var length = (uint)buffer.Capacity;
        if (!AudioNative.QueryFullProcessImageNameW(process, 0, buffer, ref length))
        {
            buffer.EnsureCapacity(32768);
            length = (uint)buffer.Capacity;
            if (!AudioNative.QueryFullProcessImageNameW(process, 0, buffer, ref length)) return null;
        }
        var path = buffer.ToString();
        var key = path;
        uint packageLength = 0;
        if (AudioNative.GetPackageFamilyName(process, ref packageLength, IntPtr.Zero) == 122)
        {
            uint idLength = 0;
            if (AudioNative.GetApplicationUserModelId(process, ref idLength, null) == 122 && idLength is > 0 and <= 32768)
            {
                var id = new StringBuilder((int)idLength);
                if (AudioNative.GetApplicationUserModelId(process, ref idLength, id) == 0)
                    key = "aumid:" + id;
            }
        }
        return new AppIdentity(key, path, Path.GetFileNameWithoutExtension(path));
    }

    private SafeProcessHandle OpenObservedProcess(uint pid)
    {
        var process = AudioNative.OpenProcess(0x1000, false, pid);
        if (!process.IsInvalid && _observedKeys.TryGetValue(pid, out var expected) &&
            IdentifyProcess(process)?.Matches(expected) == true)
            return process; // Holding this handle also prevents PID reuse during the operation.
        process.Dispose();
        throw new InvalidOperationException("应用已退出或进程发生变化，请等待下一次检测。");
    }

    public string? GetRoute(uint pid)
    {
        using var process = OpenObservedProcess(pid);
        try { return (_policy ??= new AppAudioPolicy()).Get(pid); }
        catch (COMException) { ResetPolicy(); throw; }
    }

    public void SetRoute(uint pid, string endpointId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);
        using var process = OpenObservedProcess(pid);
        try { (_policy ??= new AppAudioPolicy()).Set(pid, endpointId); }
        catch (COMException) { ResetPolicy(); throw; }
    }

    private void ResetPolicy()
    {
        _policy?.Dispose();
        _policy = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifications.Stop();
        try { _enumerator.UnregisterEndpointNotificationCallback(_notifications); }
        catch (COMException) { } // Audio service may already have stopped.
        finally
        {
            Marshal.ReleaseComObject(_enumerator);
            ResetPolicy();
        }
    }
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class EndpointNotifications(Action changed) : IMMNotificationClient
{
    private Action? _changed = changed;
    internal void Stop() => Interlocked.Exchange(ref _changed, null);
    private int Notify()
    {
        // The worker only posts a message. Never enumerate audio devices on a callback thread.
        try { Volatile.Read(ref _changed)?.Invoke(); }
        catch (InvalidOperationException) { } // Worker window has closed.
        return 0;
    }
    public int OnDeviceStateChanged(string id, uint state) => Notify();
    public int OnDeviceAdded(string id) => Notify();
    public int OnDeviceRemoved(string id) => Notify();
    public int OnDefaultDeviceChanged(int flow, int role, string? id) => flow == 0 ? Notify() : 0;
    public int OnPropertyValueChanged(string id, PropertyKey key) => Notify();
}

// Windows has no public setter for a different process's persisted endpoint.
// Windows 11 ABI verified against EarTrumpet's IAudioPolicyConfigFactoryVariantFor21H2.
// https://github.com/File-New-Project/EarTrumpet/blob/master/EarTrumpet/Interop/MMDeviceAPI/IAudioPolicyConfigFactoryVariantFor21H2.cs
internal sealed class AppAudioPolicy : IDisposable
{
    private const string ClassId = "Windows.Media.Internal.AudioPolicyConfig";
    private const string Prefix = @"\\?\SWD#MMDEVAPI#";
    private const string Suffix = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
    private static readonly Guid FactoryId = new("ab3d4648-e242-459f-b02f-541c70306324");
    private static readonly int[] RenderRoles = [0, 1, 2]; // Console, multimedia, communications.
    private IntPtr _factory;
    private readonly SetEndpoint _set;
    private readonly GetEndpoint _get;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetEndpoint(IntPtr self, uint pid, int flow, int role, IntPtr id);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetEndpoint(IntPtr self, uint pid, int flow, int role, out IntPtr id);

    public AppAudioPolicy()
    {
        int apartment = Thread.CurrentThread.GetApartmentState() == ApartmentState.STA ? 0 : 1;
        Marshal.ThrowExceptionForHR(AudioNative.RoInitialize(apartment));
        try
        {
            var className = HString(ClassId);
            try
            {
                int hr = AudioNative.RoGetActivationFactory(className, FactoryId, out _factory);
                if (hr < 0)
                    throw new InvalidOperationException($"此 Windows 版本的应用输出策略接口不可用 (0x{hr:X8})。");
            }
            finally { AudioNative.WindowsDeleteString(className); }

            // IInspectable occupies slots 0..5. Nineteen policy methods precede these two.
            var table = Marshal.ReadIntPtr(_factory);
            _set = Marshal.GetDelegateForFunctionPointer<SetEndpoint>(Marshal.ReadIntPtr(table, 25 * IntPtr.Size));
            _get = Marshal.GetDelegateForFunctionPointer<GetEndpoint>(Marshal.ReadIntPtr(table, 26 * IntPtr.Size));
        }
        catch
        {
            if (_factory != IntPtr.Zero) Marshal.Release(_factory);
            AudioNative.RoUninitialize();
            throw;
        }
    }

    public string? Get(uint pid)
    {
        string? endpoint = null;
        foreach (var role in RenderRoles)
        {
            int hr = _get(_factory, pid, 0, role, out var value);
            try
            {
                if (hr == unchecked((int)0x80070490) || hr == unchecked((int)0x80070002)) return null;
                Marshal.ThrowExceptionForHR(hr);
                if (value == IntPtr.Zero) return null;
                var buffer = AudioNative.WindowsGetStringRawBuffer(value, out var length);
                var packed = Marshal.PtrToStringUni(buffer, checked((int)length));
                if (string.IsNullOrEmpty(packed)) return null;
                var id = packed.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) &&
                    packed.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase)
                    ? packed[Prefix.Length..^Suffix.Length] : packed;
                if (endpoint != null && !string.Equals(endpoint, id, StringComparison.OrdinalIgnoreCase)) return null;
                endpoint = id;
            }
            finally { AudioNative.WindowsDeleteString(value); }
        }
        return endpoint;
    }

    public void Set(uint pid, string? endpoint)
    {
        // An empty HSTRING restores Windows' inherited default for this app.
        var value = endpoint is null ? IntPtr.Zero : HString(Prefix + endpoint + Suffix);
        try
        {
            foreach (var role in RenderRoles)
                Marshal.ThrowExceptionForHR(_set(_factory, pid, 0, role, value));
        }
        finally { AudioNative.WindowsDeleteString(value); }
    }

    private static IntPtr HString(string text)
    {
        Marshal.ThrowExceptionForHR(AudioNative.WindowsCreateString(text, (uint)text.Length, out var value));
        return value;
    }

    public void Dispose()
    {
        if (_factory == IntPtr.Zero) return;
        Marshal.Release(_factory);
        _factory = IntPtr.Zero;
        AudioNative.RoUninitialize();
    }
}
