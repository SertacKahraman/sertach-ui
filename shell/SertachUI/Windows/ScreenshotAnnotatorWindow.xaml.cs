using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using SertachUI.Services;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using Image = System.Windows.Controls.Image;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Path = System.Windows.Shapes.Path;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;
using TextBox = System.Windows.Controls.TextBox;

namespace SertachUI.Windows;

/// <summary>
/// Lazy on-demand native WPF screenshot quick annotator (Faz 4).
/// Maps pointer coordinates 1:1 to exact PNG pixels inside a Viewbox so exported annotations
/// preserve full native resolution with zero DPI blur or clipping.
/// </summary>
public partial class ScreenshotAnnotatorWindow : Window
{
    private enum ToolKind { Pen, Arrow, Rect, Highlight, Blur, Text }

    private static readonly Color[] PaletteColors =
    {
        Color.FromRgb(239, 68, 68),   // Red (default)
        Color.FromRgb(245, 158, 11),  // Amber
        Color.FromRgb(34, 197, 94),   // Green
        Color.FromRgb(56, 189, 248),  // Sky
        Color.FromRgb(255, 255, 255), // White
        Color.FromRgb(17, 24, 39),    // Charcoal
    };

    private static readonly double[] BaseThicknesses = { 3.0, 5.5, 9.5 };
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly ShellController _controller;
    private readonly ClipboardEntry _entry;
    private readonly List<UIElement> _undoStack = new();
    private readonly List<(ToolKind Kind, Border Pill, TextBlock Glyph)> _toolButtons = new();
    private readonly List<(Color Color, Border Outer)> _colorButtons = new();
    private readonly List<(int Index, Border Pill, Ellipse Dot)> _thicknessButtons = new();

    private ToolKind _activeTool = ToolKind.Pen;
    private Color _activeColor = PaletteColors[0];
    private int _thicknessIdx = 1;
    private double _strokeScale = 1.0;
    private int _pixelWidth = 1;
    private int _pixelHeight = 1;
    private bool _isDrawing;
    private bool _copiedClosing;
    private Point _drawStart;
    private UIElement? _activeShape;
    private Polyline? _activePolyline;
    private BitmapSource? _sourceBitmap;
    private TextBox? _activeTextBox;

    public bool IsLoadedOk { get; private set; }

    internal ScreenshotAnnotatorWindow(ShellController controller, ClipboardEntry entry)
    {
        _controller = controller;
        _entry = entry;
        InitializeComponent();

        ApplyChromeTheme();
        ApplyLocalizedLabels();
        BuildToolbarControls();
        LoadSourceImage();

        Closed += (_, _) =>
        {
            BaseImage.Source = null;
            _sourceBitmap = null;
            _activeTextBox = null;
            AnnotationCanvas.Children.Clear();
            _undoStack.Clear();
            _activeShape = null;
            _activePolyline = null;
        };
    }

    private void ApplyChromeTheme()
    {
        if (_controller.TryGetWallpaperShellGradient(true, out var wpGrad))
        {
            ChromeSurface.Background = wpGrad;
            return;
        }

        var grad = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(0xFC, 0x18, 0x19, 0x1D), 0.00),
                new(Color.FromArgb(0xFA, 0x1F, 0x20, 0x24), 0.55),
                new(Color.FromArgb(0xF6, 0x29, 0x2A, 0x30), 1.00),
            },
            new Point(0, 0),
            new Point(0, 1));
        grad.Freeze();
        ChromeSurface.Background = grad;
    }

    private void ApplyLocalizedLabels()
    {
        string title = Loc.T("screenshot.annotatorTitle");
        Title = title;
        TitleLabel.Text = title;
        SaveBtnText.Text = Loc.T("screenshot.save");
        CopyBtnText.Text = Loc.T("otp.copy");
        UndoBtn.ToolTip = $"{Loc.T("screenshot.undo")} (Ctrl+Z)";
        ClearBtn.ToolTip = Loc.T("screenshot.clear");
        SaveBtn.ToolTip = $"{Loc.T("screenshot.save")} (Ctrl+S)";
        CopyBtn.ToolTip = $"{Loc.T("otp.copy")} (Ctrl+C)";
    }

    private void BuildToolbarControls()
    {
        var tools = new (ToolKind Kind, string Glyph, string TipKey, string KeyHint)[]
        {
            (ToolKind.Pen, "\uEE56", "screenshot.toolPen", "1"),
            (ToolKind.Arrow, "\uE72A", "screenshot.toolArrow", "2"),
            (ToolKind.Rect, "\uE739", "screenshot.toolRect", "3"),
            (ToolKind.Highlight, "\uE7E6", "screenshot.toolHighlight", "4"),
            (ToolKind.Blur, "\uE80A", "screenshot.toolBlur", "5"),
            (ToolKind.Text, "\uE8D2", "screenshot.toolText", "6"),
        };

        foreach (var (kind, glyph, tipKey, keyHint) in tools)
        {
            var tb = new TextBlock
            {
                Text = glyph,
                FontFamily = IconFont,
                FontSize = 13,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var pill = new Border
            {
                Width = 32,
                Height = 30,
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(2, 0, 2, 0),
                Cursor = Cursors.Hand,
                ToolTip = $"{Loc.T(tipKey)} ({keyHint})",
                Child = tb,
            };
            ToolKind captured = kind;
            pill.MouseLeftButtonDown += (_, e) => e.Handled = true;
            pill.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                SelectTool(captured);
            };
            ToolsHost.Children.Add(pill);
            _toolButtons.Add((kind, pill, tb));
        }

        foreach (Color color in PaletteColors)
        {
            var swatch = new Ellipse
            {
                Width = 16,
                Height = 16,
                Fill = new SolidColorBrush(color),
                Stroke = new SolidColorBrush(Color.FromArgb(64, 255, 255, 255)),
                StrokeThickness = 1,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var outer = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Margin = new Thickness(2, 0, 2, 0),
                BorderThickness = new Thickness(1.5),
                Cursor = Cursors.Hand,
                Child = swatch,
            };
            Color captured = color;
            outer.MouseLeftButtonDown += (_, e) => e.Handled = true;
            outer.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                SelectColor(captured);
            };
            ColorsHost.Children.Add(outer);
            _colorButtons.Add((color, outer));
        }

        double[] dotSizes = { 5, 8, 12 };
        for (int i = 0; i < dotSizes.Length; i++)
        {
            var dot = new Ellipse
            {
                Width = dotSizes[i],
                Height = dotSizes[i],
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var pill = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(2, 0, 2, 0),
                Cursor = Cursors.Hand,
                Child = dot,
            };
            int capturedIdx = i;
            pill.MouseLeftButtonDown += (_, e) => e.Handled = true;
            pill.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                SelectThickness(capturedIdx);
            };
            ThicknessHost.Children.Add(pill);
            _thicknessButtons.Add((i, pill, dot));
        }

        SyncToolbarSelectionVisuals();
    }

    private void LoadSourceImage()
    {
        if (string.IsNullOrWhiteSpace(_entry.ImagePath) || !File.Exists(_entry.ImagePath))
        {
            IsLoadedOk = false;
            return;
        }

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(_entry.ImagePath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();

            _pixelWidth = Math.Max(1, bmp.PixelWidth);
            _pixelHeight = Math.Max(1, bmp.PixelHeight);
            _strokeScale = Math.Clamp(Math.Max(_pixelWidth, _pixelHeight) / 1000.0, 0.8, 3.0);

            ExportSurface.Width = _pixelWidth;
            ExportSurface.Height = _pixelHeight;
            AnnotationCanvas.Width = _pixelWidth;
            AnnotationCanvas.Height = _pixelHeight;
            BaseImage.Source = bmp;
            _sourceBitmap = bmp;
            DimBadgeText.Text = $"{_pixelWidth} \u00D7 {_pixelHeight}";

            var mon = MonitorService.GetTargetMonitor();
            double scaleX = Math.Max(0.5, mon.DpiScaleX);
            double scaleY = Math.Max(0.5, mon.DpiScaleY);
            double workLeft = mon.WorkingArea.Left / scaleX;
            double workTop = mon.WorkingArea.Top / scaleY;
            double workW = mon.WorkingArea.Width / scaleX;
            double workH = mon.WorkingArea.Height / scaleY;
            double maxW = workW * 0.84;
            double maxH = workH * 0.84;
            double targetW = Math.Clamp(_pixelWidth + 68, 720, Math.Max(720, maxW));
            double aspect = (double)_pixelHeight / _pixelWidth;
            double contentH = Math.Min((targetW - 68) * aspect, Math.Max(320, maxH - 128));
            double targetH = Math.Clamp(contentH + 128, 460, Math.Max(460, maxH));

            Width = targetW;
            Height = targetH;
            Left = workLeft + (workW - Width) / 2.0;
            Top = workTop + (workH - Height) / 2.0;
            IsLoadedOk = true;
        }
        catch (Exception ex)
        {
            ShellLogger.Error("ScreenshotAnnotatorWindow failed to load source image", ex);
            IsLoadedOk = false;
        }
    }

    private void SelectTool(ToolKind kind)
    {
        CommitActiveTextBox(cancel: false);
        _activeTool = kind;
        AnnotationCanvas.Cursor = kind == ToolKind.Text ? Cursors.IBeam : Cursors.Cross;
        SyncToolbarSelectionVisuals();
    }

    private void SelectColor(Color color)
    {
        _activeColor = color;
        if (_activeTextBox != null)
        {
            var brush = CreateActiveStrokeBrush(forceOpaque: true);
            _activeTextBox.Foreground = brush;
            _activeTextBox.CaretBrush = brush;
        }
        SyncToolbarSelectionVisuals();
    }

    private void SelectThickness(int idx)
    {
        _thicknessIdx = Math.Clamp(idx, 0, BaseThicknesses.Length - 1);
        if (_activeTextBox != null)
        {
            _activeTextBox.FontSize = CurrentTextFontSize;
        }
        SyncToolbarSelectionVisuals();
    }

    private void SyncToolbarSelectionVisuals()
    {
        foreach (var (kind, pill, glyph) in _toolButtons)
        {
            bool active = kind == _activeTool;
            pill.Background = active
                ? new SolidColorBrush(Color.FromRgb(56, 189, 248))
                : new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
            glyph.Foreground = active
                ? new SolidColorBrush(Color.FromRgb(10, 20, 28))
                : new SolidColorBrush(Color.FromArgb(230, 255, 255, 255));
        }

        foreach (var (color, outer) in _colorButtons)
        {
            bool active = color == _activeColor;
            outer.BorderBrush = active
                ? Brushes.White
                : Brushes.Transparent;
        }

        foreach (var (idx, pill, dot) in _thicknessButtons)
        {
            bool active = idx == _thicknessIdx;
            pill.Background = active
                ? new SolidColorBrush(Color.FromArgb(52, 255, 255, 255))
                : new SolidColorBrush(Color.FromArgb(16, 255, 255, 255));
            dot.Fill = active
                ? Brushes.White
                : new SolidColorBrush(Color.FromArgb(180, 255, 255, 255));
        }
    }

    // ─── Drawing Logic (Native Pixel Coordinate Space) ───────────────────────

    private double CurrentStrokeWidth =>
        BaseThicknesses[_thicknessIdx] * _strokeScale * (_activeTool == ToolKind.Highlight ? 3.2 : 1.0);

    private double CurrentTextFontSize =>
        (new[] { 18.0, 26.0, 38.0 })[_thicknessIdx] * _strokeScale;

    private SolidColorBrush CreateActiveStrokeBrush(bool forceOpaque = false)
    {
        var c = !forceOpaque && _activeTool == ToolKind.Highlight
            ? Color.FromArgb(110, _activeColor.R, _activeColor.G, _activeColor.B)
            : _activeColor;
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }

    private void Canvas_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;

        if (_activeTool == ToolKind.Text)
        {
            if (_activeTextBox != null)
            {
                CommitActiveTextBox(cancel: false);
                return;
            }
            BeginInlineTextBox(e.GetPosition(AnnotationCanvas));
            return;
        }

        if (_activeTextBox != null)
        {
            CommitActiveTextBox(cancel: false);
        }

        _isDrawing = true;
        _drawStart = e.GetPosition(AnnotationCanvas);
        AnnotationCanvas.CaptureMouse();

        var brush = CreateActiveStrokeBrush();
        double stroke = CurrentStrokeWidth;

        switch (_activeTool)
        {
            case ToolKind.Pen:
            case ToolKind.Highlight:
            {
                var poly = new Polyline
                {
                    Stroke = brush,
                    StrokeThickness = stroke,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Points = new PointCollection { _drawStart },
                };
                _activePolyline = poly;
                _activeShape = poly;
                AnnotationCanvas.Children.Add(poly);
                break;
            }
            case ToolKind.Rect:
            {
                var rect = new Rectangle
                {
                    Stroke = brush,
                    StrokeThickness = stroke,
                    RadiusX = stroke * 0.6,
                    RadiusY = stroke * 0.6,
                    Width = 1,
                    Height = 1,
                };
                Canvas.SetLeft(rect, _drawStart.X);
                Canvas.SetTop(rect, _drawStart.Y);
                _activeShape = rect;
                AnnotationCanvas.Children.Add(rect);
                break;
            }
            case ToolKind.Blur:
            {
                var preview = new Rectangle
                {
                    Stroke = new SolidColorBrush(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF)),
                    Fill = new SolidColorBrush(Color.FromArgb(0x2A, 0x00, 0x00, 0x00)),
                    StrokeDashArray = new DoubleCollection { 4, 3 },
                    StrokeThickness = Math.Max(1.5, 1.5 * _strokeScale),
                    Width = 1,
                    Height = 1,
                };
                Canvas.SetLeft(preview, _drawStart.X);
                Canvas.SetTop(preview, _drawStart.Y);
                _activeShape = preview;
                AnnotationCanvas.Children.Add(preview);
                break;
            }
            case ToolKind.Arrow:
            {
                var path = new Path
                {
                    Stroke = brush,
                    Fill = brush,
                    StrokeThickness = stroke,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Data = BuildArrowGeometry(_drawStart, _drawStart, stroke),
                };
                _activeShape = path;
                AnnotationCanvas.Children.Add(path);
                break;
            }
        }
    }

    private void Canvas_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDrawing || _activeShape == null) return;
        Point cur = e.GetPosition(AnnotationCanvas);
        cur.X = Math.Clamp(cur.X, 0, _pixelWidth);
        cur.Y = Math.Clamp(cur.Y, 0, _pixelHeight);

        switch (_activeTool)
        {
            case ToolKind.Pen:
            case ToolKind.Highlight:
                _activePolyline?.Points.Add(cur);
                break;
            case ToolKind.Rect or ToolKind.Blur when _activeShape is Rectangle rect:
                Canvas.SetLeft(rect, Math.Min(_drawStart.X, cur.X));
                Canvas.SetTop(rect, Math.Min(_drawStart.Y, cur.Y));
                rect.Width = Math.Abs(cur.X - _drawStart.X);
                rect.Height = Math.Abs(cur.Y - _drawStart.Y);
                break;
            case ToolKind.Arrow when _activeShape is Path path:
                path.Data = BuildArrowGeometry(_drawStart, cur, CurrentStrokeWidth);
                break;
        }
    }

    private void Canvas_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDrawing) return;
        FinishCurrentStroke();
    }

    private void Canvas_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_isDrawing) FinishCurrentStroke();
    }

    private void FinishCurrentStroke()
    {
        _isDrawing = false;
        if (AnnotationCanvas.IsMouseCaptured) AnnotationCanvas.ReleaseMouseCapture();

        if (_activeTool == ToolKind.Blur && _activeShape is Rectangle blurPreview)
        {
            int rx = Math.Clamp((int)Math.Floor(Canvas.GetLeft(blurPreview)), 0, Math.Max(0, _pixelWidth - 1));
            int ry = Math.Clamp((int)Math.Floor(Canvas.GetTop(blurPreview)), 0, Math.Max(0, _pixelHeight - 1));
            int rw = Math.Clamp((int)Math.Ceiling(blurPreview.Width), 0, _pixelWidth - rx);
            int rh = Math.Clamp((int)Math.Ceiling(blurPreview.Height), 0, _pixelHeight - ry);

            AnnotationCanvas.Children.Remove(blurPreview);
            if (rw >= 4 && rh >= 4 && _sourceBitmap != null)
            {
                Image? mosaic = BuildMosaicElement(rx, ry, rw, rh);
                if (mosaic != null)
                {
                    Canvas.SetLeft(mosaic, rx);
                    Canvas.SetTop(mosaic, ry);
                    AnnotationCanvas.Children.Add(mosaic);
                    _undoStack.Add(mosaic);
                }
            }

            _activeShape = null;
            _activePolyline = null;
            return;
        }

        if (_activeShape != null)
        {
            _undoStack.Add(_activeShape);
        }
        _activeShape = null;
        _activePolyline = null;
    }

    private Image? BuildMosaicElement(int rx, int ry, int rw, int rh)
    {
        if (_sourceBitmap == null) return null;
        try
        {
            var crop = new CroppedBitmap(_sourceBitmap, new Int32Rect(rx, ry, rw, rh));
            crop.Freeze();

            double block = (new[] { 8.0, 14.0, 22.0 })[_thicknessIdx] * _strokeScale;
            int smallW = Math.Max(2, (int)Math.Round(rw / block));
            int smallH = Math.Max(2, (int)Math.Round(rh / block));

            var downscaled = new RenderTargetBitmap(smallW, smallH, 96, 96, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.Fant);
            using (var dc = dv.RenderOpen())
            {
                dc.DrawImage(crop, new Rect(0, 0, smallW, smallH));
            }
            downscaled.Render(dv);
            downscaled.Freeze();

            var img = new Image
            {
                Source = downscaled,
                Width = rw,
                Height = rh,
                Stretch = Stretch.Fill,
                IsHitTestVisible = false,
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            return img;
        }
        catch
        {
            return null;
        }
    }

    private void BeginInlineTextBox(Point pos)
    {
        double fontSize = CurrentTextFontSize;
        double padX = 6 * _strokeScale;
        double padY = 2 * _strokeScale;
        double left = Math.Clamp(pos.X, 2, Math.Max(2, _pixelWidth - 120));
        double top = Math.Clamp(pos.Y - fontSize * 0.65, 2, Math.Max(2, _pixelHeight - fontSize - 16));
        var brush = CreateActiveStrokeBrush(forceOpaque: true);

        var tb = new TextBox
        {
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            FontSize = fontSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = brush,
            CaretBrush = brush,
            Background = new SolidColorBrush(Color.FromArgb(0x55, 0x00, 0x00, 0x00)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(Math.Max(1.0, _strokeScale)),
            Padding = new Thickness(padX, padY, padX, padY),
            MinWidth = Math.Min(160 * _strokeScale, Math.Max(60, _pixelWidth - left - 4)),
            MaxWidth = Math.Max(60, _pixelWidth - left - 4),
            TextWrapping = TextWrapping.NoWrap,
            AcceptsReturn = false,
        };

        Canvas.SetLeft(tb, left);
        Canvas.SetTop(tb, top);
        AnnotationCanvas.Children.Add(tb);
        _activeTextBox = tb;

        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                tb.Focus();
                Keyboard.Focus(tb);
            }
            catch { }
        });
    }

    private void CommitActiveTextBox(bool cancel = false)
    {
        TextBox? tb = _activeTextBox;
        if (tb == null) return;
        _activeTextBox = null;

        string text = tb.Text;
        double left = Canvas.GetLeft(tb) + tb.Padding.Left + tb.BorderThickness.Left;
        double top = Canvas.GetTop(tb) + tb.Padding.Top + tb.BorderThickness.Top;
        double fontSize = tb.FontSize;
        var foreground = tb.Foreground;
        double maxWidth = tb.MaxWidth;
        AnnotationCanvas.Children.Remove(tb);

        if (cancel || string.IsNullOrWhiteSpace(text)) return;

        bool isDarkInk = foreground is SolidColorBrush scb
            && (0.299 * scb.Color.R + 0.587 * scb.Color.G + 0.114 * scb.Color.B) < 90;

        var label = new TextBlock
        {
            Text = text,
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            FontSize = fontSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = foreground,
            MaxWidth = maxWidth,
            TextWrapping = TextWrapping.NoWrap,
            IsHitTestVisible = false,
            Effect = new DropShadowEffect
            {
                BlurRadius = 4 * _strokeScale,
                ShadowDepth = 1.2 * _strokeScale,
                Direction = 270,
                Opacity = isDarkInk ? 0.55 : 0.72,
                Color = isDarkInk ? Color.FromRgb(255, 255, 255) : Color.FromRgb(0, 0, 0),
            },
        };
        Canvas.SetLeft(label, left);
        Canvas.SetTop(label, top);
        AnnotationCanvas.Children.Add(label);
        _undoStack.Add(label);
    }

    private static Geometry BuildArrowGeometry(Point start, Point end, double stroke)
    {
        double dx = end.X - start.X;
        double dy = end.Y - start.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        var geo = new StreamGeometry();
        if (len < 2.0)
        {
            geo.Freeze();
            return geo;
        }

        double angle = Math.Atan2(dy, dx);
        double headLen = Math.Min(Math.Max(stroke * 4.2, 16.0), len * 0.55);
        double headWidth = headLen * 0.58;

        Point wing1 = new(
            end.X - headLen * Math.Cos(angle) + headWidth * Math.Sin(angle),
            end.Y - headLen * Math.Sin(angle) - headWidth * Math.Cos(angle));
        Point wing2 = new(
            end.X - headLen * Math.Cos(angle) - headWidth * Math.Sin(angle),
            end.Y - headLen * Math.Sin(angle) + headWidth * Math.Cos(angle));
        Point shaftEnd = new(
            end.X - (headLen * 0.62) * Math.Cos(angle),
            end.Y - (headLen * 0.62) * Math.Sin(angle));

        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(start, isFilled: false, isClosed: false);
            ctx.LineTo(shaftEnd, isStroked: true, isSmoothJoin: false);

            ctx.BeginFigure(end, isFilled: true, isClosed: true);
            ctx.LineTo(wing1, isStroked: true, isSmoothJoin: true);
            ctx.LineTo(wing2, isStroked: true, isSmoothJoin: true);
        }
        geo.Freeze();
        return geo;
    }

    // ─── Export (Native Resolution) ──────────────────────────────────────────

    private RenderTargetBitmap RenderAnnotatedBitmap()
    {
        var rtb = new RenderTargetBitmap(_pixelWidth, _pixelHeight, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var vb = new VisualBrush(ExportSurface)
            {
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
                Viewbox = new Rect(0, 0, _pixelWidth, _pixelHeight),
                ViewboxUnits = BrushMappingMode.Absolute,
            };
            dc.DrawRectangle(vb, null, new Rect(0, 0, _pixelWidth, _pixelHeight));
        }
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    private void UndoLast()
    {
        CommitActiveTextBox(cancel: false);
        if (_undoStack.Count == 0) return;
        UIElement last = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        AnnotationCanvas.Children.Remove(last);
    }

    private void ClearAll()
    {
        CommitActiveTextBox(cancel: true);
        _undoStack.Clear();
        AnnotationCanvas.Children.Clear();
    }

    private void SaveToDisk()
    {
        CommitActiveTextBox(cancel: false);
        try
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "PNG Image (*.png)|*.png",
                DefaultExt = ".png",
                FileName = $"screenshot_{DateTime.Now:yyyyMMdd_HHmmss}.png",
            };
            if (dlg.ShowDialog(this) != true) return;

            var rtb = RenderAnnotatedBitmap();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(dlg.FileName);
            encoder.Save(fs);
        }
        catch
        {
            // Ignore save failures cleanly
        }
    }

    private async void CopyAndClose()
    {
        if (_copiedClosing) return;
        _copiedClosing = true;

        try
        {
            CommitActiveTextBox(cancel: false);
            var rtb = RenderAnnotatedBitmap();
            _controller.ClipboardStash.SaveAnnotatedImage(rtb);

            CopyBtn.Background = new SolidColorBrush(Color.FromRgb(45, 212, 108));
            CopyBtnGlyph.Text = "\uE73E";
            CopyBtnGlyph.Foreground = Brushes.White;
            CopyBtnText.Text = Loc.T("screenshot.copied");
            CopyBtnText.Foreground = Brushes.White;

            await Task.Delay(280);
            Close();
        }
        catch (Exception ex)
        {
            _copiedClosing = false;
            ShellLogger.Error("ScreenshotAnnotatorWindow CopyAndClose failed", ex);
        }
    }

    // ─── Chrome & Keyboard Handlers ──────────────────────────────────────────

    private void HeaderBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        DependencyObject? cur = e.OriginalSource as DependencyObject;
        while (cur != null && !ReferenceEquals(cur, HeaderBar))
        {
            if (ReferenceEquals(cur, CloseBtn) || (cur is FrameworkElement fe && fe.Cursor == Cursors.Hand))
            {
                return;
            }
            cur = VisualTreeHelper.GetParent(cur);
        }
        try { DragMove(); } catch { }
    }

    private void Button_SwallowDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }

    private void CloseBtn_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        CloseBtn.Background = new SolidColorBrush(Color.FromArgb(0x38, 0xEF, 0x44, 0x44));
    }

    private void CloseBtn_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        CloseBtn.Background = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    }

    private void ToolbarGlassBtn_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is Border b)
            b.Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
    }

    private void ToolbarGlassBtn_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is Border b)
            b.Background = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    }

    private void UndoBtn_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        UndoLast();
    }

    private void ClearBtn_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ClearAll();
    }

    private void SaveBtn_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        SaveToDisk();
    }

    private void CopyBtn_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        CopyAndClose();
    }

    private void CloseBtn_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Close();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_activeTextBox != null)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CommitActiveTextBox(cancel: true);
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                CommitActiveTextBox(cancel: false);
            }
            return;
        }

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (ctrl && e.Key == Key.Z)
        {
            e.Handled = true;
            UndoLast();
        }
        else if (ctrl && e.Key == Key.S)
        {
            e.Handled = true;
            SaveToDisk();
        }
        else if ((ctrl && e.Key == Key.C) || e.Key == Key.Enter)
        {
            e.Handled = true;
            CopyAndClose();
        }
        else if (!ctrl)
        {
            switch (e.Key)
            {
                case Key.D1: SelectTool(ToolKind.Pen); break;
                case Key.D2: SelectTool(ToolKind.Arrow); break;
                case Key.D3: SelectTool(ToolKind.Rect); break;
                case Key.D4: SelectTool(ToolKind.Highlight); break;
                case Key.D5: SelectTool(ToolKind.Blur); break;
                case Key.D6: SelectTool(ToolKind.Text); break;
            }
        }
    }
}
