using System.Runtime.InteropServices;
using SertachUI.Services;

namespace SertachUI.Native;

internal sealed record AudioOutputDeviceInfo(
    string Id,
    string Name,
    bool IsDefault);

internal sealed record AudioAppSessionInfo(
    string SessionKey,
    uint ProcessId,
    string DisplayName,
    string? ExecutablePath,
    bool IsSystemSounds,
    int VolumePercent,
    bool IsMuted,
    bool IsActive);

/// <summary>
/// Minimal zero-dependency COM wrapper for Windows Core Audio master volume, mute,
/// and live audio output device listing/switching (speakers, headphones, Bluetooth, HDMI).
/// </summary>
internal sealed class CoreAudioVolume : IDisposable
{
    private const int EDataFlowRender = 0;
    private const int ERoleConsole = 0;
    private const int ERoleMultimedia = 1;
    private const int ERoleCommunications = 2;
    private const uint DEVICE_STATE_ACTIVE = 0x00000001;
    private const uint STGM_READ = 0x00000000;
    private const uint CLSCTX_ALL = 23;
    private const ushort VT_LPWSTR = 31;

    private static readonly PROPERTYKEY PKEY_Device_FriendlyName = new()
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 14,
    };

    private IMMDeviceEnumerator? _enumerator;
    private IMMDevice? _device;
    private IAudioEndpointVolume? _endpointVolume;
    private EndpointVolumeCallbackSink? _volumeSink;
    private DeviceNotificationSink? _deviceSink;
    private bool _volumeCallbackRegistered;
    private bool _deviceCallbackRegistered;
    private bool _disposed;

    public event Action<int, bool>? VolumeChanged;
    public event Action<string?>? DefaultOutputDeviceIdChanged;

    public CoreAudioVolume()
    {
        TryInitialize();
    }

    private void TryInitialize()
    {
        if (_disposed) return;
        try
        {
            if (_enumerator == null)
            {
                var enumeratorType = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
                if (enumeratorType == null) return;

                _enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(enumeratorType);
                if (_enumerator == null) return;

                _deviceSink ??= new DeviceNotificationSink(this);
                if (_enumerator.RegisterEndpointNotificationCallback(_deviceSink) == 0)
                {
                    _deviceCallbackRegistered = true;
                }
            }

            BindDefaultEndpointVolume();
        }
        catch
        {
            _endpointVolume = null;
        }
    }

    private void BindDefaultEndpointVolume()
    {
        UnregisterAndReleaseVolumeEndpoint();
        if (_enumerator == null || _disposed) return;

        try
        {
            int hr = _enumerator.GetDefaultAudioEndpoint(EDataFlowRender, ERoleMultimedia, out _device);
            if (hr != 0 || _device == null) return;

            var iid = typeof(IAudioEndpointVolume).GUID;
            hr = _device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object volObj);
            if (hr == 0)
            {
                _endpointVolume = volObj as IAudioEndpointVolume;
                if (_endpointVolume != null)
                {
                    _volumeSink ??= new EndpointVolumeCallbackSink(this);
                    if (_endpointVolume.RegisterControlChangeNotify(_volumeSink) == 0)
                    {
                        _volumeCallbackRegistered = true;
                    }
                }
            }
        }
        catch
        {
            _endpointVolume = null;
        }
    }

    private void OnNativeVolumeNotify(int percent, bool muted)
    {
        if (_disposed) return;
        VolumeChanged?.Invoke(percent, muted);
    }

    private void OnNativeDefaultDeviceChanged(string? deviceId)
    {
        if (_disposed) return;
        DefaultOutputDeviceIdChanged?.Invoke(deviceId);
    }

    /// <summary>
    /// Re-binds the endpoint volume callback on the STA UI thread after Windows switches default output,
    /// returning the new device's friendly name and whether it is a Bluetooth/headset output.
    /// </summary>
    public (string DeviceName, bool IsHeadsetOrBluetooth) RebindAndDescribeOutputDevice(string? deviceId)
    {
        if (_disposed) return (string.Empty, false);
        try
        {
            BindDefaultEndpointVolume();
            string name = ResolveFriendlyNameById(deviceId);
            if (string.IsNullOrWhiteSpace(name)) return (string.Empty, false);

            string lower = name.ToLowerInvariant();
            bool isHeadsetOrBt = lower.Contains("bluetooth")
                || lower.Contains("headphone")
                || lower.Contains("headset")
                || lower.Contains("airpods")
                || lower.Contains("buds")
                || lower.Contains("earbud")
                || lower.Contains("hands-free")
                || lower.Contains("kulaklık")
                || lower.Contains("kulaklik")
                || lower.Contains("bt ");
            return (name, isHeadsetOrBt);
        }
        catch
        {
            return (string.Empty, false);
        }
    }

    private string ResolveFriendlyNameById(string? deviceId)
    {
        if (_enumerator == null || string.IsNullOrWhiteSpace(deviceId)) return string.Empty;
        IMMDevice? dev = null;
        IPropertyStore? store = null;
        try
        {
            if (_enumerator.GetDevice(deviceId, out dev) != 0 || dev == null) return string.Empty;
            if (dev.OpenPropertyStore(STGM_READ, out store) != 0 || store == null) return string.Empty;
            var key = PKEY_Device_FriendlyName;
            if (store.GetValue(ref key, out PROPVARIANT pv) == 0)
            {
                try
                {
                    if (pv.vt == VT_LPWSTR && pv.val1 != IntPtr.Zero)
                    {
                        return (Marshal.PtrToStringUni(pv.val1) ?? string.Empty).Trim();
                    }
                }
                finally
                {
                    PropVariantClear(ref pv);
                }
            }
        }
        catch
        {
            // Ignore
        }
        finally
        {
            if (store != null) Marshal.ReleaseComObject(store);
            if (dev != null) Marshal.ReleaseComObject(dev);
        }
        return string.Empty;
    }

    public (int VolumePercent, bool Muted) GetVolumeState()
    {
        if (_endpointVolume == null) TryInitialize();
        if (_endpointVolume == null) return (50, false);

        try
        {
            int hr1 = _endpointVolume.GetMasterVolumeLevelScalar(out float scalar);
            int hr2 = _endpointVolume.GetMute(out bool muted);
            if (hr1 != 0 || hr2 != 0)
            {
                ResetComReferences();
                return (50, false);
            }
            return (Math.Clamp((int)Math.Round(scalar * 100f), 0, 100), muted);
        }
        catch
        {
            ResetComReferences();
            return (50, false);
        }
    }

    public void SetVolumePercent(int percent)
    {
        if (_endpointVolume == null) TryInitialize();
        if (_endpointVolume == null) return;

        try
        {
            float scalar = Math.Clamp(percent, 0, 100) / 100f;
            var ctx = Guid.Empty;
            _endpointVolume.SetMasterVolumeLevelScalar(scalar, ref ctx);
            if (percent > 0)
            {
                _endpointVolume.SetMute(false, ref ctx);
            }
        }
        catch
        {
            ResetComReferences();
        }
    }

    public bool ToggleMute()
    {
        if (_endpointVolume == null) TryInitialize();
        if (_endpointVolume == null) return false;

        try
        {
            _endpointVolume.GetMute(out bool muted);
            bool next = !muted;
            var ctx = Guid.Empty;
            _endpointVolume.SetMute(next, ref ctx);
            return next;
        }
        catch
        {
            ResetComReferences();
            return false;
        }
    }

    public List<AudioOutputDeviceInfo> GetOutputDevices()
    {
        var result = new List<AudioOutputDeviceInfo>();
        if (_enumerator == null) TryInitialize();
        if (_enumerator == null) return result;

        string? defaultId = null;
        IMMDevice? defaultDev = null;
        IMMDeviceCollection? collection = null;
        try
        {
            if (_enumerator.GetDefaultAudioEndpoint(EDataFlowRender, ERoleMultimedia, out defaultDev) == 0 && defaultDev != null)
            {
                defaultDev.GetId(out defaultId);
            }

            if (_enumerator.EnumAudioEndpoints(EDataFlowRender, DEVICE_STATE_ACTIVE, out collection) != 0 || collection == null)
            {
                return result;
            }

            if (collection.GetCount(out uint count) != 0) return result;

            for (uint i = 0; i < count; i++)
            {
                IMMDevice? dev = null;
                IPropertyStore? store = null;
                try
                {
                    if (collection.Item(i, out dev) != 0 || dev == null) continue;
                    if (dev.GetId(out string id) != 0 || string.IsNullOrWhiteSpace(id)) continue;

                    string name = Loc.T("audio.defaultDevice");
                    if (dev.OpenPropertyStore(STGM_READ, out store) == 0 && store != null)
                    {
                        var key = PKEY_Device_FriendlyName;
                        if (store.GetValue(ref key, out PROPVARIANT pv) == 0)
                        {
                            try
                            {
                                if (pv.vt == VT_LPWSTR && pv.val1 != IntPtr.Zero)
                                {
                                    string? s = Marshal.PtrToStringUni(pv.val1);
                                    if (!string.IsNullOrWhiteSpace(s)) name = s.Trim();
                                }
                            }
                            finally
                            {
                                PropVariantClear(ref pv);
                            }
                        }
                    }

                    bool isDef = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase);
                    result.Add(new AudioOutputDeviceInfo(id, name, isDef));
                }
                finally
                {
                    if (store != null) Marshal.ReleaseComObject(store);
                    if (dev != null) Marshal.ReleaseComObject(dev);
                }
            }
        }
        catch
        {
            // Ignore transient audio service errors
        }
        finally
        {
            if (collection != null) Marshal.ReleaseComObject(collection);
            if (defaultDev != null) Marshal.ReleaseComObject(defaultDev);
        }

        return result.OrderByDescending(d => d.IsDefault).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static readonly HashSet<string> HiddenSystemAudioProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "audiodg.exe",
        "svchost.exe",
        "dwm.exe",
        "sihost.exe",
        "ctfmon.exe",
        "csrss.exe",
        "winlogon.exe",
        "services.exe",
        "lsass.exe",
        "rundll32.exe",
        "dllhost.exe",
        "conhost.exe",
        "taskhostw.exe",
        "SearchHost.exe",
        "StartMenuExperienceHost.exe",
        "ShellExperienceHost.exe",
        "LockApp.exe",
        "RuntimeBroker.exe",
    };

    private static bool IsHiddenSystemAudioProcess(uint pid, string? exePath)
    {
        if (pid == 0 || pid == 4) return true;

        if (!string.IsNullOrWhiteSpace(exePath))
        {
            string fileName = System.IO.Path.GetFileName(exePath);
            if (!string.IsNullOrWhiteSpace(fileName) && HiddenSystemAudioProcesses.Contains(fileName))
                return true;
            return false;
        }

        try
        {
            using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
            if (!string.IsNullOrWhiteSpace(proc.ProcessName)
                && HiddenSystemAudioProcesses.Contains(proc.ProcessName + ".exe"))
            {
                return true;
            }
        }
        catch { }

        return false;
    }

    public List<AudioAppSessionInfo> GetAppAudioSessions()
    {
        var grouped = new Dictionary<string, AudioAppSessionInfo>(StringComparer.OrdinalIgnoreCase);
        if (_enumerator == null) TryInitialize();
        if (_enumerator == null) return new List<AudioAppSessionInfo>();

        IMMDevice? dev = null;
        IAudioSessionManager2? mgr = null;
        IAudioSessionEnumerator? sessionEnum = null;
        try
        {
            if (_enumerator.GetDefaultAudioEndpoint(EDataFlowRender, ERoleMultimedia, out dev) != 0 || dev == null)
                return new List<AudioAppSessionInfo>();

            var iid = typeof(IAudioSessionManager2).GUID;
            if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object mgrObj) != 0)
                return new List<AudioAppSessionInfo>();
            mgr = mgrObj as IAudioSessionManager2;
            if (mgr == null || mgr.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum == null)
                return new List<AudioAppSessionInfo>();

            if (sessionEnum.GetCount(out int count) != 0)
                return new List<AudioAppSessionInfo>();

            uint selfPid = (uint)Environment.ProcessId;
            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (sessionEnum.GetSession(i, out ctrl) != 0 || ctrl == null) continue;
                    if (ctrl is not IAudioSessionControl2 ctrl2 || ctrl is not ISimpleAudioVolume simpleVol) continue;

                    ctrl2.GetState(out int state);
                    if (state == 2) continue; // AudioSessionStateExpired

                    bool isSystem = ctrl2.IsSystemSoundsSession() == 0;
                    uint pid = 0;
                    if (!isSystem)
                    {
                        ctrl2.GetProcessId(out pid);
                        if (pid == 0 || pid == 4 || pid == selfPid) continue;
                    }

                    string? exePath = (!isSystem && pid != 0) ? Win32Native.GetProcessExecutablePath(pid) : null;
                    if (!isSystem && IsHiddenSystemAudioProcess(pid, exePath)) continue;
                    string sessionKey = isSystem
                        ? "system"
                        : (!string.IsNullOrWhiteSpace(exePath) ? exePath.ToLowerInvariant() : $"pid:{pid}");

                    string displayName = isSystem
                        ? string.Empty
                        : ResolveSessionDisplayName(ctrl2, pid, exePath);

                    if (simpleVol.GetMasterVolume(out float scalar) != 0) scalar = 1f;
                    simpleVol.GetMute(out bool isMuted);
                    int volPct = Math.Clamp((int)Math.Round(scalar * 100f), 0, 100);
                    bool isActive = state == 1; // AudioSessionStateActive

                    if (grouped.TryGetValue(sessionKey, out var existing))
                    {
                        bool preferNew = isActive && !existing.IsActive;
                        grouped[sessionKey] = existing with
                        {
                            IsActive = existing.IsActive || isActive,
                            VolumePercent = preferNew ? volPct : existing.VolumePercent,
                            IsMuted = preferNew ? isMuted : existing.IsMuted,
                            DisplayName = string.IsNullOrWhiteSpace(existing.DisplayName) ? displayName : existing.DisplayName,
                        };
                    }
                    else
                    {
                        grouped[sessionKey] = new AudioAppSessionInfo(
                            sessionKey, pid, displayName, exePath, isSystem, volPct, isMuted, isActive);
                    }
                }
                catch
                {
                    // Skip broken or exiting audio session cleanly
                }
                finally
                {
                    if (ctrl != null && Marshal.IsComObject(ctrl)) Marshal.ReleaseComObject(ctrl);
                }
            }
        }
        catch
        {
            // Ignore transient audio service errors
        }
        finally
        {
            if (sessionEnum != null && Marshal.IsComObject(sessionEnum)) Marshal.ReleaseComObject(sessionEnum);
            if (mgr != null && Marshal.IsComObject(mgr)) Marshal.ReleaseComObject(mgr);
            if (dev != null && Marshal.IsComObject(dev)) Marshal.ReleaseComObject(dev);
        }

        return grouped.Values
            .OrderBy(s => s.IsSystemSounds)
            .ThenByDescending(s => s.IsActive)
            .ThenBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public void SetAppSessionVolume(string sessionKey, int percent)
    {
        if (string.IsNullOrWhiteSpace(sessionKey)) return;
        float scalar = Math.Clamp(percent, 0, 100) / 100f;
        UpdateMatchingAppSessions(sessionKey, simpleVol =>
        {
            var ctx = Guid.Empty;
            simpleVol.SetMasterVolume(scalar, ref ctx);
            if (percent > 0) simpleVol.SetMute(false, ref ctx);
        });
    }

    public bool SetAppSessionMute(string sessionKey, bool muted)
    {
        if (string.IsNullOrWhiteSpace(sessionKey)) return false;
        UpdateMatchingAppSessions(sessionKey, simpleVol =>
        {
            var ctx = Guid.Empty;
            simpleVol.SetMute(muted, ref ctx);
        });
        return muted;
    }

    private void UpdateMatchingAppSessions(string sessionKey, Action<ISimpleAudioVolume> apply)
    {
        if (_enumerator == null) TryInitialize();
        if (_enumerator == null) return;

        IMMDevice? dev = null;
        IAudioSessionManager2? mgr = null;
        IAudioSessionEnumerator? sessionEnum = null;
        try
        {
            if (_enumerator.GetDefaultAudioEndpoint(EDataFlowRender, ERoleMultimedia, out dev) != 0 || dev == null) return;
            var iid = typeof(IAudioSessionManager2).GUID;
            if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object mgrObj) != 0) return;
            mgr = mgrObj as IAudioSessionManager2;
            if (mgr == null || mgr.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum == null) return;
            if (sessionEnum.GetCount(out int count) != 0) return;

            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (sessionEnum.GetSession(i, out ctrl) != 0 || ctrl == null) continue;
                    if (ctrl is not IAudioSessionControl2 ctrl2 || ctrl is not ISimpleAudioVolume simpleVol) continue;
                    ctrl2.GetState(out int state);
                    if (state == 2) continue;

                    bool isSystem = ctrl2.IsSystemSoundsSession() == 0;
                    uint pid = 0;
                    if (!isSystem) ctrl2.GetProcessId(out pid);
                    string? exePath = (!isSystem && pid != 0) ? Win32Native.GetProcessExecutablePath(pid) : null;
                    string key = isSystem
                        ? "system"
                        : (!string.IsNullOrWhiteSpace(exePath) ? exePath.ToLowerInvariant() : $"pid:{pid}");

                    if (string.Equals(key, sessionKey, StringComparison.OrdinalIgnoreCase))
                    {
                        apply(simpleVol);
                    }
                }
                catch { }
                finally
                {
                    if (ctrl != null && Marshal.IsComObject(ctrl)) Marshal.ReleaseComObject(ctrl);
                }
            }
        }
        catch { }
        finally
        {
            if (sessionEnum != null && Marshal.IsComObject(sessionEnum)) Marshal.ReleaseComObject(sessionEnum);
            if (mgr != null && Marshal.IsComObject(mgr)) Marshal.ReleaseComObject(mgr);
            if (dev != null && Marshal.IsComObject(dev)) Marshal.ReleaseComObject(dev);
        }
    }

    private static string ResolveSessionDisplayName(IAudioSessionControl2 ctrl2, uint pid, string? exePath)
    {
        try
        {
            if (ctrl2.GetDisplayName(out string rawName) == 0 && !string.IsNullOrWhiteSpace(rawName))
            {
                string trimmed = rawName.Trim();
                if (!trimmed.StartsWith("@", StringComparison.Ordinal)
                    && !trimmed.StartsWith("{", StringComparison.Ordinal))
                {
                    return trimmed;
                }
            }
        }
        catch { }

        if (!string.IsNullOrWhiteSpace(exePath))
        {
            try
            {
                var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrWhiteSpace(info.FileDescription))
                {
                    return info.FileDescription.Trim();
                }
            }
            catch { }

            string stem = System.IO.Path.GetFileNameWithoutExtension(exePath);
            if (!string.IsNullOrWhiteSpace(stem))
            {
                return char.ToUpper(stem[0], System.Globalization.CultureInfo.CurrentCulture) + stem[1..];
            }
        }

        if (pid != 0)
        {
            try
            {
                using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
                if (!string.IsNullOrWhiteSpace(proc.ProcessName))
                {
                    return proc.ProcessName;
                }
            }
            catch { }
        }

        return string.Format(Loc.T("audio.appFallback"), pid);
    }

    public bool SetDefaultOutputDevice(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return false;
        object? policyObj = null;
        try
        {
            var policyType = Type.GetTypeFromCLSID(new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9"));
            if (policyType == null) return false;

            policyObj = Activator.CreateInstance(policyType);
            if (policyObj is not IPolicyConfig policy) return false;

            int hr1 = policy.SetDefaultEndpoint(deviceId, ERoleConsole);
            int hr2 = policy.SetDefaultEndpoint(deviceId, ERoleMultimedia);
            policy.SetDefaultEndpoint(deviceId, ERoleCommunications);

            // Re-bind endpoint volume wrapper to the newly selected default output
            ResetComReferences();
            TryInitialize();
            return hr1 == 0 || hr2 == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (policyObj != null && Marshal.IsComObject(policyObj))
            {
                Marshal.ReleaseComObject(policyObj);
            }
        }
    }

    private void UnregisterAndReleaseVolumeEndpoint()
    {
        if (_endpointVolume != null)
        {
            if (_volumeCallbackRegistered && _volumeSink != null)
            {
                try { _endpointVolume.UnregisterControlChangeNotify(_volumeSink); } catch { }
            }
            _volumeCallbackRegistered = false;
            try { Marshal.ReleaseComObject(_endpointVolume); } catch { }
            _endpointVolume = null;
        }
        if (_device != null)
        {
            try { Marshal.ReleaseComObject(_device); } catch { }
            _device = null;
        }
    }

    private void ResetComReferences()
    {
        UnregisterAndReleaseVolumeEndpoint();
        if (_enumerator != null)
        {
            if (_deviceCallbackRegistered && _deviceSink != null)
            {
                try { _enumerator.UnregisterEndpointNotificationCallback(_deviceSink); } catch { }
            }
            _deviceCallbackRegistered = false;
            try { Marshal.ReleaseComObject(_enumerator); } catch { }
            _enumerator = null;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        ResetComReferences();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt;
        public ushort r1;
        public ushort r2;
        public ushort r3;
        public IntPtr val1;
        public IntPtr val2;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);

        [PreserveSig]
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);

        [PreserveSig]
        int RegisterEndpointNotificationCallback(IMMNotificationClient pClient);

        [PreserveSig]
        int UnregisterEndpointNotificationCallback(IMMNotificationClient pClient);
    }

    [ComImport]
    [Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, uint newState);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? defaultDeviceId);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, PROPERTYKEY key);
    }

    [ComImport]
    [Guid("657804FA-D6AD-4496-8A60-352752AF4F89")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolumeCallback
    {
        [PreserveSig]
        int OnNotify(IntPtr pNotify);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AUDIO_VOLUME_NOTIFICATION_DATA
    {
        public Guid guidEventContext;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bMuted;
        public float fMasterVolume;
        public uint nChannels;
    }

    private sealed class EndpointVolumeCallbackSink : IAudioEndpointVolumeCallback
    {
        private readonly CoreAudioVolume _owner;
        public EndpointVolumeCallbackSink(CoreAudioVolume owner) => _owner = owner;

        public int OnNotify(IntPtr pNotify)
        {
            if (pNotify == IntPtr.Zero) return 0;
            try
            {
                var data = Marshal.PtrToStructure<AUDIO_VOLUME_NOTIFICATION_DATA>(pNotify);
                int pct = Math.Clamp((int)Math.Round(data.fMasterVolume * 100f), 0, 100);
                _owner.OnNativeVolumeNotify(pct, data.bMuted);
            }
            catch
            {
                // Never throw across COM boundary
            }
            return 0;
        }
    }

    private sealed class DeviceNotificationSink : IMMNotificationClient
    {
        private readonly CoreAudioVolume _owner;
        public DeviceNotificationSink(CoreAudioVolume owner) => _owner = owner;

        public int OnDeviceStateChanged(string deviceId, uint newState) => 0;
        public int OnDeviceAdded(string pwstrDeviceId) => 0;
        public int OnDeviceRemoved(string deviceId) => 0;

        public int OnDefaultDeviceChanged(int flow, int role, string? defaultDeviceId)
        {
            if (flow == EDataFlowRender && role == ERoleMultimedia)
            {
                _owner.OnNativeDefaultDeviceChanged(defaultDeviceId);
            }
            return 0;
        }

        public int OnPropertyValueChanged(string pwstrDeviceId, PROPERTYKEY key) => 0;
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig]
        int GetCount(out uint pcDevices);

        [PreserveSig]
        int Item(uint nDevice, out IMMDevice ppDevice);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint cProps);

        [PreserveSig]
        int GetAt(uint iProp, out PROPERTYKEY pkey);

        [PreserveSig]
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);

        [PreserveSig]
        int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);

        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);

        [PreserveSig]
        int GetState(out uint pdwState);
    }

    [ComImport]
    [Guid("F8679F50-850A-41CF-9C72-430F290290C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr ppFormat);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, IntPtr ppFormat);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pmftPeriod);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pMode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, int eRole);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, int bVisible);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig]
        int RegisterControlChangeNotify(IAudioEndpointVolumeCallback pNotify);

        [PreserveSig]
        int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback pNotify);

        [PreserveSig]
        int GetChannelCount(out uint pnChannelCount);

        [PreserveSig]
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);

        [PreserveSig]
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);

        [PreserveSig]
        int GetMasterVolumeLevel(out float pfLevelDB);

        [PreserveSig]
        int GetMasterVolumeLevelScalar(out float pfLevel);

        [PreserveSig]
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);

        [PreserveSig]
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);

        [PreserveSig]
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);

        [PreserveSig]
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);

        [PreserveSig]
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);

        [PreserveSig]
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    [ComImport]
    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(ref Guid AudioSessionGuid, uint StreamFlags, out IAudioSessionControl SessionControl);
        [PreserveSig] int GetSimpleAudioVolume(ref Guid AudioSessionGuid, uint StreamFlags, out ISimpleAudioVolume AudioVolume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
    }

    [ComImport]
    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int SessionCount);
        [PreserveSig] int GetSession(int SessionCount, out IAudioSessionControl Session);
    }

    [ComImport]
    [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetGroupingParam(out Guid pRetVal);
        [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);
    }

    [ComImport]
    [Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl base vtable slots (must match exact order under InterfaceIsIUnknown)
        [PreserveSig] int GetState(out int pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetGroupingParam(out Guid pRetVal);
        [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);

        // IAudioSessionControl2 slots
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetProcessId(out uint pRetVal);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    [ComImport]
    [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float fLevel, ref Guid EventContext);
        [PreserveSig] int GetMasterVolume(out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid EventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }
}
