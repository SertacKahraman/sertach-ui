using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SertachUI.Widgets;

namespace SertachUI.Services;

internal sealed class CustomWidgetSource
{
    public string? Url { get; set; }
    public int IntervalSec { get; set; } = 60;
}

internal sealed class CustomWidgetAction
{
    public string? Type { get; set; } // "openUrl" | "copy" | "refresh"
    public string? Value { get; set; }
}

internal sealed class CustomWidgetElement
{
    public string? Type { get; set; } // "text" | "row" | "stack" | "progress" | "badge" | "button" | "divider" | "spacer"
    public string? Text { get; set; }
    public double? Size { get; set; }
    public string? Weight { get; set; }
    public string? Color { get; set; }
    public string? Bg { get; set; }
    public string? Track { get; set; }
    public string? Align { get; set; }
    public string? Valign { get; set; }
    public bool? Wrap { get; set; }
    public bool? Mono { get; set; }
    public double? Radius { get; set; }
    public double? Height { get; set; }
    public double? Width { get; set; }
    public double? Thickness { get; set; }
    public string? Subtext { get; set; }
    public double? TextSize { get; set; }
    public string? TextColor { get; set; }
    public string? SubtextColor { get; set; }
    public string? Border { get; set; }
    public bool? Display { get; set; }
    public double? Gap { get; set; }
    public double? Opacity { get; set; }
    public JsonElement? Value { get; set; }
    public double? Max { get; set; }
    public double[]? Margin { get; set; }
    public double[]? Padding { get; set; }
    public List<CustomWidgetElement>? Items { get; set; }
    public CustomWidgetAction? Action { get; set; }
}

internal sealed class CustomWidgetDefinition
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Size { get; set; } = "1x1";
    public JsonElement? Background { get; set; }
    public string? Border { get; set; }
    public double? Padding { get; set; }
    public CustomWidgetSource? Source { get; set; }
    public List<CustomWidgetElement>? Elements { get; set; }

    [JsonIgnore]
    public string RawJson { get; set; } = string.Empty;

    [JsonIgnore]
    public string FilePath { get; set; } = string.Empty;
}

/// <summary>
/// Manages user-authored declarative JSON desktop widgets stored in %APPDATA%\sertachUI\widgets\*.json.
/// Pure .NET System.Text.Json (zero WebView2, zero dynamic code execution, safe sandbox validation).
/// </summary>
internal sealed class CustomWidgetStore
{
    public const int MaxJsonBytes = 64 * 1024;
    private const int MaxNestingDepth = 8;
    private const int MaxTotalElements = 128;

    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "con", "prn", "aux", "nul",
        "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    };

    private static readonly Regex SafeMsSettingsRegex = new(@"^ms-settings:[a-zA-Z0-9\-_]+$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly Regex SlugRegex = new("[^a-z0-9-]+", RegexOptions.Compiled);

    private readonly Dictionary<string, CustomWidgetDefinition> _items = new(StringComparer.OrdinalIgnoreCase);

    public string WidgetsDirectory { get; }
    public IReadOnlyList<CustomWidgetDefinition> Items => _items.Values.OrderBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    public event Action<string?>? Changed;

    public CustomWidgetStore()
    {
        WidgetsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "sertachUI",
            "widgets");
    }

    public void EnsureDirectory()
    {
        try { Directory.CreateDirectory(WidgetsDirectory); } catch { }
    }

    public void LoadAll()
    {
        _items.Clear();
        EnsureDirectory();

        try
        {
            foreach (string file in Directory.EnumerateFiles(WidgetsDirectory, "*.json", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var fi = new FileInfo(file);
                    if (fi.Length > MaxJsonBytes)
                    {
                        ShellLogger.Info($"Skipped oversized custom widget '{fi.Name}' ({fi.Length} bytes > {MaxJsonBytes}).");
                        continue;
                    }
                    string raw = File.ReadAllText(file, Utf8NoBom);
                    if (!TryParseJson(raw, out var def, out string? error) || def == null)
                    {
                        ShellLogger.Info($"Skipped invalid custom widget '{Path.GetFileName(file)}': {error}");
                        continue;
                    }

                    string fileSlug = SanitizeSlug(Path.GetFileNameWithoutExtension(file));
                    def.Id = NormalizeId(def.Id, fileSlug);
                    def.FilePath = file;
                    def.RawJson = raw;
                    _items[def.Id] = def;
                }
                catch (Exception ex)
                {
                    ShellLogger.Error($"Failed loading custom widget '{file}'", ex);
                }
            }
        }
        catch (Exception ex)
        {
            ShellLogger.Error("Failed enumerating custom widgets directory", ex);
        }

        SyncEngineCatalog();
        ShellLogger.Info($"CustomWidgetStore loaded {_items.Count} custom widget(s).");
    }

    public bool TryGet(string id, out CustomWidgetDefinition def) =>
        _items.TryGetValue(id, out def!);

    public CustomWidgetDefinition Save(CustomWidgetDefinition def, string rawJson, bool allowOverwriteExisting = true)
    {
        EnsureDirectory();
        string? previousPath = def.FilePath;
        string desiredId;
        if (string.IsNullOrWhiteSpace(def.Id))
        {
            desiredId = MakeUniqueId(def.Name ?? "widget");
        }
        else
        {
            desiredId = NormalizeId(def.Id, SanitizeSlug(def.Name ?? "widget"));
            if (!allowOverwriteExisting && _items.ContainsKey(desiredId))
            {
                desiredId = MakeUniqueId(desiredId["custom:".Length..]);
            }
        }

        def.Id = desiredId;
        string slug = desiredId["custom:".Length..];
        string path = Path.Combine(WidgetsDirectory, $"{slug}.json");

        // Re-serialize cleanly only when user didn't pass formatted JSON or ID wasn't stamped
        string toWrite = rawJson.Trim();
        try
        {
            using var doc = JsonDocument.Parse(toWrite, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            var node = System.Text.Json.Nodes.JsonNode.Parse(doc.RootElement.GetRawText())?.AsObject();
            if (node != null)
            {
                node["id"] = desiredId;
                toWrite = node.ToJsonString(WriteOptions);
            }
        }
        catch
        {
            toWrite = JsonSerializer.Serialize(def, WriteOptions);
        }

        string tmpPath = path + ".tmp";
        File.WriteAllText(tmpPath, toWrite + "\n", Utf8NoBom);
        File.Move(tmpPath, path, overwrite: true);

        if (!string.IsNullOrWhiteSpace(previousPath)
            && !string.Equals(Path.GetFullPath(previousPath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)
            && File.Exists(previousPath))
        {
            try { File.Delete(previousPath); } catch { }
        }

        def.FilePath = path;
        def.RawJson = toWrite;
        _items[desiredId] = def;

        SyncEngineCatalog();
        Changed?.Invoke(desiredId);
        return def;
    }

    public bool Delete(string id)
    {
        if (!_items.TryGetValue(id, out var def)) return false;
        try
        {
            if (!string.IsNullOrWhiteSpace(def.FilePath) && File.Exists(def.FilePath))
            {
                File.Delete(def.FilePath);
            }
        }
        catch (Exception ex)
        {
            ShellLogger.Error($"Failed deleting custom widget file '{def.FilePath}'", ex);
        }

        _items.Remove(id);
        SyncEngineCatalog();
        Changed?.Invoke(id);
        return true;
    }

    private void SyncEngineCatalog()
    {
        var metas = _items.Values
            .OrderBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(ToWidgetMeta)
            .ToList();
        WidgetLayoutEngine.SyncCustomWidgets(metas);
    }

    public static WidgetMeta ToWidgetMeta(CustomWidgetDefinition def)
    {
        string size = NormalizeSize(def.Size);
        var (w, h, tag) = size switch
        {
            "2x1" => (330.0, 158.0, "2×1"),
            "2x2" => (330.0, 330.0, "2×2"),
            _ => (158.0, 158.0, "1×1"),
        };

        string title = string.IsNullOrWhiteSpace(def.Name) ? (def.Id ?? "Custom Widget") : def.Name.Trim();
        string desc = string.IsNullOrWhiteSpace(def.Description) ? Loc.T("customWidget.defaultDesc") : def.Description.Trim();
        return new WidgetMeta(
            Id: def.Id ?? "custom:widget",
            Category: "custom",
            Width: w,
            Height: h,
            SizeTag: tag,
            TitleKey: string.Empty,
            DescKey: string.Empty,
            IsCustom: true,
            LiteralTitle: title,
            LiteralDesc: desc);
    }

    public static string NormalizeSize(string? size)
    {
        string s = (size ?? "1x1").Trim().ToLowerInvariant().Replace('×', 'x');
        return s is "2x1" or "2x2" ? s : "1x1";
    }

    public static bool IsBlockedIpAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)
            || ip.Equals(IPAddress.None) || ip.Equals(IPAddress.IPv6None))
            return true;

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            if (b[0] == 0) return true;                          // 0.0.0.0/8
            if (b[0] == 10) return true;                         // 10.0.0.0/8
            if (b[0] == 100 && b[1] is >= 64 and <= 127) return true; // CGNAT 100.64.0.0/10
            if (b[0] == 127) return true;                        // 127.0.0.0/8
            if (b[0] == 169 && b[1] == 254) return true;         // link-local / cloud metadata
            if (b[0] == 172 && b[1] is >= 16 and <= 31) return true;  // 172.16.0.0/12
            if (b[0] == 192 && b[1] == 168) return true;         // 192.168.0.0/16
            if (b[0] >= 224) return true;                        // multicast & reserved
            return false;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || ip.IsIPv6Teredo)
                return true;
            var b = ip.GetAddressBytes();
            if ((b[0] & 0xFE) == 0xFC) return true;              // ULA fc00::/7
            return false;
        }

        return true;
    }

    public static bool IsSafeHttpUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;

        string host = uri.DnsSafeHost.Trim().TrimEnd('.').ToLowerInvariant();
        if (string.IsNullOrEmpty(host)) return false;
        if (host is "localhost" || host.EndsWith(".local", StringComparison.Ordinal)
            || host.EndsWith(".localhost", StringComparison.Ordinal)
            || host.EndsWith(".internal", StringComparison.Ordinal))
            return false;

        if (IPAddress.TryParse(host, out var ip) && IsBlockedIpAddress(ip))
            return false;

        return true;
    }

    public static bool IsSafeActionUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        string trimmed = url.Trim();
        if (SafeMsSettingsRegex.IsMatch(trimmed)) return true;
        return IsSafeHttpUrl(trimmed);
    }

    public static bool TryParseJson(string json, out CustomWidgetDefinition? def, out string? error)
    {
        def = null;
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = Loc.T("customWidget.err.empty");
            return false;
        }

        if (Encoding.UTF8.GetByteCount(json) > MaxJsonBytes)
        {
            error = Loc.T("customWidget.err.tooLarge", MaxJsonBytes / 1024);
            return false;
        }

        CustomWidgetDefinition? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<CustomWidgetDefinition>(json, ReadOptions);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }

        if (parsed == null)
        {
            error = Loc.T("customWidget.err.rootObject");
            return false;
        }

        if (string.IsNullOrWhiteSpace(parsed.Name))
        {
            error = Loc.T("customWidget.err.missingName");
            return false;
        }

        string normSize = NormalizeSize(parsed.Size);
        if (!string.IsNullOrWhiteSpace(parsed.Size)
            && !string.Equals(parsed.Size.Trim().ToLowerInvariant().Replace('×', 'x'), normSize, StringComparison.Ordinal))
        {
            error = Loc.T("customWidget.err.invalidSize");
            return false;
        }
        parsed.Size = normSize;

        if (parsed.Source != null && !string.IsNullOrWhiteSpace(parsed.Source.Url))
        {
            if (!IsSafeHttpUrl(parsed.Source.Url))
            {
                error = Loc.T("customWidget.err.invalidSourceUrl");
                return false;
            }
            parsed.Source.IntervalSec = Math.Clamp(parsed.Source.IntervalSec <= 0 ? 60 : parsed.Source.IntervalSec, 15, 3600);
        }

        if (parsed.Elements == null || parsed.Elements.Count == 0)
        {
            error = Loc.T("customWidget.err.emptyElements");
            return false;
        }

        int totalElements = 0;
        if (!ValidateElements(parsed.Elements, 0, ref totalElements, out error))
        {
            return false;
        }

        parsed.RawJson = json;
        def = parsed;
        return true;
    }

    private static bool ValidateElements(List<CustomWidgetElement> elements, int depth, ref int totalCount, out string? error)
    {
        error = null;
        if (depth > MaxNestingDepth)
        {
            error = Loc.T("customWidget.err.maxDepth", MaxNestingDepth);
            return false;
        }

        foreach (var el in elements)
        {
            if (++totalCount > MaxTotalElements)
            {
                error = Loc.T("customWidget.err.maxElements", MaxTotalElements);
                return false;
            }

            string t = (el.Type ?? string.Empty).Trim().ToLowerInvariant();
            if (t is not ("text" or "row" or "stack" or "progress" or "badge" or "button" or "divider" or "spacer" or "ring" or "card" or "dot"))
            {
                error = Loc.T("customWidget.err.unknownType", el.Type ?? string.Empty);
                return false;
            }

            if ((el.Radius.HasValue && (!double.IsFinite(el.Radius.Value) || el.Radius.Value < 0 || el.Radius.Value > 64))
                || (el.Width.HasValue && (!double.IsFinite(el.Width.Value) || el.Width.Value < 0 || el.Width.Value > 330))
                || (el.Height.HasValue && (!double.IsFinite(el.Height.Value) || el.Height.Value < 0 || el.Height.Value > 330))
                || (el.Size.HasValue && (!double.IsFinite(el.Size.Value) || el.Size.Value < 0))
                || (el.Gap.HasValue && (!double.IsFinite(el.Gap.Value) || el.Gap.Value < 0 || el.Gap.Value > 64))
                || (el.Padding != null && el.Padding.Any(v => !double.IsFinite(v) || v < 0 || v > 48))
                || (el.Margin != null && el.Margin.Any(v => !double.IsFinite(v) || v < -32 || v > 64)))
            {
                error = Loc.T("customWidget.err.invalidNumber");
                return false;
            }

            if (el.Action != null && string.Equals(el.Action.Type, "openUrl", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsSafeActionUrl(el.Action.Value))
                {
                    error = Loc.T("customWidget.err.invalidActionUrl");
                    return false;
                }
            }

            if (el.Items != null && el.Items.Count > 0)
            {
                if (!ValidateElements(el.Items, depth + 1, ref totalCount, out error))
                    return false;
            }
        }
        return true;
    }

    private string MakeUniqueId(string name)
    {
        string baseSlug = SanitizeSlug(name);
        string candidate = $"custom:{baseSlug}";
        int n = 2;
        while (_items.ContainsKey(candidate))
        {
            candidate = $"custom:{baseSlug}-{n}";
            n++;
        }
        return candidate;
    }

    private static string NormalizeId(string? id, string fallbackSlug)
    {
        string raw = (id ?? string.Empty).Trim();
        if (raw.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
            raw = raw["custom:".Length..];
        string slug = SanitizeSlug(raw);
        if (string.IsNullOrEmpty(slug)) slug = fallbackSlug;
        return $"custom:{slug}";
    }

    private static string SanitizeSlug(string input)
    {
        string lower = (input ?? string.Empty).Trim().ToLowerInvariant()
            .Replace('ı', 'i').Replace('ğ', 'g').Replace('ş', 's')
            .Replace('ç', 'c').Replace('ö', 'o').Replace('ü', 'u');
        string slug = SlugRegex.Replace(lower, "-").Trim('-');
        if (slug.Length > 40) slug = slug[..40].Trim('-');
        if (string.IsNullOrEmpty(slug)) return "widget";
        if (ReservedWindowsNames.Contains(slug)) return $"w-{slug}";
        return slug;
    }

    public static IReadOnlyList<(string Key, string Json)> GetStarterTemplates() =>
    [
        ("atelier", """
{
  "name": "Atelier Chronometer",
  "description": "Warm ceramic editorial clock with vector year ring",
  "size": "2x1",
  "background": ["#F5F1E8", "#EAE3D5"],
  "border": "#20171513",
  "padding": 18,
  "elements": [
    {
      "type": "row",
      "valign": "center",
      "items": [
        {
          "type": "stack",
          "valign": "center",
          "items": [
            {
              "type": "row",
              "valign": "center",
              "items": [
                { "type": "dot", "size": 6, "color": "#E54826", "margin": [0, 0, 7, 0] },
                { "type": "text", "text": "{{date.weekday}} · {{date.short}}", "size": 10, "weight": "semibold", "color": "#6E665B" }
              ]
            },
            { "type": "text", "text": "{{time.HH:mm}}", "size": 46, "weight": "bold", "display": true, "color": "#171513", "margin": [0, 2, 0, 2] },
            { "type": "text", "text": "{{weather.city}} · {{weather.temp}}", "size": 11, "weight": "medium", "color": "#6E665B" }
          ]
        },
        { "type": "spacer" },
        {
          "type": "ring",
          "size": 88,
          "thickness": 7,
          "value": "{{year.percent}}",
          "max": 100,
          "color": "#E54826",
          "track": "#18171513",
          "text": "{{year.percent}}%",
          "textSize": 14,
          "textColor": "#171513",
          "subtext": "{{date.year}}",
          "subtextColor": "#6E665B",
          "valign": "center"
        }
      ]
    }
  ]
}
"""),
        ("clock", """
{
  "name": "Minimal Clock",
  "description": "Clean digital clock with year progress bar",
  "size": "1x1",
  "background": ["#161822", "#0D0F16"],
  "padding": 16,
  "elements": [
    { "type": "text", "text": "{{date.weekday}}", "size": 10.5, "weight": "semibold", "color": "#80FFFFFF" },
    { "type": "spacer" },
    { "type": "text", "text": "{{time.HH:mm}}", "size": 36, "weight": "bold", "color": "#FFFFFFFF", "mono": false },
    { "type": "text", "text": "{{date.short}}", "size": 11.5, "color": "#A6FFFFFF", "margin": [0, 2, 0, 10] },
    { "type": "progress", "value": "{{year.percent}}", "max": 100, "height": 5, "color": "#38BDF8", "track": "#24FFFFFF" },
    { "type": "text", "text": "{{date.year}} · {{year.percent}}%", "size": 9.5, "color": "#78FFFFFF", "margin": [0, 5, 0, 0] }
  ]
}
"""),
        ("api", """
{
  "name": "Bitcoin Live",
  "description": "Real-time BTC spot price from Coinbase API",
  "size": "1x1",
  "background": ["#1C1914", "#0F0D0B"],
  "padding": 16,
  "source": {
    "url": "https://api.coinbase.com/v2/prices/BTC-USD/spot",
    "intervalSec": 60
  },
  "elements": [
    {
      "type": "row",
      "items": [
        { "type": "badge", "text": "BTC", "bg": "#2EF59E0B", "color": "#FBBF24" },
        { "type": "spacer" },
        { "type": "button", "text": "↻", "bg": "#1FFFFFFF", "color": "#D8FFFFFF", "padding": [7, 2], "radius": 8, "action": { "type": "refresh" } }
      ]
    },
    { "type": "spacer" },
    { "type": "text", "text": "${{api.data.amount}}", "size": 20, "weight": "bold", "color": "#FFFFFFFF" },
    { "type": "text", "text": "USD · {{time.HH:mm}}", "size": 10.5, "color": "#80FFFFFF", "margin": [0, 4, 0, 0] }
  ]
}
"""),
        ("system", """
{
  "name": "System Pulse",
  "description": "Compact CPU, RAM, battery and network telemetry",
  "size": "2x1",
  "background": "glass",
  "padding": 16,
  "elements": [
    {
      "type": "row",
      "items": [
        { "type": "text", "text": "SYSTEM", "size": 10.5, "weight": "semibold", "color": "#80FFFFFF" },
        { "type": "spacer" },
        { "type": "badge", "text": "↓ {{net.down}}", "bg": "#2034D399", "color": "#34D399" }
      ]
    },
    { "type": "spacer" },
    {
      "type": "row",
      "items": [
        { "type": "text", "text": "CPU", "size": 11.5, "color": "#B8FFFFFF" },
        { "type": "spacer" },
        { "type": "text", "text": "{{cpu}}%", "size": 11.5, "weight": "semibold", "color": "#FFFFFFFF" }
      ]
    },
    { "type": "progress", "value": "{{cpu}}", "max": 100, "height": 5, "color": "#38BDF8", "track": "#22FFFFFF", "margin": [0, 4, 0, 10] },
    {
      "type": "row",
      "items": [
        { "type": "text", "text": "RAM", "size": 11.5, "color": "#B8FFFFFF" },
        { "type": "spacer" },
        { "type": "text", "text": "{{ram}}%", "size": 11.5, "weight": "semibold", "color": "#FFFFFFFF" }
      ]
    },
    { "type": "progress", "value": "{{ram}}", "max": 100, "height": 5, "color": "#A78BFA", "track": "#22FFFFFF", "margin": [0, 4, 0, 0] }
  ]
}
"""),
        ("shortcuts", """
{
  "name": "Quick Actions",
  "description": "One-click links and Windows settings shortcuts",
  "size": "2x1",
  "background": ["#161A24", "#10131B"],
  "padding": 16,
  "elements": [
    { "type": "text", "text": "QUICK ACTIONS", "size": 10.5, "weight": "semibold", "color": "#80FFFFFF" },
    { "type": "spacer" },
    {
      "type": "row",
      "gap": 8,
      "items": [
        { "type": "button", "text": "GitHub", "bg": "#1FFFFFFF", "color": "#F2FFFFFF", "padding": [12, 8], "radius": 10, "action": { "type": "openUrl", "value": "https://github.com" } },
        { "type": "button", "text": "Sound", "bg": "#1FFFFFFF", "color": "#F2FFFFFF", "padding": [12, 8], "radius": 10, "action": { "type": "openUrl", "value": "ms-settings:sound" } },
        { "type": "button", "text": "Display", "bg": "#1FFFFFFF", "color": "#F2FFFFFF", "padding": [12, 8], "radius": 10, "action": { "type": "openUrl", "value": "ms-settings:display" } }
      ]
    },
    { "type": "divider", "color": "#18FFFFFF", "margin": [0, 12, 0, 8] },
    {
      "type": "row",
      "items": [
        { "type": "text", "text": "Wi-Fi: {{wifi.ssid}}", "size": 11, "color": "#A0FFFFFF" },
        { "type": "spacer" },
        { "type": "text", "text": "{{battery}}%", "size": 11, "weight": "semibold", "color": "#34D399" }
      ]
    }
  ]
}
"""),
    ];
}
