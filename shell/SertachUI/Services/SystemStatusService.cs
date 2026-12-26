using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Windows.Forms;
using SertachUI.Models;
using SertachUI.Native;
using Microsoft.Win32;

namespace SertachUI.Services;

internal sealed record WifiNetworkInfo(
    string Ssid,
    string ProfileName,
    int SignalQuality,
    bool Connected,
    bool Secured,
    uint AuthAlgorithm,
    uint CipherAlgorithm,
    bool HasProfile);

public enum WifiConnectStatus
{
    Connected,
    InvalidPasswordLength,
    ProfileWriteFailed,
    AuthFailed,
    Failed,
}

public sealed record WifiConnectResult(WifiConnectStatus Status, uint ReasonCode = 0);

/// <summary>
/// Reads live Windows system metrics: Core Audio volume/mute, real Battery status,
/// WlanAPI Wi-Fi / Ethernet state, keyboard layout, screen brightness, and fullscreen app detection.
/// </summary>
internal sealed class SystemStatusService : IDisposable
{
    private readonly CoreAudioVolume _audio = new();
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private readonly object _wlanLock = new();
    private IntPtr _wlanHandle;
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private int _lastCpuPercent;

    // Tiered caches to avoid opening kernel RPC / registry / NIC enumeration every tick
    private DateTime _lastNetworkPollUtc = DateTime.MinValue;
    private (bool Connected, string NetworkType, string Ssid, int Strength, int SignalPercent) _cachedNetwork = (false, "none", string.Empty, 0, 0);
    private DateTime _lastSlowPollUtc = DateTime.MinValue;
    private (bool HasBattery, int Percent, bool Charging, string RemainingText) _cachedBattery = (false, 100, false, string.Empty);
    private bool _cachedSystemUsesLightTheme;
    private long _prevNetBytesRx = -1;
    private long _prevNetBytesTx = -1;
    private DateTime _prevNetSampleUtc = DateTime.MinValue;
    private DateTime _lastDrivesPollUtc = DateTime.MinValue;
    private List<DriveUsageDto> _cachedDrives = new();

    public event Action<int, bool>? VolumeChanged;
    public event Action<string?>? DefaultAudioOutputIdChanged;

    public SystemStatusService()
    {
        NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        _audio.VolumeChanged += (pct, muted) => VolumeChanged?.Invoke(pct, muted);
        _audio.DefaultOutputDeviceIdChanged += deviceId => DefaultAudioOutputIdChanged?.Invoke(deviceId);
    }

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        _lastNetworkPollUtc = DateTime.MinValue;
    }

    public SystemStatusDto ReadStatus(
        IntPtr activeExternalHwnd,
        bool windowsTaskbarHidden,
        bool includeNetworkSpeed = false,
        bool includeDrives = false)
    {
        var now = DateTime.UtcNow;
        var (volume, muted) = _audio.GetVolumeState();

        if ((now - _lastSlowPollUtc).TotalSeconds >= 5.0)
        {
            _lastSlowPollUtc = now;
            _cachedBattery = ReadBattery();
            _cachedSystemUsesLightTheme = ReadSystemUsesLightTheme();
        }

        if ((now - _lastNetworkPollUtc).TotalSeconds >= 3.5)
        {
            _lastNetworkPollUtc = now;
            _cachedNetwork = ReadNetwork();
        }

        string keyboardLayout = ReadKeyboardLayout(activeExternalHwnd);
        int cpu = ReadCpuPercent();
        int ram = ReadRamPercent();
        var (downBps, upBps) = includeNetworkSpeed ? ReadNetworkSpeed(now) : (0.0, 0.0);
        List<DriveUsageDto>? drives = includeDrives ? ReadFixedDrives(now) : null;

        return new SystemStatusDto
        {
            WifiConnected = _cachedNetwork.Connected,
            NetworkType = _cachedNetwork.NetworkType,
            WifiSsid = _cachedNetwork.Ssid,
            WifiStrength = _cachedNetwork.Strength,
            WifiSignalPercent = _cachedNetwork.SignalPercent,
            Volume = volume,
            Muted = muted,
            HasBattery = _cachedBattery.HasBattery,
            BatteryPercent = _cachedBattery.Percent,
            BatteryCharging = _cachedBattery.Charging,
            BatteryRemainingText = _cachedBattery.RemainingText,
            KeyboardLayout = keyboardLayout,
            WindowsTaskbarHidden = windowsTaskbarHidden,
            CpuPercent = cpu,
            RamPercent = ram,
            SystemUsesLightTheme = _cachedSystemUsesLightTheme,
            HiddenTrayApps = new List<HiddenTrayItemDto>(),
            NetDownBps = downBps,
            NetUpBps = upBps,
            Drives = drives,
        };
    }

    private (double DownBps, double UpBps) ReadNetworkSpeed(DateTime now)
    {
        long totalRx = 0;
        long totalTx = 0;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                if (IsVirtualAdapter(nic)) continue;
                var stats = nic.GetIPStatistics();
                totalRx += stats.BytesReceived;
                totalTx += stats.BytesSent;
            }
        }
        catch
        {
            return (0, 0);
        }

        double down = 0;
        double up = 0;
        if (_prevNetSampleUtc != DateTime.MinValue && _prevNetBytesRx >= 0 && _prevNetBytesTx >= 0)
        {
            double dt = (now - _prevNetSampleUtc).TotalSeconds;
            if (dt >= 0.35 && dt <= 15.0)
            {
                long dRx = totalRx - _prevNetBytesRx;
                long dTx = totalTx - _prevNetBytesTx;
                if (dRx >= 0) down = dRx / dt;
                if (dTx >= 0) up = dTx / dt;
            }
        }

        _prevNetBytesRx = totalRx;
        _prevNetBytesTx = totalTx;
        _prevNetSampleUtc = now;
        return (down, up);
    }

    private List<DriveUsageDto> ReadFixedDrives(DateTime now)
    {
        if ((now - _lastDrivesPollUtc).TotalSeconds < 30.0 && _cachedDrives.Count > 0)
        {
            return _cachedDrives;
        }

        _lastDrivesPollUtc = now;
        var list = new List<DriveUsageDto>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady || d.TotalSize <= 0) continue;
                double totalGb = d.TotalSize / (1024.0 * 1024.0 * 1024.0);
                double freeGb = d.TotalFreeSpace / (1024.0 * 1024.0 * 1024.0);
                double usedGb = Math.Max(0, totalGb - freeGb);
                int pct = Math.Clamp((int)Math.Round(usedGb / totalGb * 100.0), 0, 100);
                list.Add(new DriveUsageDto
                {
                    Name = d.Name.TrimEnd('\\'),
                    Label = d.VolumeLabel,
                    UsedGb = Math.Round(usedGb, 1),
                    TotalGb = Math.Round(totalGb, 1),
                    UsedPercent = pct,
                });
            }
        }
        catch
        {
            // Ignore drive query failure
        }

        _cachedDrives = list;
        return _cachedDrives;
    }

    public static bool ReadSystemUsesLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("SystemUsesLightTheme") is int val)
            {
                return val != 0;
            }
        }
        catch
        {
            // Default to dark mode on error
        }
        return false;
    }

    private int ReadCpuPercent()
    {
        if (!Win32Native.GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
        {
            return _lastCpuPercent;
        }

        ulong idle = idleFt.ToUInt64();
        ulong kernel = kernelFt.ToUInt64();
        ulong user = userFt.ToUInt64();

        if (_prevKernel != 0 || _prevUser != 0)
        {
            ulong dIdle = idle - _prevIdle;
            ulong dTotal = (kernel - _prevKernel) + (user - _prevUser);
            if (dTotal > 0)
            {
                double busy = 1.0 - ((double)dIdle / dTotal);
                _lastCpuPercent = Math.Clamp((int)Math.Round(busy * 100.0), 0, 100);
            }
        }

        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;
        return _lastCpuPercent;
    }

    private static int ReadRamPercent()
    {
        var mem = new Win32Native.MEMORYSTATUSEX
        {
            dwLength = (uint)Marshal.SizeOf<Win32Native.MEMORYSTATUSEX>(),
        };
        if (Win32Native.GlobalMemoryStatusEx(ref mem))
        {
            return Math.Clamp((int)mem.dwMemoryLoad, 0, 100);
        }
        return 0;
    }

    private static readonly Guid PowerOverlayEfficiency = new("961CC777-2547-4F9D-8174-7D86181B8A7A");
    private static readonly Guid PowerOverlayBalanced = Guid.Empty;
    private static readonly Guid PowerOverlayPerformance = new("DED574B5-45A0-4F42-8737-46345C09C238");

    public void SetVolume(int volume) => _audio.SetVolumePercent(volume);

    public bool ToggleMute() => _audio.ToggleMute();

    public List<AudioOutputDeviceInfo> GetAudioOutputDevices() => _audio.GetOutputDevices();

    public bool SetDefaultAudioOutputDevice(string deviceId) => _audio.SetDefaultOutputDevice(deviceId);

    public List<AudioAppSessionInfo> GetAppAudioSessions() => _audio.GetAppAudioSessions();

    public void SetAppSessionVolume(string sessionKey, int volume) => _audio.SetAppSessionVolume(sessionKey, volume);

    public bool SetAppSessionMute(string sessionKey, bool muted) => _audio.SetAppSessionMute(sessionKey, muted);

    public (string DeviceName, bool IsHeadsetOrBluetooth) RebindAndDescribeAudioDevice(string? deviceId) =>
        _audio.RebindAndDescribeOutputDevice(deviceId);

    public (bool Connected, string NetworkType, string Ssid, int Strength, int SignalPercent) ReadFreshNetworkSnapshot()
    {
        _cachedNetwork = ReadNetwork();
        _lastNetworkPollUtc = DateTime.UtcNow;
        return _cachedNetwork;
    }

    /// <summary>
    /// Reads Windows 11 Power Mode overlay: "efficiency" | "balanced" | "performance".
    /// </summary>
    public static string GetPowerMode()
    {
        try
        {
            if (Win32Native.PowerGetEffectiveOverlayScheme(out Guid guid) == 0)
            {
                if (guid == PowerOverlayEfficiency) return "efficiency";
                if (guid == PowerOverlayPerformance) return "performance";
            }
        }
        catch
        {
            // Ignore on systems without overlay power modes
        }
        return "balanced";
    }

    public static bool SetPowerMode(string mode)
    {
        Guid target = mode switch
        {
            "efficiency" => PowerOverlayEfficiency,
            "performance" => PowerOverlayPerformance,
            _ => PowerOverlayBalanced,
        };

        try
        {
            return Win32Native.PowerSetActiveOverlayScheme(target) == 0;
        }
        catch
        {
            return false;
        }
    }

    public void InvalidateNetworkCache()
    {
        _lastNetworkPollUtc = DateTime.MinValue;
    }

    public void InvalidateLocalizedCache()
    {
        _lastSlowPollUtc = DateTime.MinValue;
        _lastNetworkPollUtc = DateTime.MinValue;
    }

    public bool IsWifiRadioOn()
    {
        try
        {
            if (_wlanHandle == IntPtr.Zero)
            {
                if (Win32Native.WlanOpenHandle(2, IntPtr.Zero, out _, out _wlanHandle) != 0 || _wlanHandle == IntPtr.Zero)
                    return false;
            }
            if (Win32Native.WlanEnumInterfaces(_wlanHandle, IntPtr.Zero, out IntPtr listPtr) != 0 || listPtr == IntPtr.Zero)
                return false;

            try
            {
                var header = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO_LIST>(listPtr);
                if (header.dwNumberOfItems == 0) return false;
                var info = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO>(
                    listPtr + Marshal.SizeOf<Win32Native.WLAN_INTERFACE_INFO_LIST>());
                Guid guid = info.InterfaceGuid;

                if (Win32Native.WlanQueryInterface(
                    _wlanHandle,
                    ref guid,
                    Win32Native.WLAN_INTF_OPCODE_RADIO_STATE,
                    IntPtr.Zero,
                    out _,
                    out IntPtr dataPtr,
                    out _) == 0 && dataPtr != IntPtr.Zero)
                {
                    try
                    {
                        uint phyCount = (uint)Marshal.ReadInt32(dataPtr, 0);
                        int phySize = Marshal.SizeOf<Win32Native.WLAN_PHY_RADIO_STATE>();
                        for (uint p = 0; p < Math.Min(phyCount, 64u); p++)
                        {
                            var phy = Marshal.PtrToStructure<Win32Native.WLAN_PHY_RADIO_STATE>(dataPtr + 4 + (int)(p * phySize));
                            if (phy.dot11SoftwareRadioState == Win32Native.DOT11_RADIO_STATE_ON
                                && phy.dot11HardwareRadioState != Win32Native.DOT11_RADIO_STATE_OFF)
                            {
                                return true;
                            }
                        }
                        return false;
                    }
                    finally
                    {
                        Win32Native.WlanFreeMemory(dataPtr);
                    }
                }
            }
            finally
            {
                Win32Native.WlanFreeMemory(listPtr);
            }
        }
        catch
        {
            // Assume on if query unsupported
        }
        return true;
    }

    public bool SetWifiRadioState(bool turnOn)
    {
        try
        {
            if (_wlanHandle == IntPtr.Zero)
            {
                if (Win32Native.WlanOpenHandle(2, IntPtr.Zero, out _, out _wlanHandle) != 0 || _wlanHandle == IntPtr.Zero)
                    return false;
            }
            if (Win32Native.WlanEnumInterfaces(_wlanHandle, IntPtr.Zero, out IntPtr listPtr) != 0 || listPtr == IntPtr.Zero)
                return false;

            try
            {
                var header = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO_LIST>(listPtr);
                if (header.dwNumberOfItems == 0) return false;
                var info = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO>(
                    listPtr + Marshal.SizeOf<Win32Native.WLAN_INTERFACE_INFO_LIST>());
                Guid guid = info.InterfaceGuid;

                uint phyCount = 1;
                if (Win32Native.WlanQueryInterface(
                    _wlanHandle,
                    ref guid,
                    Win32Native.WLAN_INTF_OPCODE_RADIO_STATE,
                    IntPtr.Zero,
                    out _,
                    out IntPtr dataPtr,
                    out _) == 0 && dataPtr != IntPtr.Zero)
                {
                    try { phyCount = Math.Clamp((uint)Marshal.ReadInt32(dataPtr, 0), 1u, 8u); }
                    finally { Win32Native.WlanFreeMemory(dataPtr); }
                }

                bool anySucceeded = false;
                int state = turnOn ? Win32Native.DOT11_RADIO_STATE_ON : Win32Native.DOT11_RADIO_STATE_OFF;
                for (uint p = 0; p < phyCount; p++)
                {
                    var phyState = new Win32Native.WLAN_PHY_RADIO_STATE
                    {
                        dwPhyIndex = p,
                        dot11SoftwareRadioState = state,
                        dot11HardwareRadioState = 0,
                    };
                    uint res = Win32Native.WlanSetInterface(
                        _wlanHandle,
                        ref guid,
                        Win32Native.WLAN_INTF_OPCODE_RADIO_STATE,
                        (uint)Marshal.SizeOf<Win32Native.WLAN_PHY_RADIO_STATE>(),
                        ref phyState,
                        IntPtr.Zero);
                    if (res == 0) anySucceeded = true;
                }

                InvalidateNetworkCache();
                return anySucceeded;
            }
            finally
            {
                Win32Native.WlanFreeMemory(listPtr);
            }
        }
        catch
        {
            return false;
        }
    }

    public void RequestWifiScan()
    {
        try
        {
            if (_wlanHandle == IntPtr.Zero)
            {
                if (Win32Native.WlanOpenHandle(2, IntPtr.Zero, out _, out _wlanHandle) != 0 || _wlanHandle == IntPtr.Zero)
                    return;
            }
            if (Win32Native.WlanEnumInterfaces(_wlanHandle, IntPtr.Zero, out IntPtr listPtr) != 0 || listPtr == IntPtr.Zero)
                return;

            try
            {
                var header = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO_LIST>(listPtr);
                if (header.dwNumberOfItems == 0) return;
                var info = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO>(
                    listPtr + Marshal.SizeOf<Win32Native.WLAN_INTERFACE_INFO_LIST>());
                Guid guid = info.InterfaceGuid;
                Win32Native.WlanScan(_wlanHandle, ref guid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                InvalidateNetworkCache();
            }
            finally
            {
                Win32Native.WlanFreeMemory(listPtr);
            }
        }
        catch
        {
            // Ignore
        }
    }

    public List<WifiNetworkInfo> GetAvailableWifiNetworks()
    {
        var map = new Dictionary<string, WifiNetworkInfo>(StringComparer.OrdinalIgnoreCase);

        try
        {
            lock (_wlanLock)
            {
                if (_wlanHandle == IntPtr.Zero)
                {
                    if (Win32Native.WlanOpenHandle(2, IntPtr.Zero, out _, out _wlanHandle) != 0 || _wlanHandle == IntPtr.Zero)
                    {
                        _wlanHandle = IntPtr.Zero;
                        return new List<WifiNetworkInfo>();
                    }
                }

                if (Win32Native.WlanEnumInterfaces(_wlanHandle, IntPtr.Zero, out IntPtr listPtr) != 0 || listPtr == IntPtr.Zero)
                {
                    return new List<WifiNetworkInfo>();
                }

                try
                {
                    var header = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO_LIST>(listPtr);
                    int infoSize = Marshal.SizeOf<Win32Native.WLAN_INTERFACE_INFO>();
                    IntPtr itemBase = listPtr + Marshal.SizeOf<Win32Native.WLAN_INTERFACE_INFO_LIST>();

                    for (uint i = 0; i < header.dwNumberOfItems; i++)
                    {
                        var info = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO>(itemBase + (int)(i * infoSize));
                        Guid guid = info.InterfaceGuid;

                        if (Win32Native.WlanGetAvailableNetworkList(_wlanHandle, ref guid, 0, IntPtr.Zero, out IntPtr netListPtr) != 0
                            || netListPtr == IntPtr.Zero)
                        {
                            continue;
                        }

                        try
                        {
                            uint count = (uint)Marshal.ReadInt32(netListPtr, 0);
                            int netSize = Marshal.SizeOf<Win32Native.WLAN_AVAILABLE_NETWORK>();
                            IntPtr netBase = netListPtr + 8; // dwNumberOfItems (4) + dwIndex (4)

                            for (uint n = 0; n < count; n++)
                            {
                                var net = Marshal.PtrToStructure<Win32Native.WLAN_AVAILABLE_NETWORK>(netBase + (int)(n * netSize));
                                int ssidLen = (int)Math.Min(net.dot11Ssid.uSSIDLength, 32);
                                string ssid = ssidLen > 0
                                    ? Encoding.UTF8.GetString(net.dot11Ssid.ucSSID, 0, ssidLen).Trim()
                                    : net.strProfileName?.Trim() ?? string.Empty;
                                if (string.IsNullOrWhiteSpace(ssid)) continue;

                                bool connected = (net.dwFlags & Win32Native.WLAN_AVAILABLE_NETWORK_CONNECTED) != 0;
                                bool hasProfile = (net.dwFlags & Win32Native.WLAN_AVAILABLE_NETWORK_HAS_PROFILE) != 0
                                    && !string.IsNullOrWhiteSpace(net.strProfileName);
                                int signal = Math.Clamp((int)net.wlanSignalQuality, 0, 100);
                                var candidate = new WifiNetworkInfo(
                                    ssid,
                                    net.strProfileName?.Trim() ?? string.Empty,
                                    signal,
                                    connected,
                                    net.bSecurityEnabled != 0,
                                    net.dot11DefaultAuthAlgorithm,
                                    net.dot11DefaultCipherAlgorithm,
                                    hasProfile);

                                if (!map.TryGetValue(ssid, out var existing)
                                    || (candidate.Connected && !existing.Connected)
                                    || (candidate.Connected == existing.Connected && candidate.SignalQuality > existing.SignalQuality))
                                {
                                    map[ssid] = candidate;
                                }
                            }
                        }
                        finally
                        {
                            Win32Native.WlanFreeMemory(netListPtr);
                        }

                        if (map.Count > 0) break;
                    }
                }
                finally
                {
                    Win32Native.WlanFreeMemory(listPtr);
                }
            }
        }
        catch
        {
            // Ignore transient Wlan scan errors
        }

        return map.Values
            .OrderByDescending(n => n.Connected)
            .ThenByDescending(n => n.HasProfile)
            .ThenByDescending(n => n.SignalQuality)
            .Take(8)
            .ToList();
    }

    public bool ConnectWifiProfile(string profileName)
    {
        if (string.IsNullOrWhiteSpace(profileName)) return false;
        try
        {
            lock (_wlanLock)
            {
                if (_wlanHandle == IntPtr.Zero)
                {
                    if (Win32Native.WlanOpenHandle(2, IntPtr.Zero, out _, out _wlanHandle) != 0 || _wlanHandle == IntPtr.Zero)
                        return false;
                }

                if (Win32Native.WlanEnumInterfaces(_wlanHandle, IntPtr.Zero, out IntPtr listPtr) != 0 || listPtr == IntPtr.Zero)
                    return false;

                try
                {
                    var header = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO_LIST>(listPtr);
                    if (header.dwNumberOfItems == 0) return false;
                    var info = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO>(
                        listPtr + Marshal.SizeOf<Win32Native.WLAN_INTERFACE_INFO_LIST>());
                    Guid guid = info.InterfaceGuid;

                    var connParams = new Win32Native.WLAN_CONNECTION_PARAMETERS
                    {
                        wlanConnectionMode = 0, // profile
                        strProfile = profileName,
                        pDot11Ssid = IntPtr.Zero,
                        pDesiredBssidList = IntPtr.Zero,
                        dot11BssType = 3, // any
                        dwFlags = 0,
                    };
                    uint res = Win32Native.WlanConnect(_wlanHandle, ref guid, ref connParams, IntPtr.Zero);
                    InvalidateNetworkCache();
                    return res == 0;
                }
                finally
                {
                    Win32Native.WlanFreeMemory(listPtr);
                }
            }
        }
        catch
        {
            return false;
        }
    }

    public bool IsWifiPasswordValid(WifiNetworkInfo network, string password) =>
        ValidateWifiPassword(network, password, out _);

    public bool ConnectWifiWithPassword(WifiNetworkInfo network, string password, bool autoConnect)
    {
        string? authentication = GetWifiAuthenticationName(network.AuthAlgorithm);
        if (authentication is null || (_wlanHandle == IntPtr.Zero && !TryOpenWlanHandle()))
        {
            return false;
        }

        string encryption = GetWifiEncryptionName(network.CipherAlgorithm, network.AuthAlgorithm);
        if (!ValidateWifiPassword(network, password, out string keyType))
        {
            return false;
        }

        string profileName = (network.HasProfile && !string.IsNullOrWhiteSpace(network.ProfileName))
            ? network.ProfileName
            : network.Ssid;
        string profileXml = BuildWifiProfileXml(network.Ssid, profileName, authentication, encryption, keyType, password, autoConnect);

        if (Win32Native.WlanEnumInterfaces(_wlanHandle, IntPtr.Zero, out IntPtr listPtr) != 0 || listPtr == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            var header = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO_LIST>(listPtr);
            if (header.dwNumberOfItems == 0) return false;
            var info = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO>(
                listPtr + Marshal.SizeOf<Win32Native.WLAN_INTERFACE_INFO_LIST>());
            Guid guid = info.InterfaceGuid;
            if (SetWifiProfile(_wlanHandle, ref guid, network.Ssid, profileXml, out _) != 0)
            {
                return false;
            }

            var connParams = new Win32Native.WLAN_CONNECTION_PARAMETERS
            {
                wlanConnectionMode = 0,
                strProfile = profileName,
                pDot11Ssid = IntPtr.Zero,
                pDesiredBssidList = IntPtr.Zero,
                dot11BssType = 3,
                dwFlags = 0,
            };
            uint result = Win32Native.WlanConnect(_wlanHandle, ref guid, ref connParams, IntPtr.Zero);
            InvalidateNetworkCache();
            return result == 0;
        }
        finally
        {
            Win32Native.WlanFreeMemory(listPtr);
        }
    }

    public Task<WifiConnectResult> ConnectWifiAndWaitAsync(
        WifiNetworkInfo network,
        string? password,
        bool autoConnect,
        CancellationToken ct = default)
    {
        return Task.Run(async () =>
        {
            bool writingProfile = !string.IsNullOrEmpty(password) || (!network.HasProfile && !network.Secured);
            string? authentication = null;
            string encryption = string.Empty;
            string keyType = string.Empty;

            if (writingProfile)
            {
                authentication = GetWifiAuthenticationName(network.AuthAlgorithm);
                if (authentication is null)
                {
                    return new WifiConnectResult(WifiConnectStatus.Failed);
                }

                encryption = GetWifiEncryptionName(network.CipherAlgorithm, network.AuthAlgorithm);
                if (!ValidateWifiPassword(network, password ?? string.Empty, out keyType))
                {
                    return new WifiConnectResult(WifiConnectStatus.InvalidPasswordLength);
                }
            }

            if (Win32Native.WlanOpenHandle(2, IntPtr.Zero, out _, out IntPtr clientHandle) != 0 || clientHandle == IntPtr.Zero)
            {
                return new WifiConnectResult(WifiConnectStatus.Failed);
            }

            Win32Native.WLAN_NOTIFICATION_CALLBACK? callback = null;
            bool notificationsRegistered = false;
            bool createdNewProfile = false;
            bool connected = false;
            Guid guid = Guid.Empty;
            string profileName = (network.HasProfile && !string.IsNullOrWhiteSpace(network.ProfileName))
                ? network.ProfileName
                : network.Ssid;

            try
            {
                if (Win32Native.WlanEnumInterfaces(clientHandle, IntPtr.Zero, out IntPtr listPtr) != 0 || listPtr == IntPtr.Zero)
                {
                    return new WifiConnectResult(WifiConnectStatus.Failed);
                }

                try
                {
                    var header = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO_LIST>(listPtr);
                    if (header.dwNumberOfItems == 0)
                    {
                        return new WifiConnectResult(WifiConnectStatus.Failed);
                    }
                    var info = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO>(
                        listPtr + Marshal.SizeOf<Win32Native.WLAN_INTERFACE_INFO_LIST>());
                    guid = info.InterfaceGuid;
                }
                finally
                {
                    Win32Native.WlanFreeMemory(listPtr);
                }

                if (writingProfile)
                {
                    string profileXml = BuildWifiProfileXml(
                        network.Ssid,
                        profileName,
                        authentication!,
                        encryption,
                        keyType,
                        password ?? string.Empty,
                        autoConnect);
                    uint setErr = SetWifiProfile(clientHandle, ref guid, network.Ssid, profileXml, out uint setReason);
                    if (setErr != 0)
                    {
                        return new WifiConnectResult(WifiConnectStatus.ProfileWriteFailed, setReason != 0 ? setReason : setErr);
                    }
                    createdNewProfile = !network.HasProfile;
                }

                var tcs = new TaskCompletionSource<(bool Success, uint ReasonCode)>(TaskCreationOptions.RunContinuationsAsynchronously);
                int minConnDataSize = Marshal.SizeOf<Win32Native.WLAN_CONNECTION_NOTIFICATION_DATA>();

                callback = (ref Win32Native.WLAN_NOTIFICATION_DATA data, IntPtr _) =>
                {
                    if (data.NotificationSource != Win32Native.WLAN_NOTIFICATION_SOURCE_ACM
                        || data.InterfaceGuid != guid
                        || data.pData == IntPtr.Zero
                        || (data.NotificationCode != Win32Native.WLAN_NOTIFICATION_ACM_CONNECTION_COMPLETE
                            && data.NotificationCode != Win32Native.WLAN_NOTIFICATION_ACM_CONNECTION_ATTEMPT_FAIL)
                        || data.dwDataSize < (uint)minConnDataSize)
                    {
                        return;
                    }

                    var connData = Marshal.PtrToStructure<Win32Native.WLAN_CONNECTION_NOTIFICATION_DATA>(data.pData);
                    string eventSsid = string.Empty;
                    if (connData.dot11Ssid.ucSSID != null && connData.dot11Ssid.uSSIDLength > 0)
                    {
                        int ssidLen = (int)Math.Min(connData.dot11Ssid.uSSIDLength, (uint)Math.Min(32, connData.dot11Ssid.ucSSID.Length));
                        eventSsid = Encoding.UTF8.GetString(connData.dot11Ssid.ucSSID, 0, ssidLen);
                    }

                    bool matched = string.Equals(connData.strProfileName?.Trim(), profileName, StringComparison.OrdinalIgnoreCase)
                        || (!string.IsNullOrEmpty(eventSsid) && string.Equals(eventSsid, network.Ssid, StringComparison.OrdinalIgnoreCase));
                    if (!matched) return;

                    if (data.NotificationCode == Win32Native.WLAN_NOTIFICATION_ACM_CONNECTION_COMPLETE)
                    {
                        tcs.TrySetResult((connData.wlanReasonCode == 0, connData.wlanReasonCode));
                    }
                    else
                    {
                        tcs.TrySetResult((false, connData.wlanReasonCode != 0 ? connData.wlanReasonCode : 1u));
                    }
                };

                uint regErr = Win32Native.WlanRegisterNotification(
                    clientHandle,
                    Win32Native.WLAN_NOTIFICATION_SOURCE_ACM,
                    false,
                    callback,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    out _);
                notificationsRegistered = regErr == 0;

                var connParams = new Win32Native.WLAN_CONNECTION_PARAMETERS
                {
                    wlanConnectionMode = 0,
                    strProfile = profileName,
                    pDot11Ssid = IntPtr.Zero,
                    pDesiredBssidList = IntPtr.Zero,
                    dot11BssType = 3,
                    dwFlags = 0,
                };
                uint connectRes = Win32Native.WlanConnect(clientHandle, ref guid, ref connParams, IntPtr.Zero);
                if (connectRes != 0)
                {
                    ShellLogger.Info($"Wi-Fi WlanConnect failed for '{network.Ssid}': err={connectRes}");
                    return new WifiConnectResult(WifiConnectStatus.Failed, connectRes);
                }

                uint reasonCode = 0;
                if (notificationsRegistered)
                {
                    Task delayTask = Task.Delay(TimeSpan.FromSeconds(18), ct);
                    Task finished = await Task.WhenAny(tcs.Task, delayTask).ConfigureAwait(false);
                    if (finished == tcs.Task)
                    {
                        (connected, reasonCode) = await tcs.Task.ConfigureAwait(false);
                    }
                    else
                    {
                        InvalidateNetworkCache();
                        var fallbackNet = GetAvailableWifiNetworks()
                            .FirstOrDefault(c => string.Equals(c.Ssid, network.Ssid, StringComparison.OrdinalIgnoreCase));
                        connected = fallbackNet?.Connected == true;
                    }
                }
                else
                {
                    for (int attempt = 0; attempt < 36 && !ct.IsCancellationRequested; attempt++)
                    {
                        await Task.Delay(500, ct).ConfigureAwait(false);
                        InvalidateNetworkCache();
                        var polled = GetAvailableWifiNetworks()
                            .FirstOrDefault(c => string.Equals(c.Ssid, network.Ssid, StringComparison.OrdinalIgnoreCase));
                        if (polled?.Connected == true)
                        {
                            connected = true;
                            break;
                        }
                    }
                }

                InvalidateNetworkCache();
                if (connected)
                {
                    return new WifiConnectResult(WifiConnectStatus.Connected);
                }

                ShellLogger.Info($"Wi-Fi connect failed for '{network.Ssid}': reason=0x{reasonCode:X}");
                return new WifiConnectResult(
                    network.Secured ? WifiConnectStatus.AuthFailed : WifiConnectStatus.Failed,
                    reasonCode);
            }
            catch (OperationCanceledException)
            {
                InvalidateNetworkCache();
                return new WifiConnectResult(WifiConnectStatus.Failed);
            }
            catch (Exception ex)
            {
                ShellLogger.Error($"Wi-Fi ConnectWifiAndWaitAsync failed for '{network.Ssid}'", ex);
                InvalidateNetworkCache();
                return new WifiConnectResult(WifiConnectStatus.Failed);
            }
            finally
            {
                if (!connected && createdNewProfile && guid != Guid.Empty)
                {
                    DeleteWifiProfile(clientHandle, guid, profileName);
                }

                if (notificationsRegistered)
                {
                    Win32Native.WlanRegisterNotification(
                        clientHandle,
                        Win32Native.WLAN_NOTIFICATION_SOURCE_NONE,
                        false,
                        null,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        out _);
                }

                GC.KeepAlive(callback);
                Win32Native.WlanCloseHandle(clientHandle, IntPtr.Zero);
            }
        }, ct);
    }

    public bool DeleteWifiProfile(string profileName)
    {
        if (string.IsNullOrWhiteSpace(profileName)) return false;
        try
        {
            if (_wlanHandle == IntPtr.Zero && !TryOpenWlanHandle()) return false;
            if (Win32Native.WlanEnumInterfaces(_wlanHandle, IntPtr.Zero, out IntPtr listPtr) != 0 || listPtr == IntPtr.Zero)
                return false;

            try
            {
                var header = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO_LIST>(listPtr);
                if (header.dwNumberOfItems == 0) return false;
                var info = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO>(
                    listPtr + Marshal.SizeOf<Win32Native.WLAN_INTERFACE_INFO_LIST>());
                Guid guid = info.InterfaceGuid;
                return DeleteWifiProfile(_wlanHandle, guid, profileName);
            }
            finally
            {
                Win32Native.WlanFreeMemory(listPtr);
            }
        }
        catch
        {
            return false;
        }
    }

    private static bool DeleteWifiProfile(IntPtr handle, Guid interfaceGuid, string profileName)
    {
        const uint ERROR_NOT_FOUND = 1168;
        uint res = Win32Native.WlanDeleteProfile(handle, ref interfaceGuid, profileName, IntPtr.Zero);
        if (res != 0 && res != ERROR_NOT_FOUND)
        {
            ShellLogger.Error($"WlanDeleteProfile failed for '{profileName}': err={res}");
            return false;
        }
        return res == 0;
    }

    private static uint SetWifiProfile(IntPtr handle, ref Guid guid, string ssid, string profileXml, out uint reasonCode)
    {
        const uint ERROR_ACCESS_DENIED = 5;
        uint setRes = Win32Native.WlanSetProfile(handle, ref guid, 0, profileXml, null, true, IntPtr.Zero, out reasonCode);
        if (setRes == ERROR_ACCESS_DENIED)
        {
            setRes = Win32Native.WlanSetProfile(handle, ref guid, Win32Native.WLAN_PROFILE_USER, profileXml, null, true, IntPtr.Zero, out reasonCode);
        }

        if (setRes != 0)
        {
            ShellLogger.Error($"WlanSetProfile failed for '{ssid}': err={setRes}, reason=0x{reasonCode:X}");
        }
        return setRes;
    }

    private static bool ValidateWifiPassword(WifiNetworkInfo network, string password, out string keyType)
    {
        string encryption = GetWifiEncryptionName(network.CipherAlgorithm, network.AuthAlgorithm);
        bool needsKey = network.Secured && (network.AuthAlgorithm is 2 or 4 or 7 or 9 || encryption == "WEP");
        if (!needsKey)
        {
            keyType = string.Empty;
            return true;
        }

        if (string.IsNullOrEmpty(password))
        {
            keyType = string.Empty;
            return false;
        }

        if (encryption == "WEP")
        {
            keyType = "networkKey";
            return (password.Length is 5 or 13 && IsAsciiPrintable(password))
                || (password.Length is 10 or 26 && IsHexString(password));
        }

        if (password.Length == 64 && IsHexString(password))
        {
            keyType = "networkKey";
            return true;
        }

        if (password.Length is >= 8 and <= 63 && IsAsciiPrintable(password))
        {
            keyType = "passPhrase";
            return true;
        }

        keyType = string.Empty;
        return false;
    }

    private static bool IsAsciiPrintable(string value)
    {
        foreach (char c in value)
        {
            if (c < 0x20 || c > 0x7E) return false;
        }
        return true;
    }

    private static bool IsHexString(string value)
    {
        foreach (char c in value)
        {
            if (!Uri.IsHexDigit(c)) return false;
        }
        return true;
    }

    private static string BuildWifiProfileXml(
        string ssid,
        string profileName,
        string authentication,
        string encryption,
        string keyType,
        string password,
        bool autoConnect)
    {
        string sharedKey = !string.IsNullOrEmpty(keyType)
            ? $"""
               <sharedKey>
                 <keyType>{keyType}</keyType>
                 <protected>false</protected>
                 <keyMaterial>{SecurityElement.Escape(password) ?? string.Empty}</keyMaterial>
               </sharedKey>
               """
            : string.Empty;
        string ssidHex = Convert.ToHexString(Encoding.UTF8.GetBytes(ssid));
        string escapedSsid = SecurityElement.Escape(ssid) ?? string.Empty;
        return $"""
            <?xml version="1.0"?>
            <WLANProfile xmlns="http://www.microsoft.com/networking/WLAN/profile/v1">
              <name>{SecurityElement.Escape(profileName)}</name>
              <SSIDConfig>
                <SSID>
                  <hex>{ssidHex}</hex>
                  <name>{escapedSsid}</name>
                </SSID>
                <nonBroadcast>false</nonBroadcast>
              </SSIDConfig>
              <connectionType>ESS</connectionType>
              <connectionMode>{(autoConnect ? "auto" : "manual")}</connectionMode>
              <MSM>
                <security>
                  <authEncryption>
                    <authentication>{authentication}</authentication>
                    <encryption>{encryption}</encryption>
                    <useOneX>false</useOneX>
                  </authEncryption>
                  {sharedKey}
                </security>
              </MSM>
            </WLANProfile>
            """;
    }

    private bool TryOpenWlanHandle()
    {
        if (Win32Native.WlanOpenHandle(2, IntPtr.Zero, out _, out _wlanHandle) == 0 && _wlanHandle != IntPtr.Zero)
        {
            return true;
        }

        _wlanHandle = IntPtr.Zero;
        return false;
    }

    private static string? GetWifiAuthenticationName(uint algorithm) => algorithm switch
    {
        1 => "open",
        2 => "shared",
        3 => "WPA",
        4 => "WPAPSK",
        6 => "WPA2",
        7 => "WPA2PSK",
        8 => "WPA3ENT192",
        9 => "WPA3SAE",
        10 => "OWE",
        11 => "WPA3ENT",
        _ => null,
    };

    private static string GetWifiEncryptionName(uint cipherAlgorithm, uint authAlgorithm)
    {
        if (cipherAlgorithm == 0) return "none";
        if (cipherAlgorithm is 1 or 5) return "WEP";
        if (authAlgorithm == 1) return "none";
        if (cipherAlgorithm == 2) return "TKIP";
        if (cipherAlgorithm == 9) return "GCMP256";
        return "AES";
    }

    public void DisconnectWifi()
    {
        try
        {
            if (_wlanHandle == IntPtr.Zero) return;
            if (Win32Native.WlanEnumInterfaces(_wlanHandle, IntPtr.Zero, out IntPtr listPtr) != 0 || listPtr == IntPtr.Zero)
                return;

            try
            {
                var header = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO_LIST>(listPtr);
                if (header.dwNumberOfItems == 0) return;
                var info = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO>(
                    listPtr + Marshal.SizeOf<Win32Native.WLAN_INTERFACE_INFO_LIST>());
                Guid guid = info.InterfaceGuid;
                Win32Native.WlanDisconnect(_wlanHandle, ref guid, IntPtr.Zero);
                InvalidateNetworkCache();
            }
            finally
            {
                Win32Native.WlanFreeMemory(listPtr);
            }
        }
        catch
        {
            // Ignore
        }
    }

    private static bool? _wmiBrightnessSupported;
    private static bool? _ddcBrightnessSupported;
    private static int _lastDdcPercent = 100;
    private static DateTime _lastDdcReadUtc = DateTime.MinValue;
    private static int _pendingDdcBrightness = -1;
    private static int _ddcWorkerActive;

    private const string NightLightRegPath =
        @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    private static readonly byte[] NightLightSignature = { 0x43, 0x42, 0x01, 0x00 };

    public static bool TryGetBrightness(out int percent)
    {
        if (_wmiBrightnessSupported != false && TryGetWmiBrightness(out percent))
        {
            _wmiBrightnessSupported = true;
            return true;
        }
        _wmiBrightnessSupported = false;

        return TryGetDdcBrightness(out percent);
    }

    public static void SetBrightness(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        if (_wmiBrightnessSupported != false && TrySetWmiBrightness(clamped))
        {
            _wmiBrightnessSupported = true;
            return;
        }
        _wmiBrightnessSupported = false;

        QueueDdcBrightness(clamped);
    }

    private static bool TryGetWmiBrightness(out int percent)
    {
        percent = 100;
        object? locator = null;
        object? svc = null;
        object? items = null;
        try
        {
            Type? locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType == null) return false;
            locator = Activator.CreateInstance(locatorType);
            if (locator == null) return false;

            svc = ((dynamic)locator).ConnectServer(".", @"root\WMI");
            items = ((dynamic)svc).ExecQuery("SELECT CurrentBrightness FROM WmiMonitorBrightness");
            foreach (dynamic item in (System.Collections.IEnumerable)items)
            {
                try
                {
                    object? val = item.Properties_.Item("CurrentBrightness").Value;
                    if (val != null)
                    {
                        percent = Math.Clamp(Convert.ToInt32(val), 0, 100);
                        return true;
                    }
                }
                finally
                {
                    if (item != null && Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
                }
            }
        }
        catch
        {
            // Desktop monitor without internal WMI brightness control
        }
        finally
        {
            if (items != null && Marshal.IsComObject(items)) Marshal.ReleaseComObject(items);
            if (svc != null && Marshal.IsComObject(svc)) Marshal.ReleaseComObject(svc);
            if (locator != null && Marshal.IsComObject(locator)) Marshal.ReleaseComObject(locator);
        }
        return false;
    }

    private static bool TrySetWmiBrightness(int clamped)
    {
        object? locator = null;
        object? svc = null;
        object? items = null;
        try
        {
            Type? locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType == null) return false;
            locator = Activator.CreateInstance(locatorType);
            if (locator == null) return false;

            svc = ((dynamic)locator).ConnectServer(".", @"root\WMI");
            items = ((dynamic)svc).ExecQuery("SELECT * FROM WmiMonitorBrightnessMethods");
            foreach (dynamic item in (System.Collections.IEnumerable)items)
            {
                dynamic? method = null;
                dynamic? inParams = null;
                try
                {
                    method = item.Methods_.Item("WmiSetBrightness");
                    inParams = method.InParameters.SpawnInstance_();
                    inParams.Properties_.Item("Timeout").Value = 1;
                    inParams.Properties_.Item("Brightness").Value = (byte)clamped;
                    item.ExecMethod_("WmiSetBrightness", inParams);
                    return true;
                }
                finally
                {
                    if (inParams != null && Marshal.IsComObject(inParams)) Marshal.ReleaseComObject(inParams);
                    if (method != null && Marshal.IsComObject(method)) Marshal.ReleaseComObject(method);
                    if (item != null && Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
                }
            }
        }
        catch
        {
            // Ignore
        }
        finally
        {
            if (items != null && Marshal.IsComObject(items)) Marshal.ReleaseComObject(items);
            if (svc != null && Marshal.IsComObject(svc)) Marshal.ReleaseComObject(svc);
            if (locator != null && Marshal.IsComObject(locator)) Marshal.ReleaseComObject(locator);
        }
        return false;
    }

    private static IntPtr ResolveTargetHMonitor()
    {
        var mon = MonitorService.GetTargetMonitor();
        var pt = new Win32Native.POINT
        {
            X = mon.Bounds.Left + mon.Bounds.Width / 2,
            Y = mon.Bounds.Top + mon.Bounds.Height / 2,
        };
        return Win32Native.MonitorFromPoint(pt, Win32Native.MONITOR_DEFAULTTONEAREST);
    }

    private static bool TryGetDdcBrightness(out int percent)
    {
        percent = _lastDdcPercent;
        if (_ddcBrightnessSupported == true && (DateTime.UtcNow - _lastDdcReadUtc).TotalSeconds < 3.0)
        {
            return true;
        }
        if (_ddcBrightnessSupported == false && (DateTime.UtcNow - _lastDdcReadUtc).TotalSeconds < 15.0)
        {
            return false;
        }

        IntPtr hMon = ResolveTargetHMonitor();
        if (hMon == IntPtr.Zero) return false;

        Win32Native.PHYSICAL_MONITOR[]? monitors = null;
        uint count = 0;
        try
        {
            if (!Win32Native.GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out count) || count == 0)
            {
                _ddcBrightnessSupported = false;
                _lastDdcReadUtc = DateTime.UtcNow;
                return false;
            }

            monitors = new Win32Native.PHYSICAL_MONITOR[count];
            if (!Win32Native.GetPhysicalMonitorsFromHMONITOR(hMon, count, monitors))
            {
                _ddcBrightnessSupported = false;
                _lastDdcReadUtc = DateTime.UtcNow;
                return false;
            }

            foreach (var pm in monitors)
            {
                if (pm.hPhysicalMonitor == IntPtr.Zero) continue;
                if (Win32Native.GetMonitorBrightness(pm.hPhysicalMonitor, out uint min, out uint cur, out uint max) && max > min)
                {
                    percent = Math.Clamp((int)Math.Round((cur - min) * 100.0 / (max - min)), 0, 100);
                    _lastDdcPercent = percent;
                    _lastDdcReadUtc = DateTime.UtcNow;
                    _ddcBrightnessSupported = true;
                    return true;
                }
            }

            _ddcBrightnessSupported = false;
            _lastDdcReadUtc = DateTime.UtcNow;
            return false;
        }
        catch
        {
            _ddcBrightnessSupported = false;
            _lastDdcReadUtc = DateTime.UtcNow;
            return false;
        }
        finally
        {
            if (monitors != null && count > 0)
            {
                try { Win32Native.DestroyPhysicalMonitors(count, monitors); } catch { }
            }
        }
    }

    private static void QueueDdcBrightness(int clamped)
    {
        _lastDdcPercent = clamped;
        _lastDdcReadUtc = DateTime.UtcNow;
        Interlocked.Exchange(ref _pendingDdcBrightness, clamped);

        if (Interlocked.CompareExchange(ref _ddcWorkerActive, 1, 0) != 0) return;

        _ = Task.Run(() =>
        {
            try
            {
                while (true)
                {
                    int target = Interlocked.Exchange(ref _pendingDdcBrightness, -1);
                    if (target < 0) break;
                    ApplyDdcBrightnessCore(target);
                }
            }
            finally
            {
                Interlocked.Exchange(ref _ddcWorkerActive, 0);
                if (Volatile.Read(ref _pendingDdcBrightness) >= 0)
                {
                    QueueDdcBrightness(Volatile.Read(ref _pendingDdcBrightness));
                }
            }
        });
    }

    private static void ApplyDdcBrightnessCore(int clamped)
    {
        IntPtr hMon = ResolveTargetHMonitor();
        if (hMon == IntPtr.Zero) return;

        Win32Native.PHYSICAL_MONITOR[]? monitors = null;
        uint count = 0;
        try
        {
            if (!Win32Native.GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out count) || count == 0) return;
            monitors = new Win32Native.PHYSICAL_MONITOR[count];
            if (!Win32Native.GetPhysicalMonitorsFromHMONITOR(hMon, count, monitors)) return;

            foreach (var pm in monitors)
            {
                if (pm.hPhysicalMonitor == IntPtr.Zero) continue;
                if (Win32Native.GetMonitorBrightness(pm.hPhysicalMonitor, out uint min, out _, out uint max) && max > min)
                {
                    uint raw = min + (uint)Math.Round(clamped * (max - min) / 100.0);
                    raw = Math.Clamp(raw, min, max);
                    Win32Native.SetMonitorBrightness(pm.hPhysicalMonitor, raw);
                    _lastDdcPercent = clamped;
                    _lastDdcReadUtc = DateTime.UtcNow;
                    _ddcBrightnessSupported = true;
                    return;
                }
            }
        }
        catch
        {
            // Ignore unsupported monitors silently
        }
        finally
        {
            if (monitors != null && count > 0)
            {
                try { Win32Native.DestroyPhysicalMonitors(count, monitors); } catch { }
            }
        }
    }

    // ─── Windows Night Light (CloudStore bluelightreductionstate) ────────────

    public static bool IsNightLightEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(NightLightRegPath, writable: false);
            if (key?.GetValue("Data") is not byte[] data) return false;
            int innerIdx = FindSecondSignatureIndex(data);
            return innerIdx > 0 && innerIdx + 5 < data.Length
                && data[innerIdx + 4] == 0x10
                && data[innerIdx + 5] == 0x00;
        }
        catch
        {
            return false;
        }
    }

    public static bool ToggleNightLight()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(NightLightRegPath, writable: true);
            byte[] data = key.GetValue("Data") as byte[] ?? new byte[]
            {
                0x43, 0x42, 0x01, 0x00, 0x0A, 0x02, 0x01, 0x00,
                0x2A, 0x06, 0x82, 0xD0, 0xA2, 0xD8, 0x06, 0x2A,
                0x2B, 0x0E, 0x05, 0x43, 0x42, 0x01, 0x00, 0x00,
                0x00, 0x00, 0x00,
            };

            int innerIdx = FindSecondSignatureIndex(data);
            if (innerIdx <= 0) return false;

            bool currentlyOn = innerIdx + 5 < data.Length
                && data[innerIdx + 4] == 0x10
                && data[innerIdx + 5] == 0x00;

            var list = new List<byte>(data);
            bool nextOn = !currentlyOn;
            if (nextOn)
            {
                list[innerIdx - 1] = (byte)Math.Min(255, list[innerIdx - 1] + 2);
                list.Insert(innerIdx + 4, 0x10);
                list.Insert(innerIdx + 5, 0x00);
            }
            else
            {
                if (list[innerIdx - 1] >= 2) list[innerIdx - 1] = (byte)(list[innerIdx - 1] - 2);
                list.RemoveRange(innerIdx + 4, 2);
            }

            // Bump LEB128 Unix timestamp right after 2A 06 (offset 10)
            if (list.Count > 11 && list[8] == 0x2A && list[9] == 0x06)
            {
                ulong oldTs = 0;
                int shift = 0;
                int pos = 10;
                while (pos < list.Count && shift <= 63)
                {
                    byte b = list[pos++];
                    oldTs |= (ulong)(b & 0x7F) << shift;
                    if ((b & 0x80) == 0) break;
                    shift += 7;
                }
                int oldLen = pos - 10;
                ulong nowTs = (ulong)Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                ulong nextTs = Math.Max(oldTs + 1, nowTs);
                var encoded = new List<byte>(8);
                do
                {
                    byte b = (byte)(nextTs & 0x7F);
                    nextTs >>= 7;
                    if (nextTs != 0) b |= 0x80;
                    encoded.Add(b);
                } while (nextTs != 0);

                list.RemoveRange(10, oldLen);
                list.InsertRange(10, encoded);
            }

            key.SetValue("Data", list.ToArray(), RegistryValueKind.Binary);
            return nextOn;
        }
        catch
        {
            return false;
        }
    }

    private static int FindSecondSignatureIndex(byte[] data)
    {
        int found = 0;
        for (int i = 0; i <= data.Length - NightLightSignature.Length; i++)
        {
            if (data[i] == NightLightSignature[0]
                && data[i + 1] == NightLightSignature[1]
                && data[i + 2] == NightLightSignature[2]
                && data[i + 3] == NightLightSignature[3])
            {
                found++;
                if (found == 2) return i;
            }
        }
        return -1;
    }

    public void CycleKeyboardLayout(IntPtr targetHwnd)
    {
        IntPtr hwnd = targetHwnd != IntPtr.Zero ? targetHwnd : Win32Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return;
        // INPUTLANGCHANGE_FORWARD = 0x0002
        Win32Native.PostMessage(hwnd, Win32Native.WM_INPUTLANGCHANGEREQUEST, new IntPtr(0x0002), IntPtr.Zero);
    }

    public bool IsForegroundFullscreen()
    {
        IntPtr fg = Win32Native.GetForegroundWindow();
        var mon = MonitorService.GetTargetMonitor();
        bool fgOnTargetMonitor = fg == IntPtr.Zero
            || string.Equals(MonitorService.GetMonitorForWindow(fg).DeviceName, mon.DeviceName, StringComparison.OrdinalIgnoreCase);

        if (fgOnTargetMonitor && Win32Native.SHQueryUserNotificationState(out var quns) == 0)
        {
            if (quns is Win32Native.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
                or Win32Native.QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE)
            {
                return true;
            }
            if (quns == Win32Native.QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY)
            {
                if (fg != IntPtr.Zero)
                {
                    Win32Native.GetWindowThreadProcessId(fg, out uint busyPid);
                    if (busyPid != 0 && busyPid != _ownPid)
                    {
                        var busyCls = new StringBuilder(64);
                        Win32Native.GetClassName(fg, busyCls, busyCls.Capacity);
                        string bc = busyCls.ToString();
                        if (bc is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"))
                        {
                            return true;
                        }
                    }
                }
            }
        }

        if (fg == IntPtr.Zero) return false;

        var b = mon.Bounds;
        var wa = Screen.FromRectangle(b).WorkingArea;
        bool workAreaReservesEdge = wa.Top > b.Top + 4 || wa.Bottom < b.Bottom - 4;

        if (IsWindowCoveringMonitorFullscreen(fg, b, workAreaReservesEdge))
        {
            return true;
        }

        // Chrome/Edge fullscreen "Press Esc to exit" popup/bubble can briefly hold foreground focus while its owner browser window is fullscreen
        IntPtr owner = Win32Native.GetWindow(fg, 4 /* GW_OWNER */);
        if (owner != IntPtr.Zero && IsWindowCoveringMonitorFullscreen(owner, b, workAreaReservesEdge))
        {
            return true;
        }

        return false;
    }

    private bool IsWindowCoveringMonitorFullscreen(
        IntPtr hwnd,
        System.Drawing.Rectangle b,
        bool workAreaReservesEdge)
    {
        if (hwnd == IntPtr.Zero || !Win32Native.IsWindowVisible(hwnd) || Win32Native.IsIconic(hwnd))
        {
            return false;
        }

        Win32Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == _ownPid) return false;

        var cls = new StringBuilder(128);
        Win32Native.GetClassName(hwnd, cls, cls.Capacity);
        string className = cls.ToString();
        if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow"
            or "MultitaskingViewFrame" or "ForegroundStaging")
        {
            return false;
        }

        Win32Native.RECT rect;
        if (Win32Native.DwmGetWindowAttribute(
                hwnd,
                Win32Native.DWMWA_EXTENDED_FRAME_BOUNDS,
                out rect,
                Marshal.SizeOf<Win32Native.RECT>()) != 0)
        {
            if (!Win32Native.GetWindowRect(hwnd, out rect)) return false;
        }

        bool coversFullMonitor = rect.Left <= b.Left + 2
            && rect.Top <= b.Top + 2
            && rect.Right >= b.Right - 2
            && rect.Bottom >= b.Bottom - 2;
        if (!coversFullMonitor)
        {
            return false;
        }

        if (!workAreaReservesEdge)
        {
            if (Win32Native.IsZoomed(hwnd)) return false;

            long style = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_STYLE).ToInt64();
            bool hasCaption = (style & Win32Native.WS_CAPTION) == Win32Native.WS_CAPTION;
            bool hasThickFrame = (style & Win32Native.WS_THICKFRAME) != 0;
            if (hasCaption && hasThickFrame) return false;
        }

        return true;
    }

    private static (bool HasBattery, int Percent, bool Charging, string RemainingText) ReadBattery()
    {
        var power = SystemInformation.PowerStatus;
        if (power.BatteryChargeStatus == BatteryChargeStatus.NoSystemBattery
            || power.BatteryChargeStatus == BatteryChargeStatus.Unknown)
        {
            return (false, 100, false, Loc.T("system.desktopPower"));
        }

        int pct = Math.Clamp((int)Math.Round(power.BatteryLifePercent * 100f), 0, 100);
        bool charging = power.PowerLineStatus == PowerLineStatus.Online;

        string remaining;
        if (charging)
        {
            remaining = pct >= 99 ? Loc.T("system.fullyCharged") : Loc.T("system.charging");
        }
        else if (power.BatteryLifeRemaining > 0)
        {
            var span = TimeSpan.FromSeconds(power.BatteryLifeRemaining);
            remaining = span.Hours > 0
                ? Loc.T("system.batteryRemainingHM", span.Hours, span.Minutes)
                : Loc.T("system.batteryRemainingM", span.Minutes);
        }
        else
        {
            remaining = Loc.T("system.onBattery");
        }

        return (true, pct, charging, remaining);
    }

    private (bool Connected, string NetworkType, string Ssid, int Strength, int SignalPercent) ReadNetwork()
    {
        // 1. Check active physical wired Ethernet first (Windows prioritizes wired Ethernet over Wi-Fi)
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet
                    or NetworkInterfaceType.GigabitEthernet
                    or NetworkInterfaceType.FastEthernetT
                    or NetworkInterfaceType.FastEthernetFx))
                {
                    continue;
                }

                if (IsVirtualAdapter(nic)) continue;

                var ipProps = nic.GetIPProperties();
                if (ipProps.GatewayAddresses.Count == 0) continue;

                return (true, "ethernet", Loc.T("system.ethernet"), 3, 100);
            }
        }
        catch
        {
            // Ignore adapter query failure
        }

        // 2. Check active Wi-Fi via persistent WlanAPI handle (zero open/close RPC churn)
        if (TryReadWlan(out string ssid, out int signalQuality))
        {
            int quality = Math.Clamp(signalQuality, 0, 100);
            int bars = quality >= 75 ? 3 : quality >= 50 ? 2 : quality >= 25 ? 1 : 0;
            return (true, "wifi", ssid, bars, quality);
        }

        return (false, "none", Loc.T("system.noInternet"), 0, 0);
    }

    private static bool IsVirtualAdapter(NetworkInterface nic)
    {
        string desc = nic.Description ?? string.Empty;
        string name = nic.Name ?? string.Empty;
        return desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("VMware", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("Loopback", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("TAP-", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("TUN", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("ZeroTier", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("Npcap", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("vEthernet", StringComparison.OrdinalIgnoreCase);
    }

    private bool TryReadWlan(out string ssid, out int signalQuality)
    {
        ssid = string.Empty;
        signalQuality = 0;

        try
        {
            lock (_wlanLock)
            {
                if (_wlanHandle == IntPtr.Zero)
                {
                    if (Win32Native.WlanOpenHandle(2, IntPtr.Zero, out _, out _wlanHandle) != 0 || _wlanHandle == IntPtr.Zero)
                    {
                        _wlanHandle = IntPtr.Zero;
                        return false;
                    }
                }

                if (Win32Native.WlanEnumInterfaces(_wlanHandle, IntPtr.Zero, out IntPtr listPtr) != 0 || listPtr == IntPtr.Zero)
                {
                    // Service may have restarted; reset cached handle for next poll
                    Win32Native.WlanCloseHandle(_wlanHandle, IntPtr.Zero);
                    _wlanHandle = IntPtr.Zero;
                    return false;
                }

                try
                {
                    var header = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO_LIST>(listPtr);
                    int infoSize = Marshal.SizeOf<Win32Native.WLAN_INTERFACE_INFO>();
                    IntPtr itemBase = listPtr + Marshal.SizeOf<Win32Native.WLAN_INTERFACE_INFO_LIST>();

                    for (uint i = 0; i < header.dwNumberOfItems; i++)
                    {
                        IntPtr itemPtr = itemBase + (int)(i * infoSize);
                        var info = Marshal.PtrToStructure<Win32Native.WLAN_INTERFACE_INFO>(itemPtr);
                        if (info.isState != 1) continue; // wlan_interface_state_connected == 1

                        Guid guid = info.InterfaceGuid;
                        if (Win32Native.WlanQueryInterface(
                            _wlanHandle,
                            ref guid,
                            Win32Native.WLAN_INTF_OPCODE_CURRENT_CONNECTION,
                            IntPtr.Zero,
                            out _,
                            out IntPtr connPtr,
                            out _) == 0 && connPtr != IntPtr.Zero)
                        {
                            try
                            {
                                var conn = Marshal.PtrToStructure<Win32Native.WLAN_CONNECTION_ATTRIBUTES>(connPtr);
                                int ssidLen = (int)Math.Min(conn.wlanAssociationAttributes.dot11Ssid.uSSIDLength, 32);
                                ssid = ssidLen > 0
                                    ? Encoding.UTF8.GetString(conn.wlanAssociationAttributes.dot11Ssid.ucSSID, 0, ssidLen)
                                    : conn.strProfileName;
                                signalQuality = (int)conn.wlanAssociationAttributes.wlanSignalQuality;
                                return !string.IsNullOrWhiteSpace(ssid);
                            }
                            finally
                            {
                                Win32Native.WlanFreeMemory(connPtr);
                            }
                        }
                    }
                }
                finally
                {
                    Win32Native.WlanFreeMemory(listPtr);
                }
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    private static string ReadKeyboardLayout(IntPtr activeExternalHwnd)
    {
        try
        {
            uint threadId = activeExternalHwnd != IntPtr.Zero
                ? Win32Native.GetWindowThreadProcessId(activeExternalHwnd, out _)
                : 0;

            IntPtr hkl = Win32Native.GetKeyboardLayout(threadId);
            if (hkl == IntPtr.Zero) hkl = Win32Native.GetKeyboardLayout(0);

            int langId = (int)(hkl.ToInt64() & 0xFFFF);
            var culture = new CultureInfo(langId);
            return culture.TwoLetterISOLanguageName.ToUpperInvariant();
        }
        catch
        {
            string code = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return string.IsNullOrWhiteSpace(code) ? "EN" : code.ToUpperInvariant();
        }
    }

    public void Dispose()
    {
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        lock (_wlanLock)
        {
            if (_wlanHandle != IntPtr.Zero)
            {
                Win32Native.WlanCloseHandle(_wlanHandle, IntPtr.Zero);
                _wlanHandle = IntPtr.Zero;
            }
        }
        _audio.Dispose();
    }
}
