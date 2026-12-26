using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;

namespace SertachUI.Services;

public sealed class CurrencyTickerSeries
{
    public double Rate { get; set; } = 1.0;
    public double DeltaPct { get; set; }
    public double[] History { get; set; } = { 1.0, 1.0 };
}

public sealed class CurrencyRatesCache
{
    public string Target { get; set; } = "TRY";
    public Dictionary<string, CurrencyTickerSeries> Series { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public long FetchedAtUnixMs { get; set; }
}

/// <summary>
/// On-demand currency exchange rates service using Frankfurter ECB historical series
/// with open.er-api.com fallback. Zero polling timers (0% idle CPU).
/// </summary>
internal sealed class CurrencyService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };
    private static readonly string[] AllCodes = { "USD", "EUR", "GBP", "TRY" };

    private readonly Dispatcher _dispatcher;
    private readonly string _cachePath;
    private bool _inFlight;

    public CurrencyRatesCache Current { get; private set; }
    public event Action<CurrencyRatesCache>? RatesChanged;

    public CurrencyService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "sertachUI");
        Directory.CreateDirectory(dir);
        _cachePath = Path.Combine(dir, "currency-cache.json");
        Current = LoadCache();
    }

    public CurrencyTickerSeries GetSeries(string code)
    {
        if (Current.Series.TryGetValue(code, out var s)) return s;
        return new CurrencyTickerSeries();
    }

    public async Task EnsureFreshAsync(string targetCurrency)
    {
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        bool stale = (nowMs - Current.FetchedAtUnixMs) > 6L * 3600 * 1000
            || !string.Equals(Current.Target, targetCurrency, StringComparison.OrdinalIgnoreCase);
        if (stale)
        {
            await FetchRatesAsync(targetCurrency).ConfigureAwait(false);
        }
    }

    public Task ForceRefreshAsync(string targetCurrency) => FetchRatesAsync(targetCurrency);

    private string? _pendingTarget;

    private async Task FetchRatesAsync(string targetCurrency)
    {
        if (_inFlight)
        {
            _pendingTarget = targetCurrency;
            return;
        }
        _inFlight = true;
        string cur = string.IsNullOrWhiteSpace(targetCurrency) ? "TRY" : targetCurrency.ToUpperInvariant();
        try
        {
            var end = DateTime.UtcNow.Date;
            var start = end.AddDays(-12);
            string url = $"https://api.frankfurter.dev/v1/{start:yyyy-MM-dd}..{end:yyyy-MM-dd}?symbols=USD,GBP,TRY";

            using (var resp = await Http.GetAsync(url).ConfigureAwait(false))
            {
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                    if (doc.RootElement.TryGetProperty("rates", out var ratesObj) && ratesObj.ValueKind == JsonValueKind.Object)
                    {
                        var entries = ratesObj.EnumerateObject()
                            .OrderBy(p => p.Name, StringComparer.Ordinal)
                            .ToList();

                        if (entries.Count >= 2)
                        {
                            var slice = entries.Count > 8 ? entries.GetRange(entries.Count - 8, 8) : entries;
                            var next = new CurrencyRatesCache
                            {
                                Target = cur,
                                FetchedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                                Series = new Dictionary<string, CurrencyTickerSeries>(StringComparer.OrdinalIgnoreCase),
                            };

                            foreach (string code in AllCodes)
                            {
                                var hist = new List<double>(slice.Count);
                                foreach (var entry in slice)
                                {
                                    double targetInEur = cur == "EUR" ? 1.0 : GetRate(entry.Value, cur);
                                    double srcInEur = code == "EUR" ? 1.0 : GetRate(entry.Value, code);
                                    hist.Add(srcInEur > 0 ? targetInEur / srcInEur : 1.0);
                                }
                                double latest = hist[^1];
                                double prev = hist.Count >= 2 ? hist[^2] : latest;
                                double deltaPct = prev > 0 ? ((latest - prev) / prev) * 100.0 : 0.0;
                                next.Series[code] = new CurrencyTickerSeries
                                {
                                    Rate = latest,
                                    DeltaPct = deltaPct,
                                    History = hist.ToArray(),
                                };
                            }

                            Publish(next);
                            return;
                        }
                    }
                }
            }

            // Secondary fallback
            using var erResp = await Http.GetAsync($"https://open.er-api.com/v6/latest/{cur}").ConfigureAwait(false);
            if (!erResp.IsSuccessStatusCode) return;
            using var erDoc = JsonDocument.Parse(await erResp.Content.ReadAsStringAsync().ConfigureAwait(false));
            if (!erDoc.RootElement.TryGetProperty("rates", out var rObj) || rObj.ValueKind != JsonValueKind.Object) return;

            var fallback = new CurrencyRatesCache
            {
                Target = cur,
                FetchedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Series = new Dictionary<string, CurrencyTickerSeries>(StringComparer.OrdinalIgnoreCase),
            };
            foreach (string code in AllCodes)
            {
                double raw = GetRate(rObj, code);
                double val = raw > 0 ? 1.0 / raw : GetSeries(code).Rate;
                fallback.Series[code] = new CurrencyTickerSeries
                {
                    Rate = val,
                    DeltaPct = 0,
                    History = new[] { val, val },
                };
            }
            Publish(fallback);
        }
        catch
        {
            // Keep cached rates offline
        }
        finally
        {
            _inFlight = false;
            string? nextTarget = _pendingTarget;
            _pendingTarget = null;
            if (!string.IsNullOrWhiteSpace(nextTarget)
                && !string.Equals(nextTarget, cur, StringComparison.OrdinalIgnoreCase))
            {
                _ = FetchRatesAsync(nextTarget);
            }
        }
    }

    private void Publish(CurrencyRatesCache next)
    {
        SaveCache(next);
        _ = _dispatcher.BeginInvoke(() =>
        {
            Current = next;
            RatesChanged?.Invoke(next);
        });
    }

    private static double GetRate(JsonElement obj, string code) =>
        obj.TryGetProperty(code, out var el) && el.ValueKind == JsonValueKind.Number ? el.GetDouble() : 1.0;

    private CurrencyRatesCache LoadCache()
    {
        try
        {
            if (File.Exists(_cachePath))
            {
                var parsed = JsonSerializer.Deserialize<CurrencyRatesCache>(File.ReadAllText(_cachePath, Encoding.UTF8), JsonOpts);
                if (parsed?.Series is { Count: > 0 })
                {
                    return parsed;
                }
            }
        }
        catch { }

        return new CurrencyRatesCache
        {
            Target = "TRY",
            FetchedAtUnixMs = 0,
            Series = new Dictionary<string, CurrencyTickerSeries>(StringComparer.OrdinalIgnoreCase)
            {
                ["USD"] = new() { Rate = 35.12, DeltaPct = 0.24, History = new[] { 34.88, 34.91, 34.95, 35.02, 35.04, 35.12 } },
                ["EUR"] = new() { Rate = 36.85, DeltaPct = -0.14, History = new[] { 36.98, 36.92, 36.95, 36.89, 36.90, 36.85 } },
                ["GBP"] = new() { Rate = 44.32, DeltaPct = 0.31, History = new[] { 44.05, 44.10, 44.15, 44.18, 44.18, 44.32 } },
                ["TRY"] = new() { Rate = 0.0285, DeltaPct = -0.24, History = new[] { 0.0287, 0.0286, 0.0286, 0.0285, 0.0285, 0.0285 } },
            },
        };
    }

    private void SaveCache(CurrencyRatesCache cache)
    {
        try
        {
            string tmp = _cachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(cache, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, _cachePath, overwrite: true);
        }
        catch { }
    }
}
