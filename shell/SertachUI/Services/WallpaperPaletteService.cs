using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SertachUI.Native;
using Color = System.Windows.Media.Color;

namespace SertachUI.Services;

internal sealed record WallpaperPalette(
    bool HasPalette,
    Color Dominant,
    Color AccentDark,
    Color AccentLight,
    Color SurfaceDarkTop,
    Color SurfaceDarkMid,
    Color SurfaceDarkBot,
    Color SurfaceLightTop,
    Color SurfaceLightMid,
    Color SurfaceLightBot,
    Color GlassDark,
    Color GlassFooterDark,
    Color GlassLight,
    Color GlassFooterLight,
    Color IslandBorder)
{
    public static readonly WallpaperPalette Empty = new(
        HasPalette: false,
        Dominant: Color.FromRgb(96, 205, 255),
        AccentDark: Color.FromRgb(96, 205, 255),
        AccentLight: Color.FromRgb(0, 103, 192),
        SurfaceDarkTop: Color.FromArgb(0xFC, 0x18, 0x19, 0x1D),
        SurfaceDarkMid: Color.FromArgb(0xFA, 0x1F, 0x20, 0x24),
        SurfaceDarkBot: Color.FromArgb(0xF6, 0x29, 0x2A, 0x30),
        SurfaceLightTop: Color.FromArgb(0xFC, 0xF4, 0xF5, 0xF8),
        SurfaceLightMid: Color.FromArgb(0xFA, 0xEC, 0xEE, 0xF2),
        SurfaceLightBot: Color.FromArgb(0xF7, 0xE3, 0xE6, 0xEC),
        GlassDark: Color.FromArgb(236, 31, 32, 36),
        GlassFooterDark: Color.FromArgb(242, 24, 25, 29),
        GlassLight: Color.FromArgb(244, 244, 245, 248),
        GlassFooterLight: Color.FromArgb(246, 234, 237, 241),
        IslandBorder: Color.FromArgb(0x15, 0xFF, 0xFF, 0xFF));
}

/// <summary>
/// Event-driven desktop wallpaper palette extractor (0% idle CPU, zero retained bitmaps).
/// Samples a tiny 48x27 copy strictly on startup and WM_SETTINGCHANGE desktop updates,
/// producing harmonious legible accents and subtle glass surface tints.
/// </summary>
internal sealed class WallpaperPaletteService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly object _lock = new();
    private WallpaperPalette _current = WallpaperPalette.Empty;
    private FileSystemWatcher? _themesWatcher;
    private System.Threading.Timer? _debounceTimer;
    private bool _started;
    private bool _disposed;

    public event Action? PaletteChanged;
    public event Action? WallpaperChanged;

    public WallpaperPalette Current
    {
        get
        {
            lock (_lock) return _current;
        }
    }

    public WallpaperPaletteService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public void Start()
    {
        if (_started || _disposed) return;
        _started = true;
        _debounceTimer = new System.Threading.Timer(_ =>
        {
            if (_disposed) return;
            RefreshNow(notifyWallpaperChanged: true);
        }, null, System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        StartThemesWatcher();
        _ = Task.Run(() => RefreshNow(notifyWallpaperChanged: false));
    }

    private void StartThemesWatcher()
    {
        try
        {
            string themesDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Windows", "Themes");
            if (!Directory.Exists(themesDir)) return;

            _themesWatcher = new FileSystemWatcher(themesDir)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
                EnableRaisingEvents = true,
            };
            _themesWatcher.Changed += OnThemesFileChanged;
            _themesWatcher.Created += OnThemesFileChanged;
            _themesWatcher.Renamed += OnThemesFileChanged;
        }
        catch
        {
            // Fallback to UserPreferenceChanged only if watcher cannot attach
        }
    }

    private void OnThemesFileChanged(object sender, FileSystemEventArgs e)
    {
        if (_disposed) return;
        ScheduleDebouncedRefresh(280);
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (_disposed || e.Category is not (UserPreferenceCategory.Desktop or UserPreferenceCategory.General)) return;
        ScheduleDebouncedRefresh(280);
    }

    private void ScheduleDebouncedRefresh(int delayMs)
    {
        try
        {
            _debounceTimer?.Change(delayMs, System.Threading.Timeout.Infinite);
        }
        catch
        {
            // Ignore timer disposed race
        }
    }

    public void RefreshNow() => RefreshNow(notifyWallpaperChanged: false);

    private void RefreshNow(bool notifyWallpaperChanged)
    {
        if (_disposed) return;

        WallpaperPalette next = ExtractPaletteSafe();
        bool changed;
        lock (_lock)
        {
            changed = !next.Equals(_current);
            if (changed) _current = next;
        }

        if ((changed || notifyWallpaperChanged) && !_disposed)
        {
            _dispatcher.BeginInvoke(() =>
            {
                if (_disposed) return;
                if (notifyWallpaperChanged) WallpaperChanged?.Invoke();
                if (changed) PaletteChanged?.Invoke();
            });
        }
    }

    private static WallpaperPalette ExtractPaletteSafe()
    {
        try
        {
            string? path = ResolveWallpaperPath();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return WallpaperPalette.Empty;

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var raw = System.Drawing.Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);
            using var thumb = new Bitmap(48, 27);
            using (var g = Graphics.FromImage(thumb))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                g.DrawImage(raw, 0, 0, 48, 27);
            }

            double sumR = 0, sumG = 0, sumB = 0, sumW = 0;
            double topR = 0, topG = 0, topB = 0, topW = 0;
            double botR = 0, botG = 0, botB = 0, botW = 0;
            for (int y = 0; y < 27; y++)
            {
                for (int x = 0; x < 48; x++)
                {
                    var px = thumb.GetPixel(x, y);
                    RgbToHsl(px.R, px.G, px.B, out _, out double s, out double l);
                    // Favor mid-brightness colorful pixels over pure black corners or blown-out sky
                    double lumWeight = 1.0 - Math.Abs(l - 0.50) * 1.6;
                    if (lumWeight <= 0.05) continue;
                    double w = lumWeight * (0.25 + s * 2.4);
                    sumR += px.R * w;
                    sumG += px.G * w;
                    sumB += px.B * w;
                    sumW += w;
                    if (y < 14)
                    {
                        topR += px.R * w;
                        topG += px.G * w;
                        topB += px.B * w;
                        topW += w;
                    }
                    else
                    {
                        botR += px.R * w;
                        botG += px.G * w;
                        botB += px.B * w;
                        botW += w;
                    }
                }
            }

            if (sumW <= 0.01) return WallpaperPalette.Empty;

            byte domR = (byte)Math.Clamp(Math.Round(sumR / sumW), 0, 255);
            byte domG = (byte)Math.Clamp(Math.Round(sumG / sumW), 0, 255);
            byte domB = (byte)Math.Clamp(Math.Round(sumB / sumW), 0, 255);
            Color dominant = Color.FromRgb(domR, domG, domB);

            Color deepTopColor = topW > 0.01
                ? Color.FromRgb(
                    (byte)Math.Clamp(Math.Round(topR / topW), 0, 255),
                    (byte)Math.Clamp(Math.Round(topG / topW), 0, 255),
                    (byte)Math.Clamp(Math.Round(topB / topW), 0, 255))
                : dominant;

            Color liftedBotColor = botW > 0.01
                ? Color.FromRgb(
                    (byte)Math.Clamp(Math.Round(botR / botW), 0, 255),
                    (byte)Math.Clamp(Math.Round(botG / botW), 0, 255),
                    (byte)Math.Clamp(Math.Round(botB / botW), 0, 255))
                : dominant;

            RgbToHsl(domR, domG, domB, out double hue, out double sat, out double domL);
            bool monochrome = sat < 0.08;

            double colorDist = Math.Sqrt(
                Math.Pow(deepTopColor.R - liftedBotColor.R, 2) +
                Math.Pow(deepTopColor.G - liftedBotColor.G, 2) +
                Math.Pow(deepTopColor.B - liftedBotColor.B, 2));
            if (colorDist < 34.0)
            {
                double shiftedHue = (hue + 22.0 / 360.0) % 1.0;
                liftedBotColor = HslToRgb(
                    shiftedHue,
                    Math.Clamp(sat * 1.18, monochrome ? 0.04 : 0.35, 0.85),
                    Math.Clamp(domL + 0.12, 0.38, 0.72));
            }

            Color accentDark = monochrome
                ? Color.FromRgb(96, 205, 255)
                : HslToRgb(hue, Math.Clamp(sat * 1.25, 0.55, 0.85), 0.65);

            Color accentLight = monochrome
                ? Color.FromRgb(0, 103, 192)
                : HslToRgb(hue, Math.Clamp(sat * 1.25, 0.60, 0.85), 0.40);

            return new WallpaperPalette(
                HasPalette: true,
                Dominant: dominant,
                AccentDark: accentDark,
                AccentLight: accentLight,
                SurfaceDarkTop: Blend(Color.FromArgb(0xFC, 0x13, 0x15, 0x1A), deepTopColor, 0.09),
                SurfaceDarkMid: Blend(Color.FromArgb(0xFA, 0x1C, 0x1E, 0x25), dominant, 0.17),
                SurfaceDarkBot: Blend(Color.FromArgb(0xF6, 0x29, 0x2C, 0x36), liftedBotColor, 0.29),
                SurfaceLightTop: Blend(Color.FromArgb(0xFC, 0xF6, 0xF7, 0xFA), deepTopColor, 0.05),
                SurfaceLightMid: Blend(Color.FromArgb(0xFA, 0xEC, 0xEF, 0xF5), dominant, 0.12),
                SurfaceLightBot: Blend(Color.FromArgb(0xF7, 0xDF, 0xE5, 0xF0), liftedBotColor, 0.20),
                GlassDark: Blend(Color.FromArgb(236, 28, 30, 36), dominant, 0.17),
                GlassFooterDark: Blend(Color.FromArgb(242, 20, 21, 26), liftedBotColor, 0.18),
                GlassLight: Blend(Color.FromArgb(244, 244, 245, 248), dominant, 0.12),
                GlassFooterLight: Blend(Color.FromArgb(246, 232, 236, 243), liftedBotColor, 0.12),
                IslandBorder: Color.FromArgb(44, accentDark.R, accentDark.G, accentDark.B));
        }
        catch
        {
            return WallpaperPalette.Empty;
        }
    }

    private static string? ResolveWallpaperPath()
    {
        var sb = new StringBuilder(512);
        if (Win32Native.SystemParametersInfo(Win32Native.SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0))
        {
            string p = sb.ToString().Trim();
            if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
        }

        string transcoded = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
        return File.Exists(transcoded) ? transcoded : null;
    }

    private static Color Blend(Color baseColor, Color tint, double ratio)
    {
        double inv = 1.0 - ratio;
        return Color.FromArgb(
            baseColor.A,
            (byte)Math.Clamp(Math.Round(baseColor.R * inv + tint.R * ratio), 0, 255),
            (byte)Math.Clamp(Math.Round(baseColor.G * inv + tint.G * ratio), 0, 255),
            (byte)Math.Clamp(Math.Round(baseColor.B * inv + tint.B * ratio), 0, 255));
    }

    private static void RgbToHsl(byte rByte, byte gByte, byte bByte, out double h, out double s, out double l)
    {
        double r = rByte / 255.0;
        double g = gByte / 255.0;
        double b = bByte / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        l = (max + min) / 2.0;

        if (Math.Abs(max - min) < 0.0001)
        {
            h = 0;
            s = 0;
            return;
        }

        double d = max - min;
        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);

        if (Math.Abs(max - r) < 0.0001) h = ((g - b) / d + (g < b ? 6.0 : 0.0)) / 6.0;
        else if (Math.Abs(max - g) < 0.0001) h = ((b - r) / d + 2.0) / 6.0;
        else h = ((r - g) / d + 4.0) / 6.0;
    }

    private static Color HslToRgb(double h, double s, double l)
    {
        if (s <= 0.0001)
        {
            byte gray = (byte)Math.Clamp(Math.Round(l * 255.0), 0, 255);
            return Color.FromRgb(gray, gray, gray);
        }

        double q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
        double p = 2.0 * l - q;
        double r = HueToChannel(p, q, h + 1.0 / 3.0);
        double g = HueToChannel(p, q, h);
        double b = HueToChannel(p, q, h - 1.0 / 3.0);
        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round(r * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(g * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(b * 255.0), 0, 255));
    }

    private static double HueToChannel(double p, double q, double t)
    {
        if (t < 0) t += 1;
        if (t > 1) t -= 1;
        if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
        if (t < 1.0 / 2.0) return q;
        if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
        return p;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        if (_themesWatcher != null)
        {
            _themesWatcher.EnableRaisingEvents = false;
            _themesWatcher.Changed -= OnThemesFileChanged;
            _themesWatcher.Created -= OnThemesFileChanged;
            _themesWatcher.Renamed -= OnThemesFileChanged;
            _themesWatcher.Dispose();
            _themesWatcher = null;
        }
        _debounceTimer?.Dispose();
        _debounceTimer = null;
    }
}
