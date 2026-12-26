using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SertachUI.Services;
using SertachUI.Widgets;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using Point = System.Windows.Point;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;

namespace SertachUI.Windows;

/// <summary>
/// Live declarative JSON Custom Widget Studio.
/// Provides a real-time debounced native WPF preview, starter templates, variable chips,
/// live validation, and JSON import/export with zero WebView2 overhead.
/// </summary>
public partial class CustomWidgetStudioWindow : Window
{
    private static readonly string[] QuickVariables =
    [
        "{{time.HH:mm}}",
        "{{date.short}}",
        "{{cpu}}",
        "{{ram}}",
        "{{battery}}",
        "{{net.down}}",
        "{{wifi.ssid}}",
        "{{weather.temp}}",
        "{{media.title}}",
        "{{api.data.amount}}",
    ];

    private static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Segoe UI");

    private readonly ShellController _controller;
    private readonly string? _editingId;
    private readonly DispatcherTimer _previewDebounce;
    private readonly DispatcherTimer _previewClockTimer;
    private bool _isDark;
    private Color _accent;

    private IWidgetView? _previewView;
    private CustomWidgetDefinition? _validDef;
    private bool _isClosing;
    private bool _disposed;

    public bool SavedAny { get; private set; }

    internal CustomWidgetStudioWindow(ShellController controller, CustomWidgetDefinition? existing = null)
    {
        _controller = controller;
        _editingId = existing?.Id;
        InitializeComponent();

        _isDark = _controller.ResolveEffectiveDarkTheme();
        _accent = _controller.TryGetWallpaperAccent(_isDark, out var wpAcc)
            ? wpAcc
            : (_isDark ? Color.FromRgb(96, 205, 255) : Color.FromRgb(0, 103, 192));

        _previewDebounce = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(140),
        };
        _previewDebounce.Tick += (_, _) =>
        {
            _previewDebounce.Stop();
            RebuildPreviewFromEditor();
        };

        _previewClockTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _previewClockTimer.Tick += (_, _) =>
        {
            if (_disposed || _previewView == null || !_previewView.NeedsSecondTick)
            {
                _previewClockTimer.Stop();
                return;
            }
            _previewView.TickClock(DateTime.Now);
        };

        CenterOnTargetMonitor();
        ApplyThemeAndLabels();
        BuildTemplatePills();
        BuildVariableChips();

        if (existing != null && !string.IsNullOrWhiteSpace(existing.RawJson))
        {
            CodeEditor.Text = existing.RawJson;
        }
        else
        {
            CodeEditor.Text = CustomWidgetStore.GetStarterTemplates()[0].Json;
        }

        ContentRendered += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_disposed || _isClosing) return;
            SpringMotion.AnimateFrom(this, "studio.op", 0.0, 1.0, SpringPreset.SmoothFadeIn,
                v => StudioFrame.Opacity = Math.Clamp(v, 0.0, 1.0));
            SpringMotion.AnimateFrom(this, "studio.sc", 0.95, 1.0, SpringPreset.SmoothPanelOpen with { Precision = 0.002 }, v =>
            {
                StudioScale.ScaleX = v;
                StudioScale.ScaleY = v;
            });
            SpringMotion.AnimateFrom(this, "studio.y", 12.0, 0.0, SpringPreset.SmoothPanelOpen,
                v => StudioSlide.Y = v);
        }));

        PreviewKeyDown += OnStudioKeyDown;
        Closing += (_, _) =>
        {
            _disposed = true;
            _previewDebounce.Stop();
            _previewClockTimer.Stop();
            DisposePreview();
            SpringMotion.CancelByOwner(this);
        };
    }

    private void CenterOnTargetMonitor()
    {
        var mon = MonitorService.GetTargetMonitor();
        Left = mon.DipLeft + Math.Max(0, (mon.DipWidth - Width) / 2.0);
        Top = mon.DipTop + Math.Max(0, (mon.DipHeight - Height) / 2.0);
    }

    private SolidColorBrush PrimaryBrush() => new(_isDark ? Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xF0, 0x11, 0x18, 0x27));
    private SolidColorBrush SecondaryBrush() => new(_isDark ? Color.FromArgb(0xB4, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x9E, 0x11, 0x18, 0x27));
    private SolidColorBrush SubtleFill() => new(_isDark ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0E, 0x00, 0x00, 0x00));
    private SolidColorBrush SubtleHover() => new(_isDark ? Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x18, 0x00, 0x00, 0x00));
    private SolidColorBrush SubtleBorder() => new(_isDark ? Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0x00, 0x00, 0x00));

    private void ApplyThemeAndLabels()
    {
        FlowDirection = Loc.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;

        if (_controller.TryGetWallpaperShellGradient(_isDark, out var wpGrad))
        {
            ShellSurface.Background = wpGrad;
        }
        else
        {
            ShellSurface.Background = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(_isDark ? Color.FromArgb(0xFC, 0x15, 0x16, 0x1B) : Color.FromArgb(0xFC, 0xF5, 0xF6, 0xF9), 0.0),
                    new(_isDark ? Color.FromArgb(0xFB, 0x1B, 0x1D, 0x24) : Color.FromArgb(0xFB, 0xEB, 0xEE, 0xF3), 1.0),
                },
                new Point(0, 0), new Point(0, 1));
        }

        ShellSurface.BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1E, 0x00, 0x00, 0x00));
        ShellShadowBorder.Background = new SolidColorBrush(_isDark ? Color.FromArgb(0xF2, 0x14, 0x15, 0x1A) : Color.FromArgb(0xF6, 0xF3, 0xF4, 0xF7));
        Resources["StudioScrollThumbBrush"] = new SolidColorBrush(_isDark ? Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x38, 0x0F, 0x17, 0x2A));
        Title = Loc.T("customWidget.studioTitle");
        TitleText.Text = Loc.T("customWidget.studioTitle");
        TitleText.Foreground = PrimaryBrush();

        ImportBtn.Background = SubtleFill();
        ImportBtnText.Text = Loc.T("customWidget.importBtn");
        ImportBtnText.Foreground = PrimaryBrush();
        ExportBtn.Background = SubtleFill();
        ExportBtnText.Text = Loc.T("customWidget.exportBtn");
        ExportBtnText.Foreground = PrimaryBrush();
        AttachHover(ImportBtn);
        AttachHover(ExportBtn);

        CloseGlyph.Foreground = SecondaryBrush();

        EditorSurface.Background = new SolidColorBrush(_isDark ? Color.FromArgb(0x90, 0x0C, 0x0D, 0x12) : Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF));
        EditorSurface.BorderBrush = SubtleBorder();
        CodeEditor.Foreground = PrimaryBrush();
        CodeEditor.CaretBrush = new SolidColorBrush(_accent);

        PreviewLabel.Text = Loc.T("customWidget.previewLabel");
        PreviewLabel.Foreground = SecondaryBrush();
        PreviewStage.Background = new SolidColorBrush(_isDark ? Color.FromArgb(0x66, 0x0A, 0x0C, 0x10) : Color.FromArgb(0x12, 0x0F, 0x17, 0x2A));
        PreviewStage.BorderBrush = SubtleBorder();

        VariablesLabel.Text = Loc.T("customWidget.variablesLabel");
        VariablesLabel.Foreground = SecondaryBrush();

        FooterBar.BorderBrush = SubtleBorder();
        CancelBtn.Background = Brushes.Transparent;
        CancelBtnText.Text = Loc.T("customWidget.cancelBtn");
        CancelBtnText.Foreground = SecondaryBrush();
        AttachHover(CancelBtn, transparentRest: true);

        SaveBtn.Background = SubtleFill();
        SaveBtnText.Text = Loc.T("customWidget.saveBtn");
        SaveBtnText.Foreground = PrimaryBrush();
        AttachHover(SaveBtn);

        SaveAndAddBtn.Background = new SolidColorBrush(_accent);
        SaveAndAddBtnText.Text = Loc.T("customWidget.saveAndAddBtn");
        SaveAndAddBtnText.Foreground = new SolidColorBrush(_isDark ? Color.FromRgb(10, 18, 26) : Colors.White);
    }

    private void BuildTemplatePills()
    {
        TemplatesHost.Children.Clear();
        var templates = CustomWidgetStore.GetStarterTemplates();
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["atelier"] = Loc.T("customWidget.templateAtelier"),
            ["clock"] = Loc.T("customWidget.templateClock"),
            ["api"] = Loc.T("customWidget.templateApi"),
            ["system"] = Loc.T("customWidget.templateSystem"),
            ["shortcuts"] = Loc.T("customWidget.templateShortcuts"),
        };

        foreach (var (key, json) in templates)
        {
            string label = labels.GetValueOrDefault(key, key);
            string jsonCopy = json;
            var pill = new Border
            {
                Height = 26,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 6, 0),
                Background = SubtleFill(),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = label,
                    FontFamily = UiFont,
                    FontSize = 11.2,
                    FontWeight = FontWeights.Medium,
                    Foreground = SecondaryBrush(),
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            AttachHover(pill);
            pill.MouseLeftButtonDown += SwallowDown;
            pill.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                CodeEditor.Text = jsonCopy;
            };
            TemplatesHost.Children.Add(pill);
        }
    }

    private void BuildVariableChips()
    {
        VariablesHost.Children.Clear();
        foreach (string v in QuickVariables)
        {
            string token = v;
            var chip = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 3, 7, 3),
                Margin = new Thickness(0, 0, 5, 5),
                Background = SubtleFill(),
                BorderThickness = new Thickness(1),
                BorderBrush = SubtleBorder(),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = token,
                    FontFamily = MonoFont,
                    FontSize = 10,
                    Foreground = SecondaryBrush(),
                },
            };
            AttachHover(chip);
            chip.MouseLeftButtonDown += SwallowDown;
            chip.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                int idx = CodeEditor.CaretIndex;
                CodeEditor.Text = CodeEditor.Text.Insert(idx, token);
                CodeEditor.CaretIndex = idx + token.Length;
                CodeEditor.Focus();
            };
            VariablesHost.Children.Add(chip);
        }
    }

    private void AttachHover(Border b, bool transparentRest = false)
    {
        var rest = transparentRest ? Brushes.Transparent : SubtleFill();
        var hover = SubtleHover();
        b.MouseEnter += (_, _) => b.Background = hover;
        b.MouseLeave += (_, _) => b.Background = rest;
    }

    private void CodeEditor_TextChanged(object sender, TextChangedEventArgs e)
    {
        _previewDebounce.Stop();
        _previewDebounce.Start();
    }

    public void RefreshTheme()
    {
        if (_disposed) return;
        _isDark = _controller.ResolveEffectiveDarkTheme();
        _accent = _controller.TryGetWallpaperAccent(_isDark, out var wpAcc)
            ? wpAcc
            : (_isDark ? Color.FromRgb(96, 205, 255) : Color.FromRgb(0, 103, 192));
        ApplyThemeAndLabels();
        BuildTemplatePills();
        BuildVariableChips();
        RebuildPreviewFromEditor();
    }

    private void RebuildPreviewFromEditor()
    {
        if (_disposed) return;
        string raw = CodeEditor.Text ?? string.Empty;

        if (!CustomWidgetStore.TryParseJson(raw, out var def, out string? error) || def == null)
        {
            _validDef = null;
            StatusBar.Background = new SolidColorBrush(Color.FromArgb(0x22, 0xEF, 0x44, 0x44));
            StatusText.Foreground = new SolidColorBrush(_isDark ? Color.FromRgb(248, 113, 113) : Color.FromRgb(220, 38, 38));
            StatusText.Text = error ?? "Invalid JSON.";
            SaveBtn.Opacity = 0.45;
            SaveAndAddBtn.Opacity = 0.45;
            return;
        }

        if (!string.IsNullOrWhiteSpace(_editingId))
        {
            def.Id = _editingId;
        }

        _validDef = def;
        StatusBar.Background = new SolidColorBrush(Color.FromArgb(_isDark ? (byte)0x1C : (byte)0x18, 0x10, 0xB9, 0x81));
        StatusText.Foreground = new SolidColorBrush(_isDark ? Color.FromRgb(52, 211, 153) : Color.FromRgb(5, 150, 105));
        StatusText.Text = $"{Loc.T("customWidget.validJson")} · {def.Size?.Replace('x', '×')}";
        SaveBtn.Opacity = 1.0;
        SaveAndAddBtn.Opacity = 1.0;

        DisposePreview();
        try
        {
            _previewView = new CustomJsonWidgetView(def, _controller, isPreview: true);
            PreviewViewbox.Child = _previewView.Root;
            if (_previewView.NeedsSecondTick)
            {
                _previewClockTimer.Start();
            }
        }
        catch (Exception ex)
        {
            _validDef = null;
            StatusBar.Background = new SolidColorBrush(Color.FromArgb(0x22, 0xEF, 0x44, 0x44));
            StatusText.Foreground = new SolidColorBrush(_isDark ? Color.FromRgb(248, 113, 113) : Color.FromRgb(220, 38, 38));
            StatusText.Text = ex.Message;
        }
    }

    private void DisposePreview()
    {
        _previewClockTimer.Stop();
        PreviewViewbox.Child = null;
        if (_previewView != null)
        {
            try { _previewView.Dispose(); } catch { }
            _previewView = null;
        }
    }

    private void SaveInternal(bool addToDesktop)
    {
        RebuildPreviewFromEditor();
        if (_validDef == null) return;
        _controller.SaveCustomWidget(_validDef, CodeEditor.Text, addToDesktop, allowOverwriteExisting: _editingId != null);
        SavedAny = true;
        CloseWithAnimation();
    }

    private void CloseWithAnimation()
    {
        if (_isClosing) return;
        _isClosing = true;
        SpringMotion.Animate(this, "studio.op", StudioFrame.Opacity, 0.0, SpringPreset.SmoothFadeOut,
            v => StudioFrame.Opacity = Math.Clamp(v, 0.0, 1.0));
        SpringMotion.Animate(this, "studio.sc", StudioScale.ScaleX, 0.96, SpringPreset.SmoothPanelRetreat with { Precision = 0.002 }, v =>
        {
            StudioScale.ScaleX = v;
            StudioScale.ScaleY = v;
        });
        SpringMotion.Animate(this, "studio.y", StudioSlide.Y, 10.0, SpringPreset.SmoothPanelRetreat,
            v => StudioSlide.Y = v, () => { try { Close(); } catch { } });
    }

    private void HeaderBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        try { DragMove(); } catch { }
    }

    private void SwallowDown(object sender, MouseButtonEventArgs e) => e.Handled = true;
    private void CloseBtn_MouseEnter(object sender, MouseEventArgs e) => CloseBtn.Background = new SolidColorBrush(Color.FromArgb(0x2E, 0xEF, 0x44, 0x44));
    private void CloseBtn_MouseLeave(object sender, MouseEventArgs e) => CloseBtn.Background = Brushes.Transparent;
    private void CloseBtn_Click(object sender, MouseButtonEventArgs e) { e.Handled = true; CloseWithAnimation(); }
    private void CancelBtn_Click(object sender, MouseButtonEventArgs e) { e.Handled = true; CloseWithAnimation(); }
    private void SaveBtn_Click(object sender, MouseButtonEventArgs e) { e.Handled = true; SaveInternal(addToDesktop: false); }
    private void SaveAndAddBtn_Click(object sender, MouseButtonEventArgs e) { e.Handled = true; SaveInternal(addToDesktop: true); }

    private void ImportBtn_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var dlg = new OpenFileDialog
        {
            Filter = "JSON Widget (*.json)|*.json|All files (*.*)|*.*",
            InitialDirectory = _controller.CustomWidgets.WidgetsDirectory,
        };
        if (dlg.ShowDialog(this) == true)
        {
            try
            {
                var fi = new FileInfo(dlg.FileName);
                if (fi.Length > CustomWidgetStore.MaxJsonBytes)
                {
                    StatusBar.Background = new SolidColorBrush(Color.FromArgb(0x22, 0xEF, 0x44, 0x44));
                    StatusText.Foreground = new SolidColorBrush(_isDark ? Color.FromRgb(248, 113, 113) : Color.FromRgb(220, 38, 38));
                    StatusText.Text = $"JSON exceeds maximum allowed size ({CustomWidgetStore.MaxJsonBytes / 1024} KB).";
                    return;
                }
                CodeEditor.Text = File.ReadAllText(dlg.FileName, Encoding.UTF8);
            }
            catch { }
        }
    }

    private void ExportBtn_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var dlg = new SaveFileDialog
        {
            Filter = "JSON Widget (*.json)|*.json",
            FileName = "custom-widget.json",
            InitialDirectory = _controller.CustomWidgets.WidgetsDirectory,
        };
        if (dlg.ShowDialog(this) == true)
        {
            try
            {
                File.WriteAllText(dlg.FileName, CodeEditor.Text ?? string.Empty, new UTF8Encoding(false));
            }
            catch { }
        }
    }

    private void OnStudioKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseWithAnimation();
        }
        else if (e.Key == Key.S && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            SaveInternal(addToDesktop: false);
        }
    }
}
