using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SertachUI.Models;
using SertachUI.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Colors = System.Windows.Media.Colors;
using Control = System.Windows.Controls.Control;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Path = System.Windows.Shapes.Path;
using Point = System.Windows.Point;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Widgets;

internal interface IWidgetView : IDisposable
{
    string WidgetId { get; }
    FrameworkElement Root { get; }
    bool NeedsSecondTick { get; }
    void TickClock(DateTime now);
    void OnSystemUpdated(SystemStatusDto sys);
    void OnTimerUpdated(TimerActivitySnapshot snap);
    void OnMediaUpdated(MediaSessionDto media, byte[]? thumbBytes, byte[]? siteIconBytes);
    void OnPhotosUpdated(IReadOnlyList<BitmapSource> photos);
    void OnLocaleOrSettingsUpdated();
}

internal sealed class RoundedCard : Grid
{
    private static readonly DropShadowEffect LightCardShadow = CreateFrozenCardShadow(0.24);
    private static readonly DropShadowEffect TranslucentCardShadow = CreateFrozenCardShadow(0.30);
    private static readonly DropShadowEffect DarkCardShadow = CreateFrozenCardShadow(0.36);

    private static DropShadowEffect CreateFrozenCardShadow(double opacity)
    {
        var s = new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 20,
            ShadowDepth = 6,
            Direction = 270,
            Opacity = opacity,
            RenderingBias = RenderingBias.Performance,
        };
        s.Freeze();
        return s;
    }

    private readonly Border _shadowLayer;
    private readonly Border _clipHost;
    private readonly Border _rimOverlay;

    public RoundedCard(
        double width,
        double height,
        Brush background,
        Brush? borderBrush = null,
        double cornerRadius = 26,
        bool lightShadow = false,
        bool isTranslucent = false)
    {
        Width = width;
        Height = height;
        SnapsToDevicePixels = true;

        var shadow = lightShadow ? LightCardShadow : (isTranslucent ? TranslucentCardShadow : DarkCardShadow);

        var clipGeom = WidgetVisualHelper.Freeze(
            new RectangleGeometry(new Rect(0, 0, width, height), cornerRadius, cornerRadius));

        // Separate sibling shadow behind content so text stays sharp vector and gradients/glass never muddy.
        // For translucent cards, clip a wrapper Grid with the exterior ring so zero dark fill shows through the glass.
        _shadowLayer = new Border
        {
            CornerRadius = new CornerRadius(cornerRadius),
            Background = isTranslucent ? WidgetVisualHelper.SolidAlpha(140, 0, 0, 0) : WidgetVisualHelper.Solid("#FF000000"),
            IsHitTestVisible = false,
            Effect = shadow,
        };

        UIElement shadowElement = _shadowLayer;
        if (isTranslucent)
        {
            var outerClip = WidgetVisualHelper.Freeze(new CombinedGeometry(
                GeometryCombineMode.Exclude,
                new RectangleGeometry(new Rect(-40, -40, width + 80, height + 80)),
                clipGeom));
            shadowElement = new Grid
            {
                IsHitTestVisible = false,
                Clip = outerClip,
                Children = { _shadowLayer },
            };
        }

        _clipHost = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(cornerRadius),
            Background = background,
            Clip = clipGeom,
        };
        if (!isTranslucent)
        {
            RenderOptions.SetClearTypeHint(_clipHost, ClearTypeHint.Enabled);
            TextOptions.SetTextFormattingMode(_clipHost, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(_clipHost, TextRenderingMode.ClearType);
        }

        // Top subtle specular bevel + crisp rim drawn OVER clipped children (like CSS inset box-shadow)
        _rimOverlay = new Border
        {
            CornerRadius = new CornerRadius(cornerRadius),
            BorderBrush = borderBrush ?? WidgetVisualHelper.MatteObsidianBorder,
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
        };

        Children.Add(shadowElement);
        Children.Add(_clipHost);
        Children.Add(_rimOverlay);
    }

    public new Brush Background
    {
        get => _clipHost.Background;
        set => _clipHost.Background = value;
    }

    public Brush BorderBrush
    {
        get => _rimOverlay.BorderBrush;
        set => _rimOverlay.BorderBrush = value;
    }

    public Thickness Padding
    {
        get => _clipHost.Padding;
        set => _clipHost.Padding = value;
    }

    public UIElement? Child
    {
        get => _clipHost.Child;
        set => _clipHost.Child = value;
    }
}

internal static class WidgetVisualHelper
{
    public const string NoDragTag = "no-drag";

    public static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");
    public static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Segoe UI");
    public static readonly FontFamily FluentIconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static readonly Brush MatteObsidianBrush = Freeze(new SolidColorBrush(Hex("#141519")));
    public static readonly Brush MatteObsidianBorder = Freeze(new SolidColorBrush(Color.FromArgb(19, 255, 255, 255)));
    public static readonly Brush MattePaperBrush = Freeze(new SolidColorBrush(Hex("#FBFBFC")));
    public static readonly Brush MattePaperBorder = Freeze(new SolidColorBrush(Color.FromArgb(22, 15, 23, 42)));

    private static readonly Dictionary<string, BitmapImage> DataUrlCache = new(StringComparer.Ordinal);
    private static readonly Queue<string> DataUrlOrder = new();
    private const int MaxDataUrlCache = 36;

    public static Color Hex(string hex)
    {
        return (Color)ColorConverter.ConvertFromString(hex);
    }

    public static SolidColorBrush Solid(string hex) => Freeze(new SolidColorBrush(Hex(hex)));

    public static SolidColorBrush SolidAlpha(byte a, byte r, byte g, byte b) =>
        Freeze(new SolidColorBrush(Color.FromArgb(a, r, g, b)));

    public static T Freeze<T>(T freezable) where T : Freezable
    {
        if (freezable.CanFreeze) freezable.Freeze();
        return freezable;
    }

    /// <summary>
    /// Accurately converts CSS linear-gradient(deg, ...) angle (0=up, 90=right, 180=down) to WPF LinearGradientBrush.
    /// </summary>
    public static LinearGradientBrush MakeAngleGradient(double cssDeg, params (double Offset, string Hex)[] stops)
    {
        double rad = cssDeg * Math.PI / 180.0;
        double dx = Math.Sin(rad);
        double dy = -Math.Cos(rad);
        var start = new Point(0.5 - dx * 0.5, 0.5 - dy * 0.5);
        var end = new Point(0.5 + dx * 0.5, 0.5 + dy * 0.5);
        var brush = new LinearGradientBrush
        {
            StartPoint = start,
            EndPoint = end,
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
        };
        foreach (var (offset, hex) in stops)
        {
            brush.GradientStops.Add(new GradientStop(Hex(hex), offset));
        }
        return Freeze(brush);
    }

    public static LinearGradientBrush MakeAngleGradientColors(double cssDeg, params (double Offset, Color Color)[] stops)
    {
        double rad = cssDeg * Math.PI / 180.0;
        double dx = Math.Sin(rad);
        double dy = -Math.Cos(rad);
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5 - dx * 0.5, 0.5 - dy * 0.5),
            EndPoint = new Point(0.5 + dx * 0.5, 0.5 + dy * 0.5),
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
        };
        foreach (var (offset, c) in stops)
        {
            brush.GradientStops.Add(new GradientStop(c, offset));
        }
        return Freeze(brush);
    }

    public static RoundedCard CreateCardShell(
        double width,
        double height,
        Brush background,
        Brush? borderBrush = null,
        double cornerRadius = 26,
        bool lightShadow = false,
        bool isTranslucent = false)
    {
        return new RoundedCard(width, height, background, borderBrush, cornerRadius, lightShadow, isTranslucent);
    }

    public static FrameworkElement CreateNavigationArrowIcon(double size = 9.5, Brush? fill = null)
    {
        var path = MakeVectorPath("M3,11 L21,2 L12,20 L10,13 Z", fill ?? SolidAlpha(235, 255, 255, 255));
        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Child = path,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 1, 0, 0),
        };
    }

    public static Border ClipRounded(double width, double height, double radius, UIElement child)
    {
        return new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(radius),
            ClipToBounds = true,
            Child = child,
        };
    }

    public static FrameworkElement MarkNoDrag(FrameworkElement el)
    {
        el.Tag = NoDragTag;
        return el;
    }

    public static bool IsInsideNoDragElement(DependencyObject? source, DependencyObject? stopAt)
    {
        var cur = source;
        while (cur != null && cur != stopAt)
        {
            if (cur is Button or System.Windows.Controls.TextBox or System.Windows.Controls.Primitives.TextBoxBase
                or System.Windows.Controls.Primitives.ScrollBar or System.Windows.Controls.Primitives.RepeatButton
                or System.Windows.Controls.Primitives.Thumb)
            {
                return true;
            }
            if (cur is FrameworkElement fe && Equals(fe.Tag, NoDragTag))
            {
                return true;
            }
            cur = (cur is Visual or System.Windows.Media.Media3D.Visual3D)
                ? VisualTreeHelper.GetParent(cur)
                : LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    public static Button CreatePlainButton(
        UIElement content,
        Action onClick,
        Brush? bg = null,
        Brush? hoverBg = null,
        Brush? borderBrush = null,
        double borderThickness = 0,
        CornerRadius? radius = null,
        Thickness? padding = null,
        double? width = null,
        double? height = null,
        string? toolTip = null)
    {
        var template = new ControlTemplate(typeof(Button));
        var bdFactory = new FrameworkElementFactory(typeof(Border), "bd");
        bdFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        bdFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        bdFactory.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        bdFactory.SetValue(Border.CornerRadiusProperty, radius ?? new CornerRadius(8));
        bdFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));

        var cpFactory = new FrameworkElementFactory(typeof(ContentPresenter));
        cpFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cpFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        bdFactory.AppendChild(cpFactory);
        template.VisualTree = bdFactory;

        if (hoverBg != null)
        {
            var trig = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            trig.Setters.Add(new Setter(Border.BackgroundProperty, hoverBg, "bd"));
            template.Triggers.Add(trig);
        }

        var pressedTrig = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
        pressedTrig.Setters.Add(new Setter(UIElement.OpacityProperty, 0.84, "bd"));
        template.Triggers.Add(pressedTrig);

        var btn = new Button
        {
            Content = content,
            Template = template,
            Background = bg ?? Brushes.Transparent,
            BorderBrush = borderBrush ?? Brushes.Transparent,
            BorderThickness = new Thickness(borderThickness),
            Padding = padding ?? new Thickness(0),
            Cursor = Cursors.Hand,
            Focusable = false,
            ToolTip = toolTip,
            Tag = NoDragTag,
        };
        if (width.HasValue) btn.Width = width.Value;
        if (height.HasValue) btn.Height = height.Value;
        btn.Click += (_, e) =>
        {
            e.Handled = true;
            onClick();
        };
        return btn;
    }

    public static TextBlock EnableTabularNums(TextBlock tb)
    {
        System.Windows.Documents.Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
        return tb;
    }

    private static System.Windows.Style? _slimScrollDarkStyle;
    private static System.Windows.Style? _slimScrollLightStyle;

    public static void ApplySlimScrollbarStyle(FrameworkElement target, bool dark)
    {
        var cached = dark ? _slimScrollDarkStyle : _slimScrollLightStyle;
        if (cached == null)
        {
            string thumbNormal = dark ? "#46FFFFFF" : "#4E78350F";
            string thumbHover = dark ? "#73FFFFFF" : "#7A78350F";
            string xaml = $@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
       xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
       TargetType='ScrollBar'>
  <Setter Property='OverridesDefaultStyle' Value='True'/>
  <Setter Property='Width' Value='4'/>
  <Setter Property='MinWidth' Value='4'/>
  <Setter Property='Background' Value='Transparent'/>
  <Setter Property='Margin' Value='0,2,1,2'/>
  <Setter Property='Template'>
    <Setter.Value>
      <ControlTemplate TargetType='ScrollBar'>
        <Grid Width='4' Background='Transparent'>
          <Track x:Name='PART_Track' IsDirectionReversed='True'>
            <Track.DecreaseRepeatButton>
              <RepeatButton Command='ScrollBar.PageUpCommand' Opacity='0' Focusable='False'>
                <RepeatButton.Template>
                  <ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate>
                </RepeatButton.Template>
              </RepeatButton>
            </Track.DecreaseRepeatButton>
            <Track.IncreaseRepeatButton>
              <RepeatButton Command='ScrollBar.PageDownCommand' Opacity='0' Focusable='False'>
                <RepeatButton.Template>
                  <ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate>
                </RepeatButton.Template>
              </RepeatButton>
            </Track.IncreaseRepeatButton>
            <Track.Thumb>
              <Thumb OverridesDefaultStyle='True'>
                <Thumb.Template>
                  <ControlTemplate TargetType='Thumb'>
                    <Border x:Name='tb' Background='{thumbNormal}' CornerRadius='2'/>
                    <ControlTemplate.Triggers>
                      <Trigger Property='IsMouseOver' Value='True'>
                        <Setter TargetName='tb' Property='Background' Value='{thumbHover}'/>
                      </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Thumb.Template>
              </Thumb>
            </Track.Thumb>
          </Track>
        </Grid>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>";
            cached = System.Windows.Markup.XamlReader.Parse(xaml) as System.Windows.Style;
            if (cached != null)
            {
                if (dark) _slimScrollDarkStyle = cached;
                else _slimScrollLightStyle = cached;
            }
        }
        if (cached != null)
        {
            target.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = cached;
        }
    }

    public static TextBlock MakeFluentGlyph(string glyph, double size, Brush foreground) => new()
    {
        Text = glyph,
        FontFamily = FluentIconFont,
        FontSize = size,
        Foreground = foreground,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        IsHitTestVisible = false,
    };

    public static Path MakeVectorPath(string data, Brush? fill, Brush? stroke = null, double strokeThickness = 0,
        PenLineCap cap = PenLineCap.Round, PenLineJoin join = PenLineJoin.Round)
    {
        return new Path
        {
            Data = Geometry.Parse(data),
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = strokeThickness,
            StrokeStartLineCap = cap,
            StrokeEndLineCap = cap,
            StrokeLineJoin = join,
            IsHitTestVisible = false,
        };
    }

    public static LinearGradientBrush ResolveWeatherBrush(int code, bool isDay)
    {
        if (!isDay)
        {
            return MakeAngleGradient(180, (0, "#0D1426"), (0.58, "#16223E"), (1, "#1E2E52"));
        }
        if ((code >= 51 && code <= 67) || code >= 80)
        {
            return MakeAngleGradient(180, (0, "#2A3C52"), (0.58, "#3A506B"), (1, "#4B6584"));
        }
        if (code is 3 or 45 or 48)
        {
            return MakeAngleGradient(180, (0, "#435D78"), (0.60, "#567391"), (1, "#6D8AA8"));
        }
        return MakeAngleGradient(180, (0, "#1761B8"), (0.58, "#277BD4"), (1, "#4A9DE5"));
    }

    public static BitmapImage? DecodeDataUrlToBitmap(string? dataUrl, int decodeWidth = 0)
    {
        if (string.IsNullOrWhiteSpace(dataUrl)) return null;
        string cacheKey = decodeWidth > 0 ? $"{decodeWidth}:{dataUrl}" : dataUrl;
        if (DataUrlCache.TryGetValue(cacheKey, out var cached)) return cached;

        const string prefix = "base64,";
        int idx = dataUrl.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;

        try
        {
            byte[] bytes = Convert.FromBase64String(dataUrl[(idx + prefix.Length)..]);
            var bmp = DecodeBytesToBitmap(bytes, decodeWidth);
            if (bmp == null) return null;

            DataUrlCache[cacheKey] = bmp;
            DataUrlOrder.Enqueue(cacheKey);
            while (DataUrlOrder.Count > MaxDataUrlCache)
            {
                DataUrlCache.Remove(DataUrlOrder.Dequeue());
            }
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public static BitmapImage? DecodeBytesToBitmap(byte[]? bytes, int decodeWidth = 0)
    {
        if (bytes == null || bytes.Length == 0) return null;
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public static (byte R, byte G, byte B) ParseHexRgb(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return (108, 82, 224);
        string clean = hex.Trim().TrimStart('#');
        if (clean.Length >= 6 &&
            byte.TryParse(clean[0..2], System.Globalization.NumberStyles.HexNumber, null, out byte r) &&
            byte.TryParse(clean[2..4], System.Globalization.NumberStyles.HexNumber, null, out byte g) &&
            byte.TryParse(clean[4..6], System.Globalization.NumberStyles.HexNumber, null, out byte b))
        {
            return (r, g, b);
        }
        return (108, 82, 224);
    }

    public static Border CreateMatteWeatherIcon(int code, bool isDay, double width = 30, double height = 26)
    {
        var cv = new Canvas { Width = 36, Height = 32 };
        bool isClear = code == 0;
        bool isPartly = code is 1 or 2;
        bool isRain = code is (>= 51 and <= 67) or (>= 80 and <= 82);
        bool isSnow = code is >= 71 and <= 77;
        bool isStorm = code >= 95;
        bool isFog = code is 45 or 48;

        var sunBrush = MakeAngleGradient(135, (0, "#FFE97D"), (1, "#FF9F0A"));
        var moonBrush = MakeAngleGradient(135, (0, "#F8FAFC"), (1, "#CBD5E1"));
        var cloudBrush = MakeAngleGradient(180, (0, "#FFFFFF"), (1, "#D7E3F1"));
        var darkCloudBrush = MakeAngleGradient(180, (0, "#E2E8F0"), (1, "#94A3B8"));

        if (isClear && isDay)
        {
            var halo = new Ellipse { Width = 21, Height = 21, Fill = SolidAlpha(62, 255, 214, 10) };
            Canvas.SetLeft(halo, 7.5); Canvas.SetTop(halo, 5.5);
            cv.Children.Add(halo);
            var sun = new Ellipse { Width = 15, Height = 15, Fill = sunBrush };
            Canvas.SetLeft(sun, 10.5); Canvas.SetTop(sun, 8.5);
            cv.Children.Add(sun);
        }
        else if (isClear && !isDay)
        {
            cv.Children.Add(MakeVectorPath("M18.5,6.5 A9.5,9.5 0 1,0 25.7,22.1 A8.2,8.2 0 0,1 18.5,6.5 Z", moonBrush));
            var star = new Ellipse { Width = 2.4, Height = 2.4, Fill = Solid("#FDE68A") };
            Canvas.SetLeft(star, 22.3); Canvas.SetTop(star, 8.3);
            cv.Children.Add(star);
        }
        else if (isPartly)
        {
            if (isDay)
            {
                var sun = new Ellipse { Width = 12, Height = 12, Fill = sunBrush };
                Canvas.SetLeft(sun, 17.5); Canvas.SetTop(sun, 5);
                cv.Children.Add(sun);
            }
            else
            {
                cv.Children.Add(MakeVectorPath("M24,5.8 A6,6 0 1,0 28.6,15.6 A5.2,5.2 0 0,1 24,5.8 Z", moonBrush));
            }
            cv.Children.Add(MakeVectorPath("M11,25 H25.5 A5,5 0 0,0 26,15 A7.2,7.2 0 0,0 11.8,13.5 A5.6,5.6 0 0,0 11,25 Z", cloudBrush));
        }
        else if (isFog)
        {
            cv.Children.Add(MakeVectorPath("M7,12 L27,12", null, SolidAlpha(230, 226, 232, 240), 2.1));
            cv.Children.Add(MakeVectorPath("M10,17 L30,17", null, SolidAlpha(192, 226, 232, 240), 2.1));
            cv.Children.Add(MakeVectorPath("M6,22 L25,22", null, SolidAlpha(148, 226, 232, 240), 2.1));
        }
        else
        {
            cv.Children.Add(MakeVectorPath(
                "M9.5,21 H26 A5,5 0 0,0 26.5,11 A7.4,7.4 0 0,0 12,9.5 A5.6,5.6 0 0,0 9.5,21 Z",
                isStorm || isRain ? darkCloudBrush : cloudBrush));
            if (isRain)
            {
                var dropBrush = Solid("#7DD3FC");
                cv.Children.Add(MakeVectorPath("M12.5,23.5 L11,27.5 M18,23.5 L16.5,28 M23.5,23.5 L22,27.5", null, dropBrush, 1.9));
            }
            if (isSnow)
            {
                foreach (var (cx, cy) in new[] { (12.5, 25.5), (18.0, 26.8), (23.5, 25.5) })
                {
                    var flake = new Ellipse { Width = 3, Height = 3, Fill = Brushes.White };
                    Canvas.SetLeft(flake, cx - 1.5); Canvas.SetTop(flake, cy - 1.5);
                    cv.Children.Add(flake);
                }
            }
            if (isStorm)
            {
                cv.Children.Add(MakeVectorPath("M19,21.5 L15.2,26.7 H18.3 L16.8,31 L22,25 H18.8 Z", Solid("#FCD34D")));
            }
        }

        return new Border
        {
            Width = width,
            Height = height,
            IsHitTestVisible = false,
            Child = new Viewbox { Stretch = Stretch.Uniform, Child = cv },
        };
    }

    public static System.Globalization.CultureInfo GetCurrentCulture() => Loc.Culture;

    public abstract class BaseWidgetView : IWidgetView
    {
        public abstract string WidgetId { get; }
        public FrameworkElement Root { get; protected set; } = null!;
        public virtual bool NeedsSecondTick => false;
        public virtual void TickClock(DateTime now) { }
        public virtual void OnSystemUpdated(SystemStatusDto sys) { }
        public virtual void OnTimerUpdated(TimerActivitySnapshot snap) { }
        public virtual void OnMediaUpdated(MediaSessionDto media, byte[]? thumbBytes, byte[]? siteIconBytes) { }
        public virtual void OnPhotosUpdated(IReadOnlyList<BitmapSource> photos) { }
        public virtual void OnLocaleOrSettingsUpdated() { }
        public virtual void Dispose() { }
    }
}
