using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using SertachUI.Models;
using SertachUI.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Clipboard = System.Windows.Clipboard;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Path = System.Windows.Shapes.Path;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Widgets;

/// <summary>
/// Renders a user-authored declarative JSON widget natively inside a WPF RoundedCard.
/// Zero WebView2, zero dynamic script execution, event-driven updates (0% idle CPU unless
/// the user explicitly uses {{time.HH:mm:ss}} or configures an HTTP JSON source).
/// </summary>
internal sealed class CustomJsonWidgetView : IWidgetView
{
    private const int MaxHttpResponseBytes = 100 * 1024;
    private const int MaxNestingDepth = 8;

    private static readonly HttpClient SharedHttp = CreateSharedHttpClient();
    private static readonly Regex TemplateRegex = new(@"\{\{\s*([a-zA-Z0-9_.\-:]+)\s*\}\}", RegexOptions.Compiled);
    private static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Segoe UI");
    private static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Segoe UI");

    private static HttpClient CreateSharedHttpClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("SertachUI-Widget/1.0");
        return c;
    }

    private readonly CustomWidgetDefinition _def;
    private readonly ShellController _controller;
    private readonly bool _isPreview;
    private readonly List<Action> _bindings = new();
    private readonly RoundedCard _card;
    private readonly DispatcherTimer? _apiTimer;
    private readonly CancellationTokenSource _cts = new();

    private SystemStatusDto _sys;
    private MediaSessionDto _media;
    private DateTime _now = DateTime.Now;
    private JsonDocument? _apiDoc;
    private bool _disposed;
    private bool _needsSecondTick;
    private bool _isFetching;

    public string WidgetId => _def.Id ?? "custom:widget";
    public FrameworkElement Root => _card;
    public bool NeedsSecondTick => _needsSecondTick;

    public CustomJsonWidgetView(CustomWidgetDefinition def, ShellController controller, bool isPreview = false)
    {
        _def = def;
        _controller = controller;
        _isPreview = isPreview;
        _sys = controller.LastSystemStatus;
        _media = controller.MediaSession.Current;

        var meta = CustomWidgetStore.ToWidgetMeta(def);
        var (bg, isGlass, isLightBg) = ResolveBackground(def.Background, controller);
        Brush border = TryParseBrush(def.Border) ?? (isLightBg ? WidgetVisualHelper.MattePaperBorder : WidgetVisualHelper.MatteObsidianBorder);

        _card = new RoundedCard(
            meta.Width,
            meta.Height,
            bg,
            border,
            cornerRadius: 26,
            lightShadow: isLightBg,
            isTranslucent: isGlass);

        double pad = Math.Clamp(def.Padding ?? 14.0, 4.0, 32.0);
        var rootContent = BuildStack(def.Elements ?? [], gap: 2, depth: 0);
        rootContent.Margin = new Thickness(pad);
        _card.Child = rootContent;

        RefreshAllBindings();

        if (def.Source != null && CustomWidgetStore.IsSafeHttpUrl(def.Source.Url))
        {
            _ = FetchApiAsync();
            if (!isPreview)
            {
                int sec = Math.Clamp(def.Source.IntervalSec <= 0 ? 60 : def.Source.IntervalSec, 15, 3600);
                _apiTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher.CurrentDispatcher)
                {
                    Interval = TimeSpan.FromSeconds(sec),
                };
                _apiTimer.Tick += (_, _) =>
                {
                    if (_disposed || _controller.IsFullscreen) return;
                    _ = FetchApiAsync();
                };
                _apiTimer.Start();
            }
        }
    }

    public void TickClock(DateTime now)
    {
        if (_disposed) return;
        _now = now;
        RefreshAllBindings();
    }

    public void OnSystemUpdated(SystemStatusDto sys)
    {
        if (_disposed) return;
        _sys = sys;
        RefreshAllBindings();
    }

    public void OnTimerUpdated(TimerActivitySnapshot snap) { }

    public void OnMediaUpdated(MediaSessionDto media, byte[]? thumbBytes, byte[]? siteIconBytes)
    {
        if (_disposed) return;
        _media = media;
        RefreshAllBindings();
    }

    public void OnPhotosUpdated(IReadOnlyList<BitmapSource> photos) { }

    public void OnLocaleOrSettingsUpdated()
    {
        if (_disposed) return;
        RefreshAllBindings();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _apiTimer?.Stop();
        try { _cts.Cancel(); } catch { }
        try { _cts.Dispose(); } catch { }
        _apiDoc?.Dispose();
        _apiDoc = null;
        _bindings.Clear();
    }

    private void RefreshAllBindings()
    {
        for (int i = 0; i < _bindings.Count; i++)
        {
            _bindings[i]();
        }
    }

    // ─── Background & Color Helpers ──────────────────────────────────────────
    private static (Brush Brush, bool IsGlass, bool IsLight) ResolveBackground(JsonElement? bgEl, ShellController controller)
    {
        if (bgEl is null || bgEl.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return (WidgetVisualHelper.MatteObsidianBrush, false, false);
        }

        var el = bgEl.Value;
        if (el.ValueKind == JsonValueKind.String)
        {
            string s = (el.GetString() ?? string.Empty).Trim();
            if (string.Equals(s, "glass", StringComparison.OrdinalIgnoreCase))
            {
                if (controller.TryGetWallpaperShellGradient(true, out var wpGrad))
                    return (wpGrad, true, false);
                return (WidgetVisualHelper.SolidAlpha(212, 24, 25, 31), true, false);
            }
            if (TryParseColor(s, out var c))
            {
                var b = new SolidColorBrush(c);
                b.Freeze();
                return (b, c.A < 235, IsLightColor(c));
            }
        }
        else if (el.ValueKind == JsonValueKind.Array && el.GetArrayLength() >= 2)
        {
            string? h0 = el[0].ValueKind == JsonValueKind.String ? el[0].GetString() : null;
            string? h1 = el[1].ValueKind == JsonValueKind.String ? el[1].GetString() : null;
            if (TryParseColor(h0, out var c0) && TryParseColor(h1, out var c1))
            {
                var grad = WidgetVisualHelper.MakeAngleGradientColors(155, (0.0, c0), (1.0, c1));
                return (grad, c0.A < 235 || c1.A < 235, IsLightColor(c0) && IsLightColor(c1));
            }
        }

        return (WidgetVisualHelper.MatteObsidianBrush, false, false);
    }

    private static bool IsLightColor(Color c) =>
        (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) > 165.0;

    private static bool TryParseColor(string? hex, out Color color)
    {
        color = Colors.Transparent;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        try
        {
            var obj = ColorConverter.ConvertFromString(hex.Trim());
            if (obj is Color c) { color = c; return true; }
        }
        catch { }
        return false;
    }

    private static Brush? TryParseBrush(string? hex)
    {
        if (!TryParseColor(hex, out var c)) return null;
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Thickness ParseThickness(double[]? arr, Thickness fallback)
    {
        if (arr == null || arr.Length == 0) return fallback;
        return arr.Length switch
        {
            1 => new Thickness(arr[0]),
            2 => new Thickness(arr[0], arr[1], arr[0], arr[1]),
            _ => new Thickness(arr[0], arr[1], arr[2], arr.Length >= 4 ? arr[3] : arr[1]),
        };
    }

    private static FontWeight ParseWeight(string? w) => (w ?? "regular").Trim().ToLowerInvariant() switch
    {
        "bold" => FontWeights.Bold,
        "semibold" => FontWeights.SemiBold,
        "medium" => FontWeights.Medium,
        "light" => FontWeights.Light,
        _ => FontWeights.Normal,
    };

    private static HorizontalAlignment ParseHAlign(string? a) => (a ?? "left").Trim().ToLowerInvariant() switch
    {
        "center" => HorizontalAlignment.Center,
        "right" => HorizontalAlignment.Right,
        "stretch" => HorizontalAlignment.Stretch,
        _ => HorizontalAlignment.Left,
    };

    private static VerticalAlignment ParseVAlign(string? a) => (a ?? "center").Trim().ToLowerInvariant() switch
    {
        "top" => VerticalAlignment.Top,
        "bottom" => VerticalAlignment.Bottom,
        _ => VerticalAlignment.Center,
    };

    // ─── Recursive Element Renderer ──────────────────────────────────────────
    private Grid BuildStack(List<CustomWidgetElement> items, double gap, int depth)
    {
        var grid = new Grid();
        if (depth > MaxNestingDepth || items.Count == 0) return grid;

        for (int i = 0; i < items.Count; i++)
        {
            var el = items[i];
            bool isSpacer = string.Equals(el.Type, "spacer", StringComparison.OrdinalIgnoreCase);
            grid.RowDefinitions.Add(new RowDefinition
            {
                Height = isSpacer ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
            });
            if (isSpacer) continue;

            var ui = BuildElement(el, depth + 1);
            if (gap > 0 && i > 0 && ui is FrameworkElement fe)
            {
                fe.Margin = new Thickness(fe.Margin.Left, fe.Margin.Top + gap, fe.Margin.Right, fe.Margin.Bottom);
            }
            Grid.SetRow(ui, i);
            grid.Children.Add(ui);
        }
        return grid;
    }

    private Grid BuildRow(List<CustomWidgetElement> items, double gap, int depth)
    {
        var grid = new Grid();
        if (depth > MaxNestingDepth || items.Count == 0) return grid;

        bool hasSpacer = items.Any(it => string.Equals(it.Type, "spacer", StringComparison.OrdinalIgnoreCase));
        for (int i = 0; i < items.Count; i++)
        {
            var el = items[i];
            bool isSpacer = string.Equals(el.Type, "spacer", StringComparison.OrdinalIgnoreCase);
            bool equalButton = !hasSpacer && string.Equals(el.Type, "button", StringComparison.OrdinalIgnoreCase);
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = (isSpacer || equalButton) ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
            });
            if (isSpacer) continue;

            var ui = BuildElement(el, depth + 1);
            if (gap > 0 && i > 0 && ui is FrameworkElement fe)
            {
                fe.Margin = new Thickness(fe.Margin.Left + gap, fe.Margin.Top, fe.Margin.Right, fe.Margin.Bottom);
            }
            Grid.SetColumn(ui, i);
            grid.Children.Add(ui);
        }
        return grid;
    }

    private UIElement BuildElement(CustomWidgetElement el, int depth)
    {
        string type = (el.Type ?? "text").Trim().ToLowerInvariant();
        if (depth > MaxNestingDepth) return new Border();

        FrameworkElement fe = type switch
        {
            "row" => BuildRow(el.Items ?? [], el.Gap ?? 0, depth),
            "stack" => BuildStack(el.Items ?? [], el.Gap ?? 2, depth),
            "text" => BuildText(el),
            "badge" => BuildBadge(el),
            "button" => BuildButton(el),
            "progress" => BuildProgress(el),
            "ring" => BuildRing(el),
            "card" => BuildCard(el, depth),
            "dot" => BuildDot(el),
            "divider" => new Border
            {
                Height = Math.Clamp(el.Height ?? 1.0, 0.5, 4.0),
                Background = TryParseBrush(el.Color) ?? WidgetVisualHelper.SolidAlpha(26, 255, 255, 255),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            },
            _ => new Border(),
        };

        fe.Margin = ParseThickness(el.Margin, fe.Margin);
        if (el.Width.HasValue && el.Width.Value > 0 && type != "dot" && type != "ring")
            fe.Width = el.Width.Value;
        if (el.Opacity.HasValue) fe.Opacity = Math.Clamp(el.Opacity.Value, 0.0, 1.0);
        if (el.Align != null && type is not ("progress" or "divider"))
            fe.HorizontalAlignment = ParseHAlign(el.Align);
        if (el.Valign != null)
            fe.VerticalAlignment = ParseVAlign(el.Valign);

        return fe;
    }

    private TextBlock BuildText(CustomWidgetElement el)
    {
        string template = el.Text ?? string.Empty;
        if (template.Contains("time.HH:mm:ss", StringComparison.OrdinalIgnoreCase))
        {
            _needsSecondTick = true;
        }

        var tb = new TextBlock
        {
            FontFamily = el.Display == true ? DisplayFont : (el.Mono == true ? MonoFont : UiFont),
            FontSize = Math.Clamp(el.Size ?? 12.5, 8.0, 72.0),
            FontWeight = ParseWeight(el.Weight),
            Foreground = TryParseBrush(el.Color) ?? Brushes.White,
            TextWrapping = el.Wrap == true ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = el.Wrap == true ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (template.Contains("{{", StringComparison.Ordinal))
        {
            tb.Text = ResolveTemplate(template);
            _bindings.Add(() => tb.Text = ResolveTemplate(template));
        }
        else
        {
            tb.Text = template;
        }

        return tb;
    }

    private Border BuildBadge(CustomWidgetElement el)
    {
        var tb = BuildText(new CustomWidgetElement
        {
            Text = el.Text,
            Size = el.Size ?? 10.0,
            Weight = el.Weight ?? "semibold",
            Color = el.Color ?? "#FFFFFFFF",
            Mono = el.Mono,
        });

        return new Border
        {
            CornerRadius = new CornerRadius(el.Radius ?? 9.0),
            Padding = ParseThickness(el.Padding, new Thickness(8, 2.5, 8, 2.5)),
            Background = TryParseBrush(el.Bg) ?? WidgetVisualHelper.SolidAlpha(36, 255, 255, 255),
            VerticalAlignment = VerticalAlignment.Center,
            Child = tb,
        };
    }

    private Border BuildButton(CustomWidgetElement el)
    {
        var idleBg = TryParseBrush(el.Bg) ?? WidgetVisualHelper.SolidAlpha(32, 255, 255, 255);
        var hoverBg = WidgetVisualHelper.SolidAlpha(52, 255, 255, 255);
        var tb = BuildText(new CustomWidgetElement
        {
            Text = el.Text,
            Size = el.Size ?? 11.5,
            Weight = el.Weight ?? "medium",
            Color = el.Color ?? "#F2FFFFFF",
            Mono = el.Mono,
        });
        tb.HorizontalAlignment = HorizontalAlignment.Center;

        var btn = new Border
        {
            CornerRadius = new CornerRadius(el.Radius ?? 9.0),
            Padding = ParseThickness(el.Padding, new Thickness(10, 6, 10, 6)),
            Background = idleBg,
            Cursor = _isPreview ? Cursors.Arrow : Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            Child = tb,
        };

        WidgetVisualHelper.MarkNoDrag(btn);
        if (!_isPreview && el.Action != null)
        {
            btn.MouseEnter += (_, _) => btn.Background = hoverBg;
            btn.MouseLeave += (_, _) => btn.Background = idleBg;
            btn.MouseLeftButtonDown += (_, e) => e.Handled = true;
            btn.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                ExecuteAction(el.Action);
            };
        }

        return btn;
    }

    private Border BuildProgress(CustomWidgetElement el)
    {
        double h = Math.Clamp(el.Height ?? 5.0, 2.0, 18.0);
        double max = el.Max.HasValue && el.Max.Value > 0 ? el.Max.Value : 100.0;
        double radius = el.Radius ?? (h / 2.0);

        var fill = new Border
        {
            Height = h,
            CornerRadius = new CornerRadius(radius),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = TryParseBrush(el.Color) ?? WidgetVisualHelper.Solid("#38BDF8"),
            Width = 0,
        };

        var track = new Border
        {
            Height = h,
            CornerRadius = new CornerRadius(radius),
            Background = TryParseBrush(el.Track) ?? WidgetVisualHelper.SolidAlpha(36, 255, 255, 255),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ClipToBounds = true,
            Child = fill,
        };

        void UpdateFill()
        {
            double val = ResolveNumericValue(el.Value);
            double ratio = Math.Clamp(val / max, 0.0, 1.0);
            double trackW = track.ActualWidth;
            if (trackW > 1)
            {
                fill.Width = Math.Round(trackW * ratio, 1);
            }
        }

        track.SizeChanged += (_, _) => UpdateFill();
        _bindings.Add(UpdateFill);
        return track;
    }

    private Grid BuildRing(CustomWidgetElement el)
    {
        double size = Math.Clamp(el.Size ?? 80.0, 36.0, 160.0);
        double thickness = Math.Clamp(el.Thickness ?? 6.0, 2.0, 16.0);
        double max = el.Max.HasValue && el.Max.Value > 0 ? el.Max.Value : 100.0;
        double radius = Math.Max(4.0, (size - thickness) / 2.0);
        double cx = size / 2.0;
        double cy = size / 2.0;

        var host = new Grid
        {
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        host.Children.Add(new Ellipse
        {
            Width = size - thickness,
            Height = size - thickness,
            Stroke = TryParseBrush(el.Track) ?? WidgetVisualHelper.SolidAlpha(28, 255, 255, 255),
            StrokeThickness = thickness,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var arcPath = new Path
        {
            Stroke = TryParseBrush(el.Color) ?? WidgetVisualHelper.Solid("#E54826"),
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        };
        host.Children.Add(arcPath);

        void UpdateArc()
        {
            double val = ResolveNumericValue(el.Value);
            double ratio = Math.Clamp(val / max, 0.0, 1.0);
            if (ratio <= 0.001)
            {
                arcPath.Data = Geometry.Empty;
                return;
            }

            double deg = Math.Clamp(ratio, 0.001, 0.9995) * 360.0;
            double rad = (deg - 90.0) * Math.PI / 180.0;
            var start = new Point(cx, cy - radius);
            var end = new Point(cx + radius * Math.Cos(rad), cy + radius * Math.Sin(rad));

            var geom = new StreamGeometry();
            using (var ctx = geom.Open())
            {
                ctx.BeginFigure(start, isFilled: false, isClosed: false);
                ctx.ArcTo(
                    end,
                    new Size(radius, radius),
                    rotationAngle: 0,
                    isLargeArc: deg > 180.0,
                    sweepDirection: SweepDirection.Clockwise,
                    isStroked: true,
                    isSmoothJoin: false);
            }
            geom.Freeze();
            arcPath.Data = geom;
        }

        _bindings.Add(UpdateArc);

        if (!string.IsNullOrEmpty(el.Text) || !string.IsNullOrEmpty(el.Subtext))
        {
            var centerStack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            if (!string.IsNullOrEmpty(el.Text))
            {
                var mainTb = BuildText(new CustomWidgetElement
                {
                    Text = el.Text,
                    Size = el.TextSize ?? 13.5,
                    Weight = "bold",
                    Color = el.TextColor ?? "#FFFFFFFF",
                    Mono = true,
                });
                mainTb.HorizontalAlignment = HorizontalAlignment.Center;
                centerStack.Children.Add(mainTb);
            }

            if (!string.IsNullOrEmpty(el.Subtext))
            {
                var subTb = BuildText(new CustomWidgetElement
                {
                    Text = el.Subtext,
                    Size = 9.5,
                    Weight = "medium",
                    Color = el.SubtextColor ?? "#88FFFFFF",
                });
                subTb.HorizontalAlignment = HorizontalAlignment.Center;
                subTb.Margin = new Thickness(0, 1, 0, 0);
                centerStack.Children.Add(subTb);
            }

            host.Children.Add(centerStack);
        }

        return host;
    }

    private Border BuildCard(CustomWidgetElement el, int depth)
    {
        var borderBrush = TryParseBrush(el.Border);
        var stack = BuildStack(el.Items ?? [], el.Gap ?? 2, depth + 1);
        return new Border
        {
            CornerRadius = new CornerRadius(el.Radius ?? 14.0),
            Background = TryParseBrush(el.Bg) ?? WidgetVisualHelper.SolidAlpha(20, 255, 255, 255),
            BorderBrush = borderBrush ?? Brushes.Transparent,
            BorderThickness = new Thickness(borderBrush != null ? 1.0 : 0.0),
            Padding = ParseThickness(el.Padding, new Thickness(12, 10, 12, 10)),
            Child = stack,
        };
    }

    private static Ellipse BuildDot(CustomWidgetElement el)
    {
        double s = Math.Clamp(el.Size ?? 6.0, 3.0, 24.0);
        return new Ellipse
        {
            Width = s,
            Height = s,
            Fill = TryParseBrush(el.Color) ?? WidgetVisualHelper.Solid("#E54826"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
    }

    // ─── Template & Live Data Resolution ─────────────────────────────────────
    private double ResolveNumericValue(JsonElement? valueEl)
    {
        if (valueEl is null) return 0;
        var v = valueEl.Value;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d)) return d;
        if (v.ValueKind == JsonValueKind.String)
        {
            string resolved = ResolveTemplate(v.GetString() ?? string.Empty).Replace("%", string.Empty).Trim();
            if (double.TryParse(resolved, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
                || double.TryParse(resolved, NumberStyles.Float, CultureInfo.CurrentCulture, out parsed))
            {
                return parsed;
            }
        }
        return 0;
    }

    private string ResolveTemplate(string template)
    {
        if (!template.Contains("{{", StringComparison.Ordinal)) return template;
        return TemplateRegex.Replace(template, m => ResolveVariable(m.Groups[1].Value));
    }

    private string ResolveVariable(string key)
    {
        if (key.StartsWith("api.", StringComparison.OrdinalIgnoreCase))
        {
            return ResolveApiPath(key[4..]);
        }

        var culture = Loc.Culture;
        if (key == "time.hh:mm") return _now.ToString("hh:mm", culture);
        if (key == "time.h:mm") return _now.ToString("h:mm", culture);
        return key.ToLowerInvariant() switch
        {
            "time.hh:mm" => _now.ToString("HH:mm", culture),
            "time.hh:mm:ss" => _now.ToString("HH:mm:ss", culture),
            "time.h:mm" => _now.ToString("HH:mm", culture),
            "date.short" => _now.ToString("d MMM", culture),
            "date.long" => _now.ToString("D", culture),
            "date.day" => _now.Day.ToString(CultureInfo.InvariantCulture),
            "date.month" => _now.ToString("MMMM", culture),
            "date.weekday" => _now.ToString("dddd", culture).ToUpper(culture),
            "date.year" => _now.Year.ToString(CultureInfo.InvariantCulture),
            "year.percent" => ComputeYearPercent(_now).ToString("0.#", CultureInfo.InvariantCulture),
            "cpu" => _sys.CpuPercent.ToString(CultureInfo.InvariantCulture),
            "ram" => _sys.RamPercent.ToString(CultureInfo.InvariantCulture),
            "battery" => _sys.BatteryPercent.ToString(CultureInfo.InvariantCulture),
            "battery.status" => _sys.BatteryCharging ? Loc.T("system.charging") : $"{_sys.BatteryPercent}%",
            "volume" => _sys.Volume.ToString(CultureInfo.InvariantCulture),
            "wifi.ssid" => string.IsNullOrWhiteSpace(_sys.WifiSsid) ? "—" : _sys.WifiSsid,
            "wifi.signal" => _sys.WifiSignalPercent.ToString(CultureInfo.InvariantCulture),
            "net.down" => FormatRate(_sys.NetDownBps),
            "net.up" => FormatRate(_sys.NetUpBps),
            "media.title" => _media.HasMedia && !string.IsNullOrWhiteSpace(_media.Title) ? _media.Title : "—",
            "media.artist" => _media.HasMedia && !string.IsNullOrWhiteSpace(_media.Artist) ? _media.Artist : "—",
            "media.status" => _media.IsPlaying ? "▶" : "❚❚",
            "weather.temp" => FormatWeatherTemp(_controller.Weather.Current.TempC),
            "weather.city" => string.IsNullOrWhiteSpace(_controller.Weather.Current.City) ? "—" : _controller.Weather.Current.City,
            "weather.humidity" => _controller.Weather.Current.Humidity.ToString(CultureInfo.InvariantCulture),
            "weather.wind" => _controller.Weather.Current.WindKmh.ToString(CultureInfo.InvariantCulture),
            _ => "—",
        };
    }

    private string FormatWeatherTemp(double tempC)
    {
        bool useF = string.Equals(_controller.PinnedStore.Settings.WeatherUnit, "f", StringComparison.OrdinalIgnoreCase);
        double val = useF ? (tempC * 9.0 / 5.0 + 32.0) : tempC;
        return $"{Math.Round(val)}°{(useF ? "F" : "C")}";
    }

    private static double ComputeYearPercent(DateTime now)
    {
        var start = new DateTime(now.Year, 1, 1);
        var next = new DateTime(now.Year + 1, 1, 1);
        return Math.Clamp((now - start).TotalSeconds / (next - start).TotalSeconds * 100.0, 0.0, 100.0);
    }

    private static string FormatRate(double bps)
    {
        if (bps >= 1024 * 1024) return $"{bps / (1024 * 1024):0.0} MB/s";
        if (bps >= 1024) return $"{bps / 1024:0} KB/s";
        return $"{Math.Max(0, bps):0} B/s";
    }

    private string ResolveApiPath(string path)
    {
        if (_apiDoc == null) return "—";
        var cur = _apiDoc.RootElement;
        foreach (string seg in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (cur.ValueKind == JsonValueKind.Object)
            {
                bool found = false;
                foreach (var prop in cur.EnumerateObject())
                {
                    if (string.Equals(prop.Name, seg, StringComparison.OrdinalIgnoreCase))
                    {
                        cur = prop.Value;
                        found = true;
                        break;
                    }
                }
                if (!found) return "—";
            }
            else if (cur.ValueKind == JsonValueKind.Array && int.TryParse(seg, out int idx) && idx >= 0 && idx < cur.GetArrayLength())
            {
                cur = cur[idx];
            }
            else
            {
                return "—";
            }
        }

        return cur.ValueKind switch
        {
            JsonValueKind.String => cur.GetString() ?? "—",
            JsonValueKind.Number => cur.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => "—",
        };
    }

    // ─── Safe HTTP JSON Fetch & Actions ──────────────────────────────────────
    private async Task FetchApiAsync()
    {
        if (_disposed || _isFetching) return;
        string? url = _def.Source?.Url;
        if (!CustomWidgetStore.IsSafeHttpUrl(url)) return;

        _isFetching = true;
        try
        {
            using var resp = await SharedHttp.GetAsync(url!, HttpCompletionOption.ResponseHeadersRead, _cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return;

            await using var stream = await resp.Content.ReadAsStreamAsync(_cts.Token).ConfigureAwait(false);
            var buf = new byte[MaxHttpResponseBytes];
            int total = 0;
            while (total < MaxHttpResponseBytes)
            {
                int read = await stream.ReadAsync(buf.AsMemory(total, MaxHttpResponseBytes - total), _cts.Token).ConfigureAwait(false);
                if (read == 0) break;
                total += read;
            }

            var doc = JsonDocument.Parse(buf.AsMemory(0, total));
            await _card.Dispatcher.InvokeAsync(() =>
            {
                if (_disposed) { doc.Dispose(); return; }
                _apiDoc?.Dispose();
                _apiDoc = doc;
                RefreshAllBindings();
            });
        }
        catch
        {
            // Keep last valid API response cleanly on transient offline errors
        }
        finally
        {
            _isFetching = false;
        }
    }

    private void ExecuteAction(CustomWidgetAction action)
    {
        string type = (action.Type ?? string.Empty).Trim().ToLowerInvariant();
        if (type == "refresh")
        {
            _ = FetchApiAsync();
        }
        else if (type == "copy" && !string.IsNullOrEmpty(action.Value))
        {
            try { Clipboard.SetText(ResolveTemplate(action.Value)); } catch { }
        }
        else if (type == "openurl" && CustomWidgetStore.IsSafeActionUrl(action.Value))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = action.Value!.Trim(),
                    UseShellExecute = true,
                });
            }
            catch { }
        }
    }
}
