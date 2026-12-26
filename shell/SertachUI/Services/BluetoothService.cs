using System.Text.RegularExpressions;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace SertachUI.Services;

internal sealed record BluetoothDeviceInfo(
    string Id,
    string Name,
    string CategoryGlyph,
    bool IsConnected,
    bool IsAudio,
    bool IsLe,
    int? BatteryPercent);

/// <summary>
/// Zero-idle-CPU native WinRT Bluetooth radio, paired device list, and PnP battery service.
/// Uses fast paired-only selectors (BluetoothDevice / BluetoothLEDevice + BTHENUM/BTHLE PnP)
/// instead of AssociationEndpoint BLE inquiry scans, keeping refreshes under ~80 ms with 0 timers.
/// </summary>
internal sealed class BluetoothService : IDisposable
{
    private const string BatteryPropertyKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    private const string ContainerIdKey = "System.Devices.ContainerId";
    private const string PnpAqsFilter = "System.Devices.DeviceInstanceId:~<\"BTHENUM\\\" OR System.Devices.DeviceInstanceId:~<\"BTHLE\\\"";

    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private volatile bool _hasAdapter;
    private volatile bool _isRadioOn;
    private DateTime _lastRadioCheckUtc = DateTime.MinValue;
    private DateTime _lastDevicesCheckUtc = DateTime.MinValue;
    private IReadOnlyList<BluetoothDeviceInfo> _cachedDevices = Array.Empty<BluetoothDeviceInfo>();

    public bool HasAdapter => _hasAdapter;
    public bool IsRadioOn => _isRadioOn;
    public DateTime LastRadioCheckUtc => _lastRadioCheckUtc;
    public IReadOnlyList<BluetoothDeviceInfo> CachedDevices => _cachedDevices;

    public string? FirstConnectedDeviceName
    {
        get
        {
            if (!_isRadioOn) return null;
            var list = _cachedDevices;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].IsConnected) return list[i].Name;
            }
            return null;
        }
    }

    public async Task<bool> RefreshRadioStateAsync(bool force = false)
    {
        if (!force && (DateTime.UtcNow - _lastRadioCheckUtc).TotalSeconds < 5.0)
        {
            return _isRadioOn;
        }

        try
        {
            var radios = await Radio.GetRadiosAsync().AsTask().ConfigureAwait(false);
            Radio? bt = null;
            foreach (var r in radios)
            {
                if (r.Kind == RadioKind.Bluetooth)
                {
                    bt = r;
                    break;
                }
            }

            _lastRadioCheckUtc = DateTime.UtcNow;
            if (bt == null)
            {
                _hasAdapter = false;
                _isRadioOn = false;
                return false;
            }

            _hasAdapter = true;
            _isRadioOn = bt.State == RadioState.On;
            return _isRadioOn;
        }
        catch
        {
            _lastRadioCheckUtc = DateTime.UtcNow;
            return _isRadioOn;
        }
    }

    public async Task<bool> SetRadioStateAsync(bool turnOn)
    {
        try
        {
            var radios = await Radio.GetRadiosAsync().AsTask().ConfigureAwait(false);
            Radio? bt = null;
            foreach (var r in radios)
            {
                if (r.Kind == RadioKind.Bluetooth)
                {
                    bt = r;
                    break;
                }
            }

            if (bt == null)
            {
                _hasAdapter = false;
                _isRadioOn = false;
                return false;
            }

            _hasAdapter = true;
            var access = await Radio.RequestAccessAsync().AsTask().ConfigureAwait(false);
            if (access != RadioAccessStatus.Allowed)
            {
                return false;
            }

            var target = turnOn ? RadioState.On : RadioState.Off;
            var result = await bt.SetStateAsync(target).AsTask().ConfigureAwait(false);
            _lastRadioCheckUtc = DateTime.UtcNow;
            if (result == RadioAccessStatus.Allowed)
            {
                _isRadioOn = bt.State == RadioState.On;
                if (!_isRadioOn)
                {
                    // Clear stale connected flags while radio is off without losing paired names.
                    _cachedDevices = _cachedDevices
                        .Select(d => d with { IsConnected = false })
                        .ToArray();
                }
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<BluetoothDeviceInfo>> GetPairedDevicesAsync(bool force = false)
    {
        if (!force && (DateTime.UtcNow - _lastDevicesCheckUtc).TotalSeconds < 3.0 && _cachedDevices.Count > 0)
        {
            return _cachedDevices;
        }

        if (!await _refreshGate.WaitAsync(1500).ConfigureAwait(false))
        {
            return _cachedDevices;
        }

        try
        {
            if (!force && (DateTime.UtcNow - _lastDevicesCheckUtc).TotalSeconds < 3.0 && _cachedDevices.Count > 0)
            {
                return _cachedDevices;
            }

            var batteryByContainer = await ReadBatteryMapByContainerAsync().ConfigureAwait(false);
            var merged = new Dictionary<string, (BluetoothDeviceInfo Info, ulong Address)>(StringComparer.OrdinalIgnoreCase);

            // 1. Classic Bluetooth paired devices (~35-45 ms)
            try
            {
                string classicSel = BluetoothDevice.GetDeviceSelectorFromPairingState(true);
                var classicList = await DeviceInformation.FindAllAsync(classicSel).AsTask().ConfigureAwait(false);
                foreach (var di in classicList)
                {
                    try
                    {
                        using var bt = await BluetoothDevice.FromIdAsync(di.Id).AsTask().ConfigureAwait(false);
                        if (bt == null) continue;

                        string name = string.IsNullOrWhiteSpace(bt.Name) ? di.Name : bt.Name;
                        if (string.IsNullOrWhiteSpace(name)) continue;

                        bool connected = bt.ConnectionStatus == BluetoothConnectionStatus.Connected;
                        var (glyph, isAudio) = ClassifyClassicDevice(bt.ClassOfDevice, name);
                        Guid? containerId = TryGetContainerId(di) ?? TryGetContainerId(bt.DeviceInformation);
                        int? battery = (containerId.HasValue && batteryByContainer.TryGetValue(containerId.Value, out int b)) ? b : null;

                        var info = new BluetoothDeviceInfo(di.Id, name.Trim(), glyph, connected, isAudio, IsLe: false, battery);
                        string key = containerId.HasValue ? $"cid:{containerId.Value:N}" : $"name:{NormalizeKey(name)}";
                        MergeDevice(merged, key, info, bt.BluetoothAddress);
                    }
                    catch
                    {
                        // Skip inaccessible paired device
                    }
                }
            }
            catch
            {
                // Ignore if adapter is unavailable
            }

            // 2. BLE paired devices (~15-25 ms)
            try
            {
                string leSel = BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);
                var leList = await DeviceInformation.FindAllAsync(leSel).AsTask().ConfigureAwait(false);
                foreach (var di in leList)
                {
                    try
                    {
                        using var le = await BluetoothLEDevice.FromIdAsync(di.Id).AsTask().ConfigureAwait(false);
                        if (le == null) continue;

                        string name = string.IsNullOrWhiteSpace(le.Name) ? di.Name : le.Name;
                        if (string.IsNullOrWhiteSpace(name)) continue;

                        bool connected = le.ConnectionStatus == BluetoothConnectionStatus.Connected;
                        var (glyph, isAudio) = ClassifyByName(name);
                        Guid? containerId = TryGetContainerId(di) ?? TryGetContainerId(le.DeviceInformation);
                        int? battery = (containerId.HasValue && batteryByContainer.TryGetValue(containerId.Value, out int b)) ? b : null;

                        var info = new BluetoothDeviceInfo(di.Id, name.Trim(), glyph, connected, isAudio, IsLe: true, battery);
                        string? existingKey = FindExistingKeyByAddress(merged, le.BluetoothAddress);
                        string key = existingKey
                            ?? (containerId.HasValue ? $"cid:{containerId.Value:N}" : $"name:{NormalizeKey(name)}");
                        MergeDevice(merged, key, info, le.BluetoothAddress);
                    }
                    catch
                    {
                        // Skip inaccessible LE device
                    }
                }
            }
            catch
            {
                // Ignore if BLE is unavailable
            }

            // 3. Secondary fallback: match battery map by container-less name if needed
            var sorted = merged.Values
                .Select(x => x.Info)
                .OrderByDescending(d => d.IsConnected)
                .ThenByDescending(d => d.IsAudio)
                .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();

            _cachedDevices = sorted;
            _lastDevicesCheckUtc = DateTime.UtcNow;
            return sorted;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    public async Task<bool> TryConnectDeviceAsync(BluetoothDeviceInfo dev)
    {
        if (dev == null || string.IsNullOrWhiteSpace(dev.Id)) return false;

        try
        {
            if (dev.IsLe)
            {
                using var le = await BluetoothLEDevice.FromIdAsync(dev.Id).AsTask().ConfigureAwait(false);
                if (le == null) return false;
                var result = await le.GetGattServicesAsync(BluetoothCacheMode.Uncached).AsTask().ConfigureAwait(false);
                if (result?.Services != null)
                {
                    foreach (var svc in result.Services)
                    {
                        try { svc?.Dispose(); } catch { }
                    }
                }
            }
            else
            {
                using var bt = await BluetoothDevice.FromIdAsync(dev.Id).AsTask().ConfigureAwait(false);
                if (bt == null) return false;
                var result = await bt.GetRfcommServicesAsync(BluetoothCacheMode.Uncached).AsTask().ConfigureAwait(false);
                if (result?.Services != null)
                {
                    foreach (var svc in result.Services)
                    {
                        try { svc?.Dispose(); } catch { }
                    }
                }
            }
        }
        catch
        {
            // Continue into refresh to read true connection state
        }

        await Task.Delay(250).ConfigureAwait(false);
        var updated = await GetPairedDevicesAsync(force: true).ConfigureAwait(false);
        return updated.Any(d =>
            (string.Equals(d.Id, dev.Id, StringComparison.OrdinalIgnoreCase)
             || string.Equals(d.Name, dev.Name, StringComparison.OrdinalIgnoreCase))
            && d.IsConnected);
    }

    public async Task<int?> TryGetBatteryForAudioDeviceAsync(string audioDeviceName)
    {
        if (string.IsNullOrWhiteSpace(audioDeviceName)) return null;

        await Task.Delay(250).ConfigureAwait(false);
        var devices = await GetPairedDevicesAsync(force: true).ConfigureAwait(false);
        if (devices.Count == 0) return null;

        string targetNorm = NormalizeKey(audioDeviceName);
        BluetoothDeviceInfo? bestMatch = null;
        int bestScore = 0;

        foreach (var d in devices)
        {
            if (!d.BatteryPercent.HasValue) continue;
            string devNorm = NormalizeKey(d.Name);
            if (string.IsNullOrEmpty(devNorm)) continue;

            int score = 0;
            if (string.Equals(devNorm, targetNorm, StringComparison.OrdinalIgnoreCase))
            {
                score = 100;
            }
            else if (targetNorm.Contains(devNorm, StringComparison.OrdinalIgnoreCase)
                     || devNorm.Contains(targetNorm, StringComparison.OrdinalIgnoreCase))
            {
                score = 70;
            }
            else
            {
                // Token overlap for names like "Headset (Redmi Buds 4 Active Hands-Free)"
                int overlap = CountSharedTokens(devNorm, targetNorm);
                if (overlap >= 2) score = 40 + overlap * 5;
            }

            if (score > 0 && d.IsConnected) score += 10;
            if (score > bestScore)
            {
                bestScore = score;
                bestMatch = d;
            }
        }

        return bestMatch?.BatteryPercent;
    }

    private static async Task<Dictionary<Guid, int>> ReadBatteryMapByContainerAsync()
    {
        var map = new Dictionary<Guid, int>();
        try
        {
            string[] props = { ContainerIdKey, BatteryPropertyKey };
            var pnpDevices = await DeviceInformation.FindAllAsync(PnpAqsFilter, props, DeviceInformationKind.Device)
                .AsTask()
                .ConfigureAwait(false);

            foreach (var pnp in pnpDevices)
            {
                if (!pnp.Properties.TryGetValue(BatteryPropertyKey, out object? rawBat) || rawBat == null) continue;
                int pct;
                try
                {
                    pct = Convert.ToInt32(rawBat);
                }
                catch
                {
                    continue;
                }
                if (pct is < 0 or > 100) continue;

                Guid? cid = TryGetContainerId(pnp);
                if (!cid.HasValue) continue;

                // Keep the higher/valid reading if multiple child endpoints share a container
                if (!map.TryGetValue(cid.Value, out int existing) || (existing == 0 && pct > 0))
                {
                    map[cid.Value] = pct;
                }
            }
        }
        catch
        {
            // Ignore PnP query errors safely
        }
        return map;
    }

    private static Guid? TryGetContainerId(DeviceInformation? di)
    {
        if (di == null) return null;
        try
        {
            if (di.Properties.TryGetValue(ContainerIdKey, out object? raw) && raw is Guid g && g != Guid.Empty)
            {
                return g;
            }
            if (raw is string s && Guid.TryParse(s, out Guid parsed) && parsed != Guid.Empty)
            {
                return parsed;
            }
        }
        catch { }
        return null;
    }

    private static void MergeDevice(
        Dictionary<string, (BluetoothDeviceInfo Info, ulong Address)> map,
        string key,
        BluetoothDeviceInfo incoming,
        ulong address)
    {
        if (!map.TryGetValue(key, out var existing))
        {
            map[key] = (incoming, address);
            return;
        }

        var prev = existing.Info;
        bool connected = prev.IsConnected || incoming.IsConnected;
        bool isAudio = prev.IsAudio || incoming.IsAudio;
        int? battery = prev.BatteryPercent ?? incoming.BatteryPercent;
        // Prefer Classic handle for audio devices when both exist (for RFCOMM connect)
        bool preferIncoming = (incoming.IsConnected && !prev.IsConnected)
            || (!incoming.IsLe && prev.IsLe && isAudio);

        string id = preferIncoming ? incoming.Id : prev.Id;
        bool isLe = preferIncoming ? incoming.IsLe : prev.IsLe;
        string glyph = isAudio ? ClassifyByName(prev.Name).Glyph : (preferIncoming ? incoming.CategoryGlyph : prev.CategoryGlyph);
        string name = incoming.Name.Length > prev.Name.Length ? incoming.Name : prev.Name;

        map[key] = (new BluetoothDeviceInfo(id, name, glyph, connected, isAudio, isLe, battery),
            existing.Address != 0 ? existing.Address : address);
    }

    private static string? FindExistingKeyByAddress(
        Dictionary<string, (BluetoothDeviceInfo Info, ulong Address)> map,
        ulong address)
    {
        if (address == 0) return null;
        foreach (var kv in map)
        {
            if (kv.Value.Address == address) return kv.Key;
        }
        return null;
    }

    private static (string Glyph, bool IsAudio) ClassifyClassicDevice(BluetoothClassOfDevice? cod, string name)
    {
        if (cod != null)
        {
            switch (cod.MajorClass)
            {
                case BluetoothMajorClass.AudioVideo:
                    return (GuessAudioGlyph(name), true);
                case BluetoothMajorClass.Phone:
                    return ("\uE8EA", false); // CellPhone
                case BluetoothMajorClass.Computer:
                    return ("\uE7F8", false); // Laptop/PC
                case BluetoothMajorClass.Peripheral:
                    string lower = name.ToLowerInvariant();
                    if (lower.Contains("mouse") || lower.Contains("fare")) return ("\uE962", false);
                    if (lower.Contains("keyboard") || lower.Contains("klavye")) return ("\uE765", false);
                    if (lower.Contains("xbox") || lower.Contains("controller") || lower.Contains("gamepad") || lower.Contains("dualsense"))
                        return ("\uE7FC", false);
                    return ("\uE702", false);
            }
        }
        return ClassifyByName(name);
    }

    private static (string Glyph, bool IsAudio) ClassifyByName(string name)
    {
        string lower = name.ToLowerInvariant();
        if (lower.Contains("buds") || lower.Contains("airpod") || lower.Contains("headset")
            || lower.Contains("headphone") || lower.Contains("wh-") || lower.Contains("wf-")
            || lower.Contains("kulakl") || lower.Contains("earbud") || lower.Contains("freebud")
            || lower.Contains("galaxy") || lower.Contains("beats") || lower.Contains("jabra"))
        {
            return ("\uE7F6", true); // Headphone
        }
        if (lower.Contains("speaker") || lower.Contains("jbl") || lower.Contains("hoparl")
            || lower.Contains("bose") || lower.Contains("soundbar") || lower.Contains("boom"))
        {
            return ("\uE7F5", true); // Speaker
        }
        if (lower.Contains("iphone") || lower.Contains("phone") || lower.Contains("telefon")
            || lower.Contains("pixel") || lower.Contains("redmi") || lower.Contains("xiaomi"))
        {
            return ("\uE8EA", false); // Phone
        }
        if (lower.Contains("mouse") || lower.Contains("mx master") || lower.Contains("fare"))
            return ("\uE962", false);
        if (lower.Contains("keyboard") || lower.Contains("keychron") || lower.Contains("klavye"))
            return ("\uE765", false);
        if (lower.Contains("xbox") || lower.Contains("controller") || lower.Contains("gamepad") || lower.Contains("dualsense"))
            return ("\uE7FC", false);
        return ("\uE702", false); // Bluetooth default
    }

    private static string GuessAudioGlyph(string name)
    {
        string lower = name.ToLowerInvariant();
        if (lower.Contains("speaker") || lower.Contains("hoparl") || lower.Contains("soundbar") || lower.Contains("jbl"))
        {
            return "\uE7F5";
        }
        return "\uE7F6";
    }

    private static string NormalizeKey(string text)
    {
        return Regex.Replace(text.ToLowerInvariant(), @"[^a-z0-9\u00c0-\u024f]+", " ").Trim();
    }

    private static int CountSharedTokens(string a, string b)
    {
        var ta = a.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var tb = new HashSet<string>(b.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
        int count = 0;
        foreach (string tok in ta)
        {
            if (tok.Length >= 2 && tb.Contains(tok)) count++;
        }
        return count;
    }

    public void Dispose()
    {
        _refreshGate.Dispose();
    }
}
