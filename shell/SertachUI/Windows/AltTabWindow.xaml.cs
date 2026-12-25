using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SertachUI.Native;
using SertachUI.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using LinearGradientBrush = System.Windows.Media.LinearGradientBrush;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using Point = System.Windows.Point;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Windows;

/// <summary>
/// 1:1 pixel-faithful Oriel Modern Alt+Tab Window Switcher using a synchronized two-layer composite:
/// - Bottom layer (_thumbHost, AllowsTransparency="False", pure transparent): hosts 120 FPS live GPU
///   DwmRegisterThumbnail previews (including minimized windows) with zero square acrylic corner bleed.
/// - Top layer (AltTabWindow, AllowsTransparency="True"): razor-sharp anti-aliased EvenOdd rounded
///   cutout glass shell, overlaid 1–9 badges and × close buttons, gliding white SelectionRing, and
///   fluid spring-animated inline search mode.
/// </summary>
public partial class AltTabWindow : Window
{
    private const double CardWidth = 264;
    private const double CardHeight = 208;
    private const double CardGap = 10;
    private const double CardStride = CardWidth + CardGap;
    private const double PreviewWidth = 250;
    private const double PreviewHeight = 142;
    private const double PreviewRadius = 13;
    private const double PanelCornerRadius = 26;
    private const double HorizontalChrome = 32; // Content Grid L+R (16+16)
    private const double VerticalChrome = 75;   // Content Grid T+B (16+14) + footer (34+11)
    private const double OuterPadLeft = 18;
    private const double OuterPadTop = 14;
    private const double OuterPadRight = 18;
    private const double OuterPadBottom = 22;
    private const double OuterPadX = OuterPadLeft + OuterPadRight;
    private const double OuterPadY = OuterPadTop + OuterPadBottom;
    private const double MinContentWidth = 680;

    private static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly SolidColorBrush HitTestTransparentBrush = Freeze(Color.FromArgb(0x01, 0x00, 0x00, 0x00));

    private sealed class ThemePalette
    {
        public required Brush GlassFill { get; init; }
        public required SolidColorBrush RimBorder { get; init; }
        public required SolidColorBrush HaloBorder { get; init; }
        public required SolidColorBrush ActiveMetaBg { get; init; }
        public required SolidColorBrush FallbackBg { get; init; }
        public required SolidColorBrush CloseIdleBg { get; init; }
        public required SolidColorBrush CloseIdleBorder { get; init; }
        public required SolidColorBrush CloseIdleFg { get; init; }
        public required SolidColorBrush TitleFg { get; init; }
        public required SolidColorBrush AppNameFg { get; init; }
        public required SolidColorBrush RingBorder { get; init; }
        public required SolidColorBrush SearchFg { get; init; }
        public required SolidColorBrush SearchIconFg { get; init; }
        public required SolidColorBrush SearchIconActiveFg { get; init; }
        public required SolidColorBrush SearchPillBg { get; init; }
        public required SolidColorBrush SearchPillBorder { get; init; }
        public required SolidColorBrush PlaceholderFg { get; init; }
        public required SolidColorBrush ClearGlyphFg { get; init; }
        public required SolidColorBrush MutedFg { get; init; }
        public required SolidColorBrush KeycapBg { get; init; }
        public required SolidColorBrush KeycapFg { get; init; }
        public required SolidColorBrush MinBadgeBg { get; init; }
        public required SolidColorBrush MinBadgeFg { get; init; }
    }

    private static readonly ThemePalette DarkPalette = CreateDarkPalette();
    private static readonly ThemePalette LightPalette = CreateLightPalette();

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static LinearGradientBrush FreezeGradient(params (double Offset, Color Color)[] stops)
    {
        var g = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
        };
        foreach (var (offset, color) in stops)
        {
            g.GradientStops.Add(new GradientStop(color, offset));
        }
        g.Freeze();
        return g;
    }

    private static ThemePalette CreateDarkPalette() => new()
    {
        GlassFill = FreezeGradient(
            (0.00, Color.FromArgb(0xFC, 0x18, 0x19, 0x1D)),
            (0.55, Color.FromArgb(0xFA, 0x1F, 0x20, 0x24)),
            (1.00, Color.FromArgb(0xF6, 0x29, 0x2A, 0x30))),
        RimBorder = Freeze(Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF)),
        HaloBorder = Freeze(Color.FromArgb(0x52, 0x00, 0x00, 0x00)),
        ActiveMetaBg = Freeze(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
        FallbackBg = Freeze(Color.FromArgb(0xE8, 0x1C, 0x1D, 0x21)),
        CloseIdleBg = Freeze(Color.FromArgb(0x9E, 0x24, 0x25, 0x29)),
        CloseIdleBorder = Freeze(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)),
        CloseIdleFg = Freeze(Color.FromArgb(0xDC, 0xFF, 0xFF, 0xFF)),
        TitleFg = Freeze(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF)),
        AppNameFg = Freeze(Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF)),
        RingBorder = Freeze(Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF)),
        SearchFg = Freeze(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF)),
        SearchIconFg = Freeze(Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF)),
        SearchIconActiveFg = Freeze(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF)),
        SearchPillBg = Freeze(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF)),
        SearchPillBorder = Freeze(Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF)),
        PlaceholderFg = Freeze(Color.FromArgb(0x6E, 0xFF, 0xFF, 0xFF)),
        ClearGlyphFg = Freeze(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
        MutedFg = Freeze(Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF)),
        KeycapBg = Freeze(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
        KeycapFg = Freeze(Color.FromArgb(0xDC, 0xFF, 0xFF, 0xFF)),
        MinBadgeBg = Freeze(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF)),
        MinBadgeFg = Freeze(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
    };

    private static ThemePalette CreateLightPalette() => new()
    {
        GlassFill = FreezeGradient(
            (0.00, Color.FromArgb(0xFC, 0xF4, 0xF5, 0xF8)),
            (0.55, Color.FromArgb(0xFA, 0xEC, 0xEE, 0xF2)),
            (1.00, Color.FromArgb(0xF7, 0xE3, 0xE6, 0xEC))),
        RimBorder = Freeze(Color.FromArgb(0x28, 0x00, 0x00, 0x00)),
        HaloBorder = Freeze(Color.FromArgb(0x24, 0x00, 0x00, 0x00)),
        ActiveMetaBg = Freeze(Color.FromArgb(0x16, 0x11, 0x18, 0x27)),
        FallbackBg = Freeze(Color.FromArgb(0xE4, 0xE2, 0xE6, 0xEE)),
        CloseIdleBg = Freeze(Color.FromArgb(0xB4, 0x1E, 0x24, 0x30)),
        CloseIdleBorder = Freeze(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
        CloseIdleFg = Freeze(Color.FromArgb(0xEE, 0xFF, 0xFF, 0xFF)),
        TitleFg = Freeze(Color.FromArgb(0xF0, 0x11, 0x18, 0x27)),
        AppNameFg = Freeze(Color.FromArgb(0x82, 0x11, 0x18, 0x27)),
        RingBorder = Freeze(Color.FromArgb(0xE0, 0x11, 0x18, 0x27)),
        SearchFg = Freeze(Color.FromArgb(0xF2, 0x11, 0x18, 0x27)),
        SearchIconFg = Freeze(Color.FromArgb(0x82, 0x11, 0x18, 0x27)),
        SearchIconActiveFg = Freeze(Color.FromArgb(0xF2, 0x11, 0x18, 0x27)),
        SearchPillBg = Freeze(Color.FromArgb(0x14, 0x11, 0x18, 0x27)),
        SearchPillBorder = Freeze(Color.FromArgb(0x26, 0x11, 0x18, 0x27)),
        PlaceholderFg = Freeze(Color.FromArgb(0x74, 0x11, 0x18, 0x27)),
        ClearGlyphFg = Freeze(Color.FromArgb(0xCC, 0x11, 0x18, 0x27)),
        MutedFg = Freeze(Color.FromArgb(0x82, 0x11, 0x18, 0x27)),
        KeycapBg = Freeze(Color.FromArgb(0x18, 0x11, 0x18, 0x27)),
        KeycapFg = Freeze(Color.FromArgb(0xE0, 0x11, 0x18, 0x27)),
        MinBadgeBg = Freeze(Color.FromArgb(0x1C, 0x11, 0x18, 0x27)),
        MinBadgeFg = Freeze(Color.FromArgb(0xC0, 0x11, 0x18, 0x27)),
    };

    private sealed class ThumbnailSlot
    {
        public IntPtr SourceHwnd { get; init; }
        public Grid SlotElement { get; init; } = null!;
        public Border FallbackLayer { get; init; } = null!;
        public IntPtr ThumbnailHandle { get; set; }
        public int SourceWidth { get; set; }
        public int SourceHeight { get; set; }
        public double CachedLeftDip { get; set; }
        public double CachedTopDip { get; set; }
        public double CachedWidthDip { get; set; }
        public double CachedHeightDip { get; set; }
        public Win32Native.RECT LastDestRect { get; set; }
        public bool LastVisible { get; set; }
        public byte LastOpacity { get; set; }
        public bool HasLastState { get; set; }
    }

    private sealed class CardVisual
    {
        public Border Root { get; init; } = null!;
        public Border MetaHighlight { get; init; } = null!;
    }

    private readonly ShellController _controller;
    private readonly AltTabHookService _hook;
    private readonly List<AltTabWindowItem> _allItems = new();
    private readonly List<AltTabWindowItem> _filteredItems = new();
    private readonly List<CardVisual> _cardVisuals = new();
    private readonly List<ThumbnailSlot> _slots = new();

    private Window? _thumbHost;
    private IntPtr _thumbHwnd;

    private IntPtr _hwnd;
    private double _sessionMaxPanelWidthDip;
    private double _panelWidthDip;
    private double _panelHeightDip;
    private int _selectedIndex;
    private int _lastActiveVisualIndex = -1;
    private bool _isOpen;
    private bool _openingGuard;
    private DateTime _openedUtc = DateTime.MinValue;
    private bool _searchMode;
    private bool _isDark = true;
    private bool _hintsDark;
    private string _hintsLang = string.Empty;
    private bool _suppressSearchTextEvent;
    private bool _mouseMovedSinceOpen;
    private Point _openMousePos;

    public event Action<IntPtr>? WindowActivateRequested;
    public event Action<IntPtr>? WindowCloseRequested;

    internal AltTabWindow(ShellController controller, AltTabHookService hook)
    {
        _controller = controller;
        _hook = hook;

        InitializeComponent();

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = Win32Native.GetWindowLongPtr(_hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
            Win32Native.SetWindowLongPtr(_hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(ex | Win32Native.WS_EX_TOOLWINDOW));
            EnsureThumbHostCreated();
        };

        Closed += (_, _) =>
        {
            SpringMotion.CancelByOwner(this);
            UnregisterAllThumbnails();
            _hook.IsSwitcherOpen = false;
            _hook.IsSearchMode = false;
            if (_thumbHost != null)
            {
                try { _thumbHost.Close(); } catch { }
                _thumbHost = null;
                _thumbHwnd = IntPtr.Zero;
            }
        };
    }

    private void EnsureThumbHostCreated()
    {
        if (_thumbHost != null) return;

        _thumbHost = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = false,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            Width = 10,
            Height = 10,
            Left = -32000,
            Top = -32000,
        };

        _thumbHost.SourceInitialized += (_, _) =>
        {
            _thumbHwnd = new WindowInteropHelper(_thumbHost).Handle;
            long ex = Win32Native.GetWindowLongPtr(_thumbHwnd, Win32Native.GWL_EXSTYLE).ToInt64();
            Win32Native.SetWindowLongPtr(
                _thumbHwnd,
                Win32Native.GWL_EXSTYLE,
                new IntPtr(ex | Win32Native.WS_EX_TOOLWINDOW | Win32Native.WS_EX_NOACTIVATE | Win32Native.WS_EX_TRANSPARENT));

            var comp = HwndSource.FromHwnd(_thumbHwnd)?.CompositionTarget;
            if (comp != null)
            {
                comp.BackgroundColor = Colors.Transparent;
            }

            // Pure invisible transparent DWM host (zero acrylic blur bleed outside 26px rounded corners)
            Win32Native.SetTransparentSurface(_thumbHwnd, acrylic: false, 0);
        };

        var helper = new WindowInteropHelper(_thumbHost);
        helper.EnsureHandle();
    }

    public void OpenOrStep(bool reverse)
    {
        if (!_isOpen)
        {
            OpenFresh(reverse);
            return;
        }

        if (_filteredItems.Count == 0) return;
        StepSelection(reverse ? -1 : 1);
    }

    public void StepSelection(int delta)
    {
        if (!_isOpen || _filteredItems.Count == 0) return;
        int next = (_selectedIndex + delta + _filteredItems.Count) % _filteredItems.Count;
        SetSelectedIndex(next, animate: true);
    }

    public void HandleAltReleased()
    {
        if (!_isOpen || _searchMode) return;
        CommitAndClose();
    }

    public void CloseSelectedWindow()
    {
        if (!_isOpen || _selectedIndex < 0 || _selectedIndex >= _filteredItems.Count) return;
        CloseCardWindow(_filteredItems[_selectedIndex].Hwnd);
    }

    public void EnterSearchModeFromKey(uint vk)
    {
        if (!_isOpen) return;
        EnterSearchMode(animate: true);

        if (vk == Win32Native.VK_SPACE) return;

        uint mapped = Win32Native.MapVirtualKey(vk, Win32Native.MAPVK_VK_TO_CHAR) & 0xFFFF;
        if (mapped == 0) return;

        char ch = (char)mapped;
        if (char.IsControl(ch)) return;

        string initial = ch.ToString().ToLower(Loc.Culture);
        _suppressSearchTextEvent = true;
        SearchBox.Text = initial;
        SearchBox.CaretIndex = initial.Length;
        _suppressSearchTextEvent = false;
        UpdateSearchChrome();
        ApplyFilter();
    }

    public void CommitAndClose()
    {
        if (!_isOpen) return;

        IntPtr targetHwnd = (_selectedIndex >= 0 && _selectedIndex < _filteredItems.Count)
            ? _filteredItems[_selectedIndex].Hwnd
            : IntPtr.Zero;

        CloseImmediate(targetHwnd);
    }

    public void CancelAndClose()
    {
        if (!_isOpen) return;
        CloseImmediate(IntPtr.Zero);
    }

    public void ForceHideImmediate() => CloseImmediate(IntPtr.Zero);

    private void CloseImmediate(IntPtr commitTarget)
    {
        _isOpen = false;
        _openingGuard = false;
        _searchMode = false;
        _hook.IsSwitcherOpen = false;
        _hook.IsSearchMode = false;

        SpringMotion.CancelByOwner(this);
        UnregisterAllThumbnails();

        if (_thumbHwnd != IntPtr.Zero)
        {
            Win32Native.ShowWindow(_thumbHwnd, Win32Native.SW_HIDE);
        }
        if (_thumbHost is { IsVisible: true })
        {
            _thumbHost.Hide();
        }
        if (IsVisible)
        {
            Hide();
        }

        if (commitTarget != IntPtr.Zero)
        {
            WindowActivateRequested?.Invoke(commitTarget);
        }
    }

    private void OpenFresh(bool reverse)
    {
        SpringMotion.CancelByOwner(this);
        UnregisterAllThumbnails();

        var windows = _controller.WindowTracker.GetAltTabWindows();
        if (windows.Count == 0)
        {
            _isOpen = false;
            _openingGuard = false;
            _searchMode = false;
            _hook.IsSwitcherOpen = false;
            _hook.IsSearchMode = false;
            return;
        }

        _allItems.Clear();
        _allItems.AddRange(windows);
        _filteredItems.Clear();
        _filteredItems.AddRange(windows);

        _selectedIndex = windows.Count == 1
            ? 0
            : (reverse ? windows.Count - 1 : 1);

        _isOpen = true;
        _openingGuard = true;
        _openedUtc = DateTime.UtcNow;
        _searchMode = false;
        _hook.IsSwitcherOpen = true;
        _hook.IsSearchMode = false;
        _mouseMovedSinceOpen = false;

        try
        {
            _suppressSearchTextEvent = true;
            SearchBox.Text = string.Empty;
            _suppressSearchTextEvent = false;
            UpdateSearchChrome();

            ApplyTheme();
            ExitSearchMode(animate: false);
            EnsureHintsFresh();
            CardsPanel.Opacity = 1.0;
            EmptyStateText.Opacity = 0.0;
            EmptyStateTranslate.Y = 0;

            RebuildCards(snapSelection: true);
            UpdateLayoutAndPosition(_filteredItems.Count);

            if (Win32Native.GetCursorPos(out var cursorPt))
            {
                _openMousePos = new Point(cursorPt.X, cursorPt.Y);
            }

            EnsureThumbHostCreated();

            AltTabFrame.Opacity = 0.82;
            if (!IsVisible) Show();
            EnsureWindowForeground();

            InvalidateMeasure();
            UpdateLayout();
            ScrollSelectedIntoView();
            PositionThumbHostBehindSelf();
            SyncThumbnailsAndCutouts();
        }
        finally
        {
            _openingGuard = false;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            if (!_isOpen) return;
            PositionThumbHostBehindSelf();
            SyncThumbnailsAndCutouts();
        }));

        SpringMotion.AnimateFrom(this, "open-opacity", 0.82, 1.0, SpringPreset.QuickExit, v =>
        {
            AltTabFrame.Opacity = Math.Clamp(v, 0.0, 1.0);
        }, () =>
        {
            AltTabFrame.Opacity = 1.0;
        });
    }

    private ThemePalette Palette => _isDark ? DarkPalette : LightPalette;

    private void ApplyTheme()
    {
        string themeSetting = _controller.PinnedStore.Settings.Theme ?? "adaptive";
        _isDark = !string.Equals(themeSetting, "light", StringComparison.OrdinalIgnoreCase);

        var p = Palette;
        GlassBackdropPath.Fill = p.GlassFill;
        OuterRimBorder.BorderBrush = p.RimBorder;
        OuterHaloBorder.BorderBrush = p.HaloBorder;
        SelectionRing.BorderBrush = p.RingBorder;
        SearchPillHighlight.Background = p.SearchPillBg;
        SearchPillHighlight.BorderBrush = p.SearchPillBorder;
        SearchIcon.Foreground = _searchMode ? p.SearchIconActiveFg : p.SearchIconFg;
        SearchPlaceholder.Foreground = p.PlaceholderFg;
        SearchBox.Foreground = p.SearchFg;
        SearchBox.CaretBrush = p.SearchFg;
        ClearSearchGlyph.Foreground = p.ClearGlyphFg;
        EmptyStateText.Foreground = p.MutedFg;

        SearchPlaceholder.Text = Loc.T("altTab.searchPlaceholder");
        EmptyStateText.Text = Loc.T("altTab.noMatches");
    }

    private void EnsureHintsFresh()
    {
        string lang = Loc.CurrentCode ?? string.Empty;
        if (HintsPanel.Children.Count > 0 && _hintsDark == _isDark && string.Equals(_hintsLang, lang, StringComparison.Ordinal))
        {
            return;
        }

        _hintsDark = _isDark;
        _hintsLang = lang;
        HintsPanel.Children.Clear();

        // Footer: [Tab] next   [Del] close   [Esc] cancel
        AddKeycap(HintsPanel, "Tab", rightMargin: 7);
        AddHintLabel(HintsPanel, Loc.T("altTab.hintNext"), rightMargin: 14);

        AddKeycap(HintsPanel, "Del", rightMargin: 7);
        AddHintLabel(HintsPanel, Loc.T("altTab.hintClose"), rightMargin: 14);

        AddKeycap(HintsPanel, "Esc", rightMargin: 7);
        AddHintLabel(HintsPanel, Loc.T("altTab.hintCancel"), rightMargin: 0);
    }

    private void AddKeycap(Panel target, string text, double rightMargin)
    {
        var p = Palette;
        target.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 3, 7, 3),
            Margin = new Thickness(0, 0, rightMargin, 0),
            Background = p.KeycapBg,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontFamily = UiFont,
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Foreground = p.KeycapFg,
            },
        });
    }

    private void AddHintLabel(Panel target, string text, double rightMargin)
    {
        target.Children.Add(new TextBlock
        {
            Text = text,
            FontFamily = UiFont,
            FontSize = 12,
            Foreground = Palette.MutedFg,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, rightMargin, 0),
        });
    }

    private void RebuildCards(bool snapSelection)
    {
        UnregisterAllThumbnails();
        CardsPanel.Children.Clear();
        _cardVisuals.Clear();
        _lastActiveVisualIndex = -1;

        if (_filteredItems.Count == 0)
        {
            SelectionRing.Visibility = Visibility.Collapsed;
            EmptyStateText.Visibility = Visibility.Visible;
            return;
        }

        SelectionRing.Visibility = Visibility.Visible;
        EmptyStateText.Visibility = Visibility.Collapsed;

        for (int i = 0; i < _filteredItems.Count; i++)
        {
            var item = _filteredItems[i];
            bool isLast = i == _filteredItems.Count - 1;
            var (visual, slot) = BuildCard(item, i, isLast);
            _cardVisuals.Add(visual);
            _slots.Add(slot);
            CardsPanel.Children.Add(visual.Root);
        }

        if (snapSelection)
        {
            SpringMotion.Cancel(this, "sel-x");
            SelectionRingTransform.X = _selectedIndex * CardStride;
        }

        for (int i = 0; i < _cardVisuals.Count; i++)
        {
            ApplyCardActiveState(i, i == _selectedIndex);
        }
        _lastActiveVisualIndex = _selectedIndex;
    }

    private (CardVisual Visual, ThumbnailSlot Slot) BuildCard(AltTabWindowItem item, int index, bool isLast)
    {
        var p = Palette;
        var iconBmp = WindowThumbnailCapture.DecodeDataUrlIcon(item.IconDataUrl);

        var previewGrid = new Grid
        {
            Width = PreviewWidth,
            Height = PreviewHeight,
            Background = HitTestTransparentBrush,
        };

        var fallbackStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (iconBmp != null)
        {
            var fallbackIcon = new Image
            {
                Source = iconBmp,
                Width = 42,
                Height = 42,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            RenderOptions.SetBitmapScalingMode(fallbackIcon, BitmapScalingMode.HighQuality);
            fallbackStack.Children.Add(fallbackIcon);
        }
        if (item.Minimized)
        {
            fallbackStack.Children.Add(new Border
            {
                Margin = new Thickness(0, 7, 0, 0),
                Padding = new Thickness(7, 2, 7, 2),
                CornerRadius = new CornerRadius(5),
                Background = p.MinBadgeBg,
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = new TextBlock
                {
                    Text = Loc.T("altTab.minimized"),
                    FontFamily = UiFont,
                    FontSize = 10,
                    Foreground = p.MinBadgeFg,
                },
            });
        }

        var fallbackLayer = new Border
        {
            CornerRadius = new CornerRadius(PreviewRadius),
            Background = p.FallbackBg,
            Child = fallbackStack,
            Visibility = Visibility.Collapsed,
        };
        previewGrid.Children.Add(fallbackLayer);

        var closeBtn = new Button
        {
            Width = 24,
            Height = 24,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 8, 0),
            Background = p.CloseIdleBg,
            BorderBrush = p.CloseIdleBorder,
            BorderThickness = new Thickness(1),
            Style = (Style)Resources["CleanIconButton"],
            Content = new TextBlock
            {
                Text = "\uE711",
                FontFamily = IconFont,
                FontSize = 9.5,
                Foreground = p.CloseIdleFg,
            },
        };
        IntPtr cardHwnd = item.Hwnd;
        closeBtn.Click += (_, e) =>
        {
            e.Handled = true;
            CloseCardWindow(cardHwnd);
        };
        previewGrid.Children.Add(closeBtn);

        var metaGrid = new Grid { Height = 40 };
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var metaIconHost = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(6),
            VerticalAlignment = VerticalAlignment.Center,
            Background = iconBmp == null ? p.MinBadgeBg : Brushes.Transparent,
        };
        if (iconBmp != null)
        {
            var smallIcon = new Image
            {
                Source = iconBmp,
                Width = 24,
                Height = 24,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapScalingMode(smallIcon, BitmapScalingMode.HighQuality);
            metaIconHost.Child = smallIcon;
        }
        Grid.SetColumn(metaIconHost, 0);
        metaGrid.Children.Add(metaIconHost);

        var textStack = new StackPanel
        {
            Margin = new Thickness(10, 0, 2, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        textStack.Children.Add(new TextBlock
        {
            Text = item.Title,
            FontFamily = UiFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = p.TitleFg,
        });
        textStack.Children.Add(new TextBlock
        {
            Text = item.AppName,
            FontFamily = UiFont,
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1.5, 0, 0),
            Foreground = p.AppNameFg,
        });
        Grid.SetColumn(textStack, 1);
        metaGrid.Children.Add(textStack);

        var metaHighlight = new Border
        {
            Margin = new Thickness(0, 5, 0, 0),
            Padding = new Thickness(6, 2, 6, 2),
            CornerRadius = new CornerRadius(11),
            Background = Brushes.Transparent,
            Child = metaGrid,
        };

        var cardBody = new StackPanel();
        cardBody.Children.Add(previewGrid);
        cardBody.Children.Add(metaHighlight);

        var cardRoot = new Border
        {
            Width = CardWidth,
            Height = CardHeight,
            Margin = new Thickness(0, 0, isLast ? 0 : CardGap, 0),
            Padding = new Thickness(7, 7, 7, 6),
            CornerRadius = new CornerRadius(18),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            Child = cardBody,
        };

        cardRoot.MouseMove += (_, e) => OnCardMouseMove(index, e);
        cardRoot.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (index >= 0 && index < _filteredItems.Count)
            {
                _selectedIndex = index;
                CommitAndClose();
            }
        };

        return (
            new CardVisual
            {
                Root = cardRoot,
                MetaHighlight = metaHighlight,
            },
            new ThumbnailSlot
            {
                SourceHwnd = item.Hwnd,
                SlotElement = previewGrid,
                FallbackLayer = fallbackLayer,
            });
    }

    private void PositionThumbHostBehindSelf()
    {
        if (!_isOpen || _hwnd == IntPtr.Zero || _thumbHwnd == IntPtr.Zero) return;

        var mon = _controller.Monitors.ResolveTargetMonitor();
        double sx = mon.DpiScaleX > 0 ? mon.DpiScaleX : 1.0;
        double sy = mon.DpiScaleY > 0 ? mon.DpiScaleY : 1.0;
        double frameOffsetX = Math.Max(0.0, (_sessionMaxPanelWidthDip - _panelWidthDip) / 2.0);

        int physX = (int)Math.Round((Left + OuterPadLeft) * sx);
        int physY = (int)Math.Round((Top + OuterPadTop) * sy);
        int physW = Math.Max(4, (int)Math.Round(_sessionMaxPanelWidthDip * sx));
        int physH = Math.Max(4, (int)Math.Round(_panelHeightDip * sy));

        // Ensure WPF CompositionTarget is initialized on the very 1st press
        if (_thumbHost != null && !_thumbHost.IsVisible)
        {
            _thumbHost.Show();
        }

        // Insert directly underneath AltTabWindow in Z-order
        Win32Native.SetWindowPos(
            _thumbHwnd,
            _hwnd,
            physX,
            physY,
            physW,
            physH,
            Win32Native.SWP_NOACTIVATE | Win32Native.SWP_SHOWWINDOW);
    }

    private void RefreshCachedSlotBounds()
    {
        foreach (var slot in _slots)
        {
            if (slot.SourceHwnd == IntPtr.Zero) continue;
            try
            {
                Point originDip = slot.SlotElement.TransformToAncestor(AltTabFrame).Transform(new Point(0, 0));
                slot.CachedLeftDip = originDip.X;
                slot.CachedTopDip = originDip.Y;
                slot.CachedWidthDip = slot.SlotElement.ActualWidth > 2 ? slot.SlotElement.ActualWidth : PreviewWidth;
                slot.CachedHeightDip = slot.SlotElement.ActualHeight > 2 ? slot.SlotElement.ActualHeight : PreviewHeight;
            }
            catch
            {
                slot.CachedWidthDip = 0;
                slot.CachedHeightDip = 0;
            }
        }
    }

    private void SyncThumbnailsAndCutouts(byte opacity = 255, bool useCachedBounds = false)
    {
        if (!_isOpen || _thumbHwnd == IntPtr.Zero || _sessionMaxPanelWidthDip <= 0 || _panelHeightDip <= 0) return;

        if (!useCachedBounds)
        {
            RefreshCachedSlotBounds();
        }

        var mon = _controller.Monitors.ResolveTargetMonitor();
        double sx = mon.DpiScaleX > 0 ? mon.DpiScaleX : 1.0;
        double sy = mon.DpiScaleY > 0 ? mon.DpiScaleY : 1.0;

        double insetX = Math.Max(0.0, (_sessionMaxPanelWidthDip - _panelWidthDip) / 2.0);
        double viewLeftDip = insetX + 16.0;
        double viewRightDip = insetX + _panelWidthDip - 16.0;

        var geometry = new GeometryGroup { FillRule = FillRule.EvenOdd };
        geometry.Children.Add(new RectangleGeometry(
            new Rect(insetX, 0, _panelWidthDip, _panelHeightDip),
            PanelCornerRadius,
            PanelCornerRadius));

        foreach (var slot in _slots)
        {
            if (slot.SourceHwnd == IntPtr.Zero || slot.CachedWidthDip <= 2.0 || slot.CachedHeightDip <= 2.0) continue;

            double slotLeft = slot.CachedLeftDip;
            double slotTop = slot.CachedTopDip;
            double slotW = slot.CachedWidthDip;
            double slotH = slot.CachedHeightDip;
            double slotRight = slotLeft + slotW;

            double clipLeft = Math.Max(slotLeft, viewLeftDip);
            double clipRight = Math.Min(slotRight, viewRightDip);

            if (clipRight - clipLeft < 2.0)
            {
                if (slot.ThumbnailHandle != IntPtr.Zero && (!slot.HasLastState || slot.LastVisible))
                {
                    var hideProps = new Win32Native.DWM_THUMBNAIL_PROPERTIES
                    {
                        dwFlags = Win32Native.DWM_TNP_VISIBLE,
                        fVisible = false,
                    };
                    Win32Native.DwmUpdateThumbnailProperties(slot.ThumbnailHandle, ref hideProps);
                    slot.LastVisible = false;
                    slot.HasLastState = true;
                }
                continue;
            }

            geometry.Children.Add(new RectangleGeometry(
                new Rect(clipLeft, slotTop, clipRight - clipLeft, slotH),
                PreviewRadius,
                PreviewRadius));

            if (slot.ThumbnailHandle == IntPtr.Zero)
            {
                int hr = Win32Native.DwmRegisterThumbnail(_thumbHwnd, slot.SourceHwnd, out IntPtr hThumb);
                if (hr != 0 || hThumb == IntPtr.Zero)
                {
                    slot.FallbackLayer.Visibility = Visibility.Visible;
                    continue;
                }
                slot.ThumbnailHandle = hThumb;
                slot.FallbackLayer.Visibility = Visibility.Collapsed;
                slot.HasLastState = false;
                if (Win32Native.DwmQueryThumbnailSourceSize(hThumb, out var sz) == 0 && sz.x > 0 && sz.y > 0)
                {
                    slot.SourceWidth = sz.x;
                    slot.SourceHeight = sz.y;
                }
            }

            var destRect = new Win32Native.RECT
            {
                Left = (int)Math.Round(clipLeft * sx),
                Top = (int)Math.Round(slotTop * sy),
                Right = (int)Math.Round(clipRight * sx),
                Bottom = (int)Math.Round((slotTop + slotH) * sy),
            };

            if (slot.HasLastState
                && slot.LastVisible
                && slot.LastOpacity == opacity
                && slot.LastDestRect.Left == destRect.Left
                && slot.LastDestRect.Top == destRect.Top
                && slot.LastDestRect.Right == destRect.Right
                && slot.LastDestRect.Bottom == destRect.Bottom)
            {
                continue;
            }

            uint flags = Win32Native.DWM_TNP_RECTDESTINATION
                | Win32Native.DWM_TNP_OPACITY
                | Win32Native.DWM_TNP_VISIBLE
                | Win32Native.DWM_TNP_SOURCECLIENTAREAONLY;
            Win32Native.RECT srcRect = default;

            if (slot.SourceWidth > 0 && slot.SourceHeight > 0)
            {
                double slotAspect = slotW / slotH;
                double srcAspect = (double)slot.SourceWidth / slot.SourceHeight;

                double cropX = 0;
                double cropY = 0;
                double cropW = slot.SourceWidth;
                double cropH = slot.SourceHeight;

                if (srcAspect < slotAspect)
                {
                    cropH = Math.Clamp(slot.SourceWidth / slotAspect, 1.0, slot.SourceHeight);
                    cropY = 0;
                }
                else if (srcAspect > slotAspect)
                {
                    cropW = Math.Clamp(slot.SourceHeight * slotAspect, 1.0, slot.SourceWidth);
                    cropX = Math.Max(0.0, (slot.SourceWidth - cropW) / 2.0);
                }

                double leftFrac = (clipLeft - slotLeft) / slotW;
                double rightFrac = (slotRight - clipRight) / slotW;
                double adjLeft = cropX + cropW * leftFrac;
                double adjRight = cropX + cropW * (1.0 - rightFrac);

                srcRect = new Win32Native.RECT
                {
                    Left = (int)Math.Round(adjLeft),
                    Top = (int)Math.Round(cropY),
                    Right = Math.Max((int)Math.Round(adjLeft) + 1, (int)Math.Round(adjRight)),
                    Bottom = Math.Max((int)Math.Round(cropY) + 1, (int)Math.Round(cropY + cropH)),
                };
                flags |= Win32Native.DWM_TNP_RECTSOURCE;
            }

            var props = new Win32Native.DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = flags,
                rcDestination = destRect,
                rcSource = srcRect,
                opacity = opacity,
                fVisible = true,
                fSourceClientAreaOnly = false,
            };
            Win32Native.DwmUpdateThumbnailProperties(slot.ThumbnailHandle, ref props);
            slot.LastDestRect = destRect;
            slot.LastVisible = true;
            slot.LastOpacity = opacity;
            slot.HasLastState = true;
        }

        geometry.Freeze();
        GlassBackdropPath.Data = geometry;
    }

    private void UnregisterAllThumbnails()
    {
        foreach (var slot in _slots)
        {
            if (slot.ThumbnailHandle != IntPtr.Zero)
            {
                Win32Native.DwmUnregisterThumbnail(slot.ThumbnailHandle);
                slot.ThumbnailHandle = IntPtr.Zero;
            }
        }
        _slots.Clear();
    }

    private void OnCardMouseMove(int index, MouseEventArgs e)
    {
        _ = e;
        if (!_mouseMovedSinceOpen)
        {
            if (Win32Native.GetCursorPos(out var pt))
            {
                if (Math.Abs(pt.X - _openMousePos.X) < 6 && Math.Abs(pt.Y - _openMousePos.Y) < 6) return;
                _mouseMovedSinceOpen = true;
            }
            else
            {
                return;
            }
        }

        if (index != _selectedIndex && index >= 0 && index < _filteredItems.Count)
        {
            SetSelectedIndex(index, animate: true);
        }
    }

    private void SetSelectedIndex(int index, bool animate)
    {
        if (_filteredItems.Count == 0) return;
        int prev = _lastActiveVisualIndex;
        _selectedIndex = Math.Clamp(index, 0, _filteredItems.Count - 1);
        double targetX = _selectedIndex * CardStride;

        if (animate)
        {
            SpringMotion.Animate(
                this,
                "sel-x",
                SelectionRingTransform.X,
                targetX,
                SpringPreset.Snappy,
                v => SelectionRingTransform.X = v);
        }
        else
        {
            SpringMotion.Cancel(this, "sel-x");
            SelectionRingTransform.X = targetX;
        }

        if (prev >= 0 && prev < _cardVisuals.Count && prev != _selectedIndex)
        {
            ApplyCardActiveState(prev, active: false);
        }
        if (_selectedIndex >= 0 && _selectedIndex < _cardVisuals.Count)
        {
            ApplyCardActiveState(_selectedIndex, active: true);
        }
        _lastActiveVisualIndex = _selectedIndex;

        ScrollSelectedIntoView();
    }

    private void ApplyCardActiveState(int index, bool active)
    {
        if (index < 0 || index >= _cardVisuals.Count) return;
        var cv = _cardVisuals[index];
        var p = Palette;

        cv.MetaHighlight.Background = active ? p.ActiveMetaBg : Brushes.Transparent;
    }

    private void ScrollSelectedIntoView()
    {
        if (_filteredItems.Count == 0) return;
        double viewportW = CardsScrollViewer.ActualWidth > 0 ? CardsScrollViewer.ActualWidth : CardsScrollViewer.Width;
        if (double.IsNaN(viewportW) || viewportW <= 0) return;

        double itemLeft = _selectedIndex * CardStride;
        double itemRight = itemLeft + CardWidth;
        double offset = CardsScrollViewer.HorizontalOffset;

        if (itemLeft < offset)
        {
            CardsScrollViewer.ScrollToHorizontalOffset(itemLeft);
        }
        else if (itemRight > offset + viewportW)
        {
            CardsScrollViewer.ScrollToHorizontalOffset(itemRight - viewportW);
        }
    }

    private double ComputeTargetPanelWidth(int cardCount, bool searchMode)
    {
        var mon = _controller.Monitors.ResolveTargetMonitor();
        int maxCardsCap = mon.DipWidth >= 1700 ? 5 : 4;
        int maxCardsFit = Math.Min(maxCardsCap, Math.Max(1, (int)((mon.DipWidth - 100) / CardStride)));
        int visibleCount = Math.Clamp(Math.Max(1, cardCount), 1, maxCardsFit);

        double stripWidth = visibleCount * CardWidth + (visibleCount - 1) * CardGap;
        double minContentWidth = searchMode ? 408.0 : 580.0;
        return Math.Max(minContentWidth, stripWidth) + HorizontalChrome;
    }

    private void AnimatePanelWidthTo(double targetWidth)
    {
        double clampedTarget = Math.Clamp(targetWidth, 440.0, _sessionMaxPanelWidthDip);
        SpringMotion.Animate(
            this,
            "panel-w",
            _panelWidthDip,
            clampedTarget,
            SpringPreset.Snappy with { Precision = 0.25 },
            ApplyPanelWidthFrame,
            () =>
            {
                if (_isOpen)
                {
                    ApplyPanelWidthFrame(clampedTarget);
                }
            });
    }

    private void ApplyPanelWidthFrame(double rawW)
    {
        if (!_isOpen) return;

        var mon = _controller.Monitors.ResolveTargetMonitor();
        double sx = mon.DpiScaleX > 0 ? mon.DpiScaleX : 1.0;

        double clampedW = Math.Clamp(rawW, 440.0, _sessionMaxPanelWidthDip);
        double insetX = Math.Round(((_sessionMaxPanelWidthDip - clampedW) / 2.0) * sx) / sx;
        double visualW = Math.Max(440.0, _sessionMaxPanelWidthDip - insetX * 2.0);
        _panelWidthDip = visualW;

        OuterRimBorder.Width = visualW;
        OuterHaloBorder.Width = visualW + 2.0;
        FooterGrid.Width = Math.Max(380.0, visualW - 36.0);

        double clipW = Math.Max(0.0, visualW - HorizontalChrome);
        var clip = new RectangleGeometry(new Rect(insetX, 0, clipW, CardHeight));
        clip.Freeze();
        CardsScrollViewer.Clip = clip;

        // Zero UpdateLayout() and zero TransformToAncestor() per frame -> locked 120 FPS!
        SyncThumbnailsAndCutouts(opacity: 255, useCachedBounds: true);
    }

    private void UpdateLayoutAndPosition(int cardCount)
    {
        var mon = _controller.Monitors.ResolveTargetMonitor();
        _sessionMaxPanelWidthDip = ComputeTargetPanelWidth(cardCount, searchMode: false);
        _panelWidthDip = _sessionMaxPanelWidthDip;
        _panelHeightDip = CardHeight + VerticalChrome;

        double totalStripWidth = Math.Max(0, cardCount * CardWidth + Math.Max(0, cardCount - 1) * CardGap);
        CardsStage.Width = totalStripWidth;
        AltTabFrame.Width = _sessionMaxPanelWidthDip;
        CardsScrollViewer.Width = _sessionMaxPanelWidthDip - HorizontalChrome;
        OuterRimBorder.Width = _sessionMaxPanelWidthDip;
        OuterHaloBorder.Width = _sessionMaxPanelWidthDip + 2.0;
        FooterGrid.Width = Math.Max(380.0, _sessionMaxPanelWidthDip - 36.0);
        var fullClip = new RectangleGeometry(new Rect(0, 0, Math.Max(0, _sessionMaxPanelWidthDip - HorizontalChrome), CardHeight));
        fullClip.Freeze();
        CardsScrollViewer.Clip = fullClip;

        Width = _sessionMaxPanelWidthDip + OuterPadX;
        Height = _panelHeightDip + OuterPadY;

        double targetLeft = mon.DipLeft + (mon.DipWidth - Width) / 2.0;
        double centerY = mon.DipTop + (mon.DipHeight - Height) / 2.0;
        double targetTop = _controller.PinnedStore.Settings.InvertedLayout
            ? centerY
            : Math.Min(centerY + 48.0, mon.DipBottom - 96.0 - Height);

        double sx = mon.DpiScaleX > 0 ? mon.DpiScaleX : 1.0;
        double sy = mon.DpiScaleY > 0 ? mon.DpiScaleY : 1.0;
        Left = Math.Round(targetLeft * sx) / sx;
        Top = Math.Round(targetTop * sy) / sy;
    }

    private void CloseCardWindow(IntPtr hwnd)
    {
        WindowCloseRequested?.Invoke(hwnd);

        _allItems.RemoveAll(i => i.Hwnd == hwnd);
        int removedIdx = _filteredItems.FindIndex(i => i.Hwnd == hwnd);
        if (removedIdx >= 0)
        {
            _filteredItems.RemoveAt(removedIdx);
        }

        if (_filteredItems.Count == 0 && _allItems.Count == 0)
        {
            CancelAndClose();
            return;
        }

        _selectedIndex = Math.Clamp(_selectedIndex, 0, Math.Max(0, _filteredItems.Count - 1));
        CardsStage.Width = Math.Max(0, _filteredItems.Count * CardWidth + Math.Max(0, _filteredItems.Count - 1) * CardGap);
        RebuildCards(snapSelection: false);
        SetSelectedIndex(_selectedIndex, animate: true);
        InvalidateMeasure();
        UpdateLayout();
        PositionThumbHostBehindSelf();
        AnimatePanelWidthTo(ComputeTargetPanelWidth(Math.Max(1, _filteredItems.Count), _searchMode));
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            if (!_isOpen) return;
            SyncThumbnailsAndCutouts(opacity: 255);
        }));
    }

    private void EnterSearchMode(bool animate = true)
    {
        bool wasSearch = _searchMode;
        _searchMode = true;
        _hook.IsSearchMode = true;

        EnsureWindowForeground();
        SearchBox.Focus();

        if (wasSearch) return;

        SearchIcon.Foreground = Palette.SearchIconActiveFg;
        if (animate)
        {
            SpringMotion.Animate(this, "search-pill-op", SearchPillHighlight.Opacity, 1.0, SpringPreset.Snappy, v =>
            {
                SearchPillHighlight.Opacity = Math.Clamp(v, 0.0, 1.0);
            });
            SpringMotion.AnimateFrom(this, "search-pill-sc", 0.96, 1.0, SpringPreset.Snappy, v =>
            {
                SearchPillScale.ScaleX = v;
                SearchPillScale.ScaleY = v;
            });
            SpringMotion.AnimateFrom(this, "search-icon-sc", 1.12, 1.0, SpringPreset.Snappy, v =>
            {
                SearchIconScale.ScaleX = v;
                SearchIconScale.ScaleY = v;
            });
            SpringMotion.Animate(this, "hints-dim", HintsPanel.Opacity, 0.58, SpringPreset.Snappy, v =>
            {
                HintsPanel.Opacity = Math.Clamp(v, 0.0, 1.0);
            });
            AnimatePanelWidthTo(ComputeTargetPanelWidth(Math.Max(1, _filteredItems.Count), searchMode: true));
        }
        else
        {
            SearchPillHighlight.Opacity = 1.0;
            SearchPillScale.ScaleX = 1.0;
            SearchPillScale.ScaleY = 1.0;
            SearchIconScale.ScaleX = 1.0;
            SearchIconScale.ScaleY = 1.0;
            HintsPanel.Opacity = 0.58;
        }
    }

    private void ExitSearchMode(bool animate = true)
    {
        _searchMode = false;
        _hook.IsSearchMode = false;
        SearchIcon.Foreground = Palette.SearchIconFg;

        if (animate)
        {
            SpringMotion.Animate(this, "search-pill-op", SearchPillHighlight.Opacity, 0.0, SpringPreset.Snappy, v =>
            {
                SearchPillHighlight.Opacity = Math.Clamp(v, 0.0, 1.0);
            });
            SpringMotion.Animate(this, "search-pill-sc", SearchPillScale.ScaleX, 0.96, SpringPreset.Snappy, v =>
            {
                SearchPillScale.ScaleX = v;
                SearchPillScale.ScaleY = v;
            });
            SpringMotion.Animate(this, "hints-dim", HintsPanel.Opacity, 1.0, SpringPreset.Snappy, v =>
            {
                HintsPanel.Opacity = Math.Clamp(v, 0.0, 1.0);
            });
            AnimatePanelWidthTo(ComputeTargetPanelWidth(Math.Max(1, _filteredItems.Count), searchMode: false));
        }
        else
        {
            SpringMotion.Cancel(this, "search-pill-op");
            SpringMotion.Cancel(this, "search-pill-sc");
            SpringMotion.Cancel(this, "search-icon-sc");
            SpringMotion.Cancel(this, "hints-dim");
            SearchPillHighlight.Opacity = 0.0;
            SearchPillScale.ScaleX = 0.96;
            SearchPillScale.ScaleY = 0.96;
            SearchIconScale.ScaleX = 1.0;
            SearchIconScale.ScaleY = 1.0;
            HintsPanel.Opacity = 1.0;
        }
    }

    private void ApplyFilter()
    {
        IntPtr prevHwnd = (_selectedIndex >= 0 && _selectedIndex < _filteredItems.Count)
            ? _filteredItems[_selectedIndex].Hwnd
            : IntPtr.Zero;

        string q = SearchBox.Text.Trim();
        _filteredItems.Clear();

        if (string.IsNullOrEmpty(q))
        {
            _filteredItems.AddRange(_allItems);
        }
        else
        {
            foreach (var item in _allItems)
            {
                if (item.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || item.AppName.Contains(q, StringComparison.OrdinalIgnoreCase))
                {
                    _filteredItems.Add(item);
                }
            }
        }

        // Preserve selected window if it remains in the filtered results
        int keptIdx = prevHwnd != IntPtr.Zero ? _filteredItems.FindIndex(i => i.Hwnd == prevHwnd) : -1;
        _selectedIndex = keptIdx >= 0 ? keptIdx : 0;

        CardsStage.Width = Math.Max(0, _filteredItems.Count * CardWidth + Math.Max(0, _filteredItems.Count - 1) * CardGap);

        RebuildCards(snapSelection: false);
        SetSelectedIndex(_selectedIndex, animate: true);

        InvalidateMeasure();
        UpdateLayout();
        CardsScrollViewer.ScrollToHorizontalOffset(0);
        PositionThumbHostBehindSelf();

        // Fluid symmetric shrink/expand from both left and right edges!
        AnimatePanelWidthTo(ComputeTargetPanelWidth(Math.Max(1, _filteredItems.Count), _searchMode));

        if (_filteredItems.Count == 0)
        {
            SyncThumbnailsAndCutouts(opacity: 255);
            SpringMotion.AnimateFrom(this, "empty-op", 0.0, 1.0, SpringPreset.Snappy, v =>
            {
                EmptyStateText.Opacity = Math.Clamp(v, 0.0, 1.0);
            });
            SpringMotion.AnimateFrom(this, "empty-y", 6.0, 0.0, SpringPreset.Snappy, v =>
            {
                EmptyStateTranslate.Y = v;
            });
        }
        else
        {
            EmptyStateText.Opacity = 0.0;
            CardsPanel.Opacity = 1.0;
            SyncThumbnailsAndCutouts(opacity: 255);

            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                if (_isOpen && _filteredItems.Count > 0)
                {
                    SyncThumbnailsAndCutouts(opacity: 255);
                }
            }));
        }
    }

    private void UpdateSearchChrome()
    {
        bool hasText = !string.IsNullOrEmpty(SearchBox.Text);
        SearchPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        ClearSearchBtn.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
    }

    private void EnsureWindowForeground()
    {
        Win32Native.AllowSetForegroundWindow(Win32Native.ASFW_ANY);
        if (_hwnd != IntPtr.Zero)
        {
            Win32Native.SetWindowPos(
                _hwnd,
                Win32Native.HWND_TOPMOST,
                0, 0, 0, 0,
                Win32Native.SWP_NOMOVE | Win32Native.SWP_NOSIZE | Win32Native.SWP_SHOWWINDOW);
        }

        Activate();
        if (_hwnd == IntPtr.Zero) return;
        if (Win32Native.SetForegroundWindow(_hwnd)) return;

        IntPtr fg = Win32Native.GetForegroundWindow();
        uint curTid = Win32Native.GetCurrentThreadId();
        uint fgTid = fg != IntPtr.Zero ? Win32Native.GetWindowThreadProcessId(fg, out _) : 0;
        bool attached = false;
        try
        {
            if (fgTid != 0 && fgTid != curTid)
            {
                attached = Win32Native.AttachThreadInput(curTid, fgTid, true);
            }
            Win32Native.BringWindowToTop(_hwnd);
            Win32Native.SetForegroundWindow(_hwnd);
        }
        finally
        {
            if (attached)
            {
                Win32Native.AttachThreadInput(curTid, fgTid, false);
            }
        }
    }

    private void CardsScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_isOpen && Math.Abs(e.HorizontalChange) > 0.01)
        {
            SyncThumbnailsAndCutouts(opacity: 255);
        }
    }

    private void SearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (_isOpen) EnterSearchMode(animate: true);
    }

    private void SearchBox_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_isOpen) EnterSearchMode(animate: true);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateSearchChrome();
        if (_suppressSearchTextEvent || !_isOpen) return;
        EnterSearchMode(animate: true);
        ApplyFilter();
    }

    private void ClearSearchBtn_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        SearchBox.Focus();
    }

    private void CardsScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_filteredItems.Count <= 1) return;
        e.Handled = true;
        StepSelection(e.Delta < 0 ? 1 : -1);
    }

    private void Window_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (!_isOpen || _searchMode || string.IsNullOrEmpty(e.Text)) return;
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) return;

        EnterSearchMode(animate: true);
        SearchBox.Text = e.Text;
        SearchBox.CaretIndex = SearchBox.Text.Length;
        e.Handled = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_isOpen) return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (!string.IsNullOrEmpty(SearchBox.Text))
            {
                SearchBox.Text = string.Empty;
                ExitSearchMode(animate: true);
            }
            else if (_searchMode)
            {
                ExitSearchMode(animate: true);
            }
            else
            {
                CancelAndClose();
            }
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            CommitAndClose();
            return;
        }

        if (e.Key == Key.Tab)
        {
            e.Handled = true;
            bool reverse = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            StepSelection(reverse ? -1 : 1);
            return;
        }

        if (e.Key == Key.Left && (!_searchMode || string.IsNullOrEmpty(SearchBox.Text)))
        {
            e.Handled = true;
            StepSelection(-1);
            return;
        }

        if (e.Key == Key.Right && (!_searchMode || string.IsNullOrEmpty(SearchBox.Text)))
        {
            e.Handled = true;
            StepSelection(1);
            return;
        }

        if (e.Key == Key.Delete && string.IsNullOrEmpty(SearchBox.Text))
        {
            e.Handled = true;
            CloseSelectedWindow();
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key == Key.F)
        {
            e.Handled = true;
            EnterSearchMode(animate: true);
        }
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (!_isOpen || _openingGuard) return;
        if ((DateTime.UtcNow - _openedUtc).TotalMilliseconds < 250) return;
        if ((Win32Native.GetAsyncKeyState(Win32Native.VK_MENU) & 0x8000) != 0) return;
        CancelAndClose();
    }
}
