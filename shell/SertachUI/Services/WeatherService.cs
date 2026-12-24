using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;

namespace SertachUI.Services;

public sealed class DailyWeatherItem
{
    public string DateIso { get; set; } = string.Empty;
    public int Code { get; set; } = 1;
    public double HighC { get; set; } = 20;
    public double LowC { get; set; } = 12;
}

public sealed class WeatherSnapshot
{
    public string City { get; set; } = "—";
    public double TempC { get; set; } = 18;
    public double HighC { get; set; } = 21;
    public double LowC { get; set; } = 13;
    public int Humidity { get; set; } = 58;
    public int WindKmh { get; set; } = 11;
    public int Code { get; set; } = 1;
    public bool IsDay { get; set; } = true;
    public string? SunriseIso { get; set; }
    public string? SunsetIso { get; set; }
    public List<DailyWeatherItem> Daily { get; set; } = new();
    public long FetchedAtUnixMs { get; set; }
}

/// <summary>
/// Event-driven auto-location weather service porting weatherStore.ts 1:1.
/// Runs its 30-minute refresh timer ONLY while at least one weather/sun-moon widget is active.
/// </summary>
internal sealed class WeatherService : IDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _retryTimer;
    private readonly string _cachePath;
    private bool _active;
    private bool _inFlight;
    private bool _disposed;

    public WeatherSnapshot Current { get; private set; }
    public event Action<WeatherSnapshot>? WeatherChanged;

    public WeatherService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "sertachUI");
        Directory.CreateDirectory(dir);
        _cachePath = Path.Combine(dir, "weather-cache.json");
        Current = LoadCache();

        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMinutes(30),
        };
        _refreshTimer.Tick += (_, _) => _ = EnsureFreshAsync(force: true);

        _retryTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromSeconds(60),
        };
        _retryTimer.Tick += (_, _) =>
        {
            _retryTimer.Stop();
            if (_active && !_disposed) _ = EnsureFreshAsync(force: false);
        };
    }

    public void SetActive(bool active)
    {
        if (_disposed) return;
        _active = active;
        if (active)
        {
            if (!_refreshTimer.IsEnabled) _refreshTimer.Start();
            _ = EnsureFreshAsync(force: false);
        }
        else
        {
            _refreshTimer.Stop();
            _retryTimer.Stop();
        }
    }

    public async Task EnsureFreshAsync(bool force = false)
    {
        if (_disposed || _inFlight) return;
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!force && Current.FetchedAtUnixMs > 0 && (nowMs - Current.FetchedAtUnixMs) < 25 * 60 * 1000)
        {
            return;
        }

        _inFlight = true;
        try
        {
            var geo = await DetectGeoLocationAsync().ConfigureAwait(false);
            if (geo == null)
            {
                ScheduleRetry();
                return;
            }

            string latStr = geo.Value.Lat.ToString(CultureInfo.InvariantCulture);
            string lonStr = geo.Value.Lon.ToString(CultureInfo.InvariantCulture);
            string url =
                $"https://api.open-meteo.com/v1/forecast?latitude={latStr}&longitude={lonStr}&current=temperature_2m,relative_humidity_2m,weather_code,wind_speed_10m,is_day&daily=weather_code,temperature_2m_max,temperature_2m_min,sunrise,sunset&forecast_days=5&timezone=auto";

            using var resp = await Http.GetAsync(url).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                ScheduleRetry();
                return;
            }

            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (!root.TryGetProperty("current", out var cur))
            {
                ScheduleRetry();
                return;
            }

            var daily = new List<DailyWeatherItem>();
            string? sunriseIso = null;
            string? sunsetIso = null;

            if (root.TryGetProperty("daily", out var dailyEl))
            {
                var times = dailyEl.TryGetProperty("time", out var tEl) ? tEl : default;
                var codes = dailyEl.TryGetProperty("weather_code", out var cEl) ? cEl : default;
                var highs = dailyEl.TryGetProperty("temperature_2m_max", out var hiEl) ? hiEl : default;
                var lows = dailyEl.TryGetProperty("temperature_2m_min", out var loEl) ? loEl : default;

                if (times.ValueKind == JsonValueKind.Array)
                {
                    int len = Math.Min(5, times.GetArrayLength());
                    for (int i = 0; i < len; i++)
                    {
                        daily.Add(new DailyWeatherItem
                        {
                            DateIso = times[i].GetString() ?? string.Empty,
                            Code = codes.ValueKind == JsonValueKind.Array && i < codes.GetArrayLength() ? codes[i].GetInt32() : 1,
                            HighC = highs.ValueKind == JsonValueKind.Array && i < highs.GetArrayLength() ? highs[i].GetDouble() : 20,
                            LowC = lows.ValueKind == JsonValueKind.Array && i < lows.GetArrayLength() ? lows[i].GetDouble() : 12,
                        });
                    }
                }

                if (dailyEl.TryGetProperty("sunrise", out var srEl) && srEl.ValueKind == JsonValueKind.Array && srEl.GetArrayLength() > 0)
                {
                    sunriseIso = srEl[0].GetString();
                }
                if (dailyEl.TryGetProperty("sunset", out var ssEl) && ssEl.ValueKind == JsonValueKind.Array && ssEl.GetArrayLength() > 0)
                {
                    sunsetIso = ssEl[0].GetString();
                }
            }

            var snap = new WeatherSnapshot
            {
                City = string.IsNullOrWhiteSpace(geo.Value.City) ? "—" : geo.Value.City,
                TempC = GetDouble(cur, "temperature_2m", 18),
                HighC = daily.Count > 0 ? daily[0].HighC : 21,
                LowC = daily.Count > 0 ? daily[0].LowC : 13,
                Humidity = (int)Math.Round(GetDouble(cur, "relative_humidity_2m", 58)),
                WindKmh = (int)Math.Round(GetDouble(cur, "wind_speed_10m", 10)),
                Code = GetInt(cur, "weather_code", 1),
                IsDay = GetInt(cur, "is_day", 1) == 1,
                SunriseIso = sunriseIso,
                SunsetIso = sunsetIso,
                Daily = daily,
                FetchedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };

            SaveCache(snap);
            if (_disposed) return;

            _ = _dispatcher.BeginInvoke(() =>
            {
                if (_disposed) return;
                _retryTimer.Stop();
                Current = snap;
                WeatherChanged?.Invoke(snap);
            });
        }
        catch
        {
            ScheduleRetry();
        }
        finally
        {
            _inFlight = false;
        }
    }

    private void ScheduleRetry()
    {
        if (_disposed || !_active) return;
        _ = _dispatcher.BeginInvoke(() =>
        {
            if (!_disposed && _active && !_retryTimer.IsEnabled) _retryTimer.Start();
        });
    }

    private static async Task<(string City, double Lat, double Lon)?> DetectGeoLocationAsync()
    {
        // 1. GeoJS
        try
        {
            using var resp = await Http.GetAsync("https://get.geojs.io/v1/ip/geo.json").ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                var r = doc.RootElement;
                string city = r.TryGetProperty("city", out var c) ? (c.GetString() ?? "—") : "—";
                if (r.TryGetProperty("latitude", out var latEl) && r.TryGetProperty("longitude", out var lonEl)
                    && double.TryParse(latEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)
                    && double.TryParse(lonEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double lon)
                    && IsValidCoord(lat, lon))
                {
                    return (city, lat, lon);
                }
            }
        }
        catch { }

        // 2. ipwho.is
        try
        {
            using var resp = await Http.GetAsync("https://ipwho.is/").ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                var r = doc.RootElement;
                bool ok = !r.TryGetProperty("success", out var s) || s.ValueKind != JsonValueKind.False;
                if (ok && r.TryGetProperty("latitude", out var latEl) && r.TryGetProperty("longitude", out var lonEl)
                    && latEl.ValueKind == JsonValueKind.Number && lonEl.ValueKind == JsonValueKind.Number)
                {
                    double lat = latEl.GetDouble();
                    double lon = lonEl.GetDouble();
                    if (IsValidCoord(lat, lon))
                    {
                        string city = r.TryGetProperty("city", out var c) ? (c.GetString() ?? "—") : "—";
                        return (city, lat, lon);
                    }
                }
            }
        }
        catch { }

        // 3. ipapi.co
        try
        {
            using var resp = await Http.GetAsync("https://ipapi.co/json/").ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                var r = doc.RootElement;
                if (r.TryGetProperty("latitude", out var latEl) && r.TryGetProperty("longitude", out var lonEl)
                    && latEl.ValueKind == JsonValueKind.Number && lonEl.ValueKind == JsonValueKind.Number)
                {
                    double lat = latEl.GetDouble();
                    double lon = lonEl.GetDouble();
                    if (IsValidCoord(lat, lon))
                    {
                        string city = r.TryGetProperty("city", out var c) ? (c.GetString() ?? "—") : "—";
                        return (city, lat, lon);
                    }
                }
            }
        }
        catch { }

        return null;
    }

    private static bool IsValidCoord(double lat, double lon) =>
        double.IsFinite(lat) && lat >= -90 && lat <= 90 && double.IsFinite(lon) && lon >= -180 && lon <= 180;

    private static double GetDouble(JsonElement el, string prop, double fallback) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;

    private static int GetInt(JsonElement el, string prop, int fallback) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : fallback;

    private WeatherSnapshot LoadCache()
    {
        try
        {
            if (File.Exists(_cachePath))
            {
                var parsed = JsonSerializer.Deserialize<WeatherSnapshot>(File.ReadAllText(_cachePath, Encoding.UTF8), JsonOpts);
                if (parsed != null)
                {
                    parsed.Daily ??= new();
                    return parsed;
                }
            }
        }
        catch { }
        return new WeatherSnapshot();
    }

    private void SaveCache(WeatherSnapshot snap)
    {
        try
        {
            string tmp = _cachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snap, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, _cachePath, overwrite: true);
        }
        catch { }
    }

    public static int ToUnitTemp(double celsius, string? unit) =>
        string.Equals(unit, "f", StringComparison.OrdinalIgnoreCase)
            ? (int)Math.Round((celsius * 9.0) / 5.0 + 32.0)
            : (int)Math.Round(celsius);

    public static string DescribeWeatherCode(int code)
    {
        if (code == 0) return Loc.T("widgets.weatherClear");
        if (code <= 2) return Loc.T("widgets.weatherPartlyCloudy");
        if (code == 3) return Loc.T("widgets.weatherCloudy");
        if (code is 45 or 48) return Loc.T("widgets.weatherFog");
        if (code is >= 51 and <= 67) return Loc.T("widgets.weatherRain");
        if (code is >= 71 and <= 77) return Loc.T("widgets.weatherSnow");
        if (code is >= 80 and <= 82) return Loc.T("widgets.weatherShowers");
        if (code >= 95) return Loc.T("widgets.weatherStorm");
        return Loc.T("widgets.weatherPartlyCloudy");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _refreshTimer.Stop();
        _retryTimer.Stop();
    }
}
