using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using SertachUI.Models;
using SertachUI.Native;
using SertachUI.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Panel = System.Windows.Controls.Panel;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Windows;

/// <summary>
/// Pure native WPF Floating Pill Dock replacing the Dock WebView2 instance (zero Chromium overhead,
/// instant startup, zero idle polling timers, pixel-faithful centered icons, magnification, native
/// drag-to-reorder for pinned apps, and polished circular/pill running-window indicators).
/// </summary>
public partial class NativeDockWindow : Window
{
    private readonly record struct DockSizeMetrics(
        string Preset,
        double WindowHeight,
        double PillHeight,
        double PillCornerRadius,
        double PillMarginEdge,
        double PillPadX,
        double SlotSize,
        double IconGap,
        double OriginalIconSize,
        double TileIconSize,
        double TileCornerRadius,
        double TilePadding,
        double FallbackIconSize,
        double FallbackFontSize,
        double StartIconSize,
        double SearchImgSize,
        double SearchFallbackSize,
        double SeparatorHeight,
        double SeparatorMarginX,
        double IndicatorOffset,
        double HideSlideOffset)
    {
        public double SlotStep => SlotSize + IconGap;
    }

    private static DockSizeMetrics GetMetrics(string? size) => AppBarManager.NormalizeSizePreset(size) switch
    {
        "small" => new("small", 54, 44, 22, 5, 13, 34, 7, 30, 32, 8.5, 4, 30, 13, 24, 25, 20, 20, 10, 4.5, 60),
        "large" => new("large", 76, 64, 32, 6, 18, 48, 10, 42, 45, 12.5, 6, 43, 17, 33, 35, 27, 28, 14, 6.5, 84),
        _ => new("medium", 64, 54, 27, 5, 16, 40, 9, 35, 38, 10.5, 5, 36, 15, 28, 30, 23.5, 24, 12, 5.5, 70),
    };

    private const double DragThresholdDip = 6.0;
    private const int MaxIconCacheEntries = 32;

    private static readonly DropShadowEffect SearchIconShadowDark = CreateFrozenDockShadow(0.72, 5.5, 1.2, Colors.Black);
    private static readonly DropShadowEffect SearchIconShadowLight = CreateFrozenDockShadow(0.85, 5.5, 0.0, Colors.White);
    private static readonly DropShadowEffect SearchFallbackShadowDark = CreateFrozenDockShadow(0.35, 3.5, 1, Colors.Black);
    private static readonly DropShadowEffect OriginalAppIconShadow = CreateFrozenDockShadow(0.45, 5, 1.5, Colors.Black);

    private static DropShadowEffect CreateFrozenDockShadow(double opacity, double blurRadius, double shadowDepth, Color color)
    {
        var fx = new DropShadowEffect
        {
            Color = color,
            Opacity = opacity,
            BlurRadius = blurRadius,
            ShadowDepth = shadowDepth,
            Direction = 270,
        };
        fx.Freeze();
        return fx;
    }

    private static readonly FontFamily FluentIconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly CubicEase EaseOut = new() { EasingMode = EasingMode.EaseOut };

    private static bool _nativeSearchIconsLoaded;
    private static BitmapImage? _nativeSearchIconDark;
    private static BitmapImage? _nativeSearchIconLight;

    private sealed class DockSlot
    {
        public int VisualIndex { get; init; }
        public bool IsPinned { get; init; }
        public int PinnedIndex { get; init; } = -1;
        public string? AppId { get; init; }
        public FrameworkElement Root { get; init; } = null!;
        public TranslateTransform SlotShiftTransform { get; init; } = null!;
        public ScaleTransform IconScaleTransform { get; init; } = null!;
        public TranslateTransform IconLiftTransform { get; init; } = null!;
    }

    private readonly ShellController _controller;
    private readonly AppBarManager _appBarManager;
    private readonly Dictionary<string, BitmapImage> _iconCache = new(StringComparer.Ordinal);
    private readonly Queue<string> _iconCacheOrder = new();
    private readonly List<DockSlot> _slots = new();
    private readonly List<Border> _flashingDots = new();
    private bool _flashingPaused;

    private IntPtr _hwnd;
    private uint _shellHookMsg;
    private bool _shellHookRegistered;
    private bool _disposed;
    private bool _dockHidden;
    private int _hoveredVisualIndex = -1;
    private string _lastBuildSignature = string.Empty;
    private DockSizeMetrics _metrics = GetMetrics("medium");

    // Native drag-to-reorder state
    private DockSlot? _dragCandidate;
    private bool _dragActive;
    private Point _dragStartInWindow;
    private int _dragTargetPinnedIndex;
    private bool _suppressNextClick;
    private List<string> _pinnedIdsSnapshot = new();
    private Border? _insertAfterIndicator;

    internal NativeDockWindow(ShellController controller)
    {
        InitializeComponent();
        _controller = controller;
        _metrics = GetMetrics(controller.PinnedStore.Settings.DockSize);

        bool inverted = controller.PinnedStore.Settings.InvertedLayout;
        AppBarDockEdge initialEdge = inverted ? AppBarDockEdge.Top : AppBarDockEdge.Bottom;
        _appBarManager = new AppBarManager(initialEdge, AppBarManager.BottomBarDipHeight);

        var mon = MonitorService.GetTargetMonitor();
        Left = mon.DipLeft;
        Width = mon.DipWidth;
        Height = AppBarManager.BottomBarDipHeight;
        Top = initialEdge == AppBarDockEdge.Top
            ? mon.DipTop
            : Math.Max(mon.DipTop, mon.DipBottom - AppBarManager.BottomBarDipHeight);

        _controller.NativeDockStateChanged += OnControllerStateChanged;

        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) =>
        {
            _appBarManager.UpdatePosition();
            RefreshDock(force: true);
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && (_dragCandidate != null || _dragActive))
            {
                e.Handled = true;
                CancelDrag();
            }
        };
        ContentRendered += (_, _) => _appBarManager.UpdatePosition();
        Closing += (_, _) => Cleanup();
    }

    public void ApplyInvertedLayout(bool inverted, bool reserveWorkArea)
    {
        _appBarManager.SetEdge(inverted ? AppBarDockEdge.Top : AppBarDockEdge.Bottom, reserveWorkArea);
        RefreshDock(force: true);
    }

    public void ApplySizeHeight(double dipHeight)
    {
        _appBarManager.SetHeight(dipHeight);
        RefreshDock(force: true);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        ShellLogger.Info($"NativeDockWindow SourceInitialized hwnd=0x{_hwnd.ToInt64():X}");

        if (HwndSource.FromHwnd(_hwnd)?.CompositionTarget != null)
        {
            HwndSource.FromHwnd(_hwnd)!.CompositionTarget!.BackgroundColor = Colors.Transparent;
        }

        long exStyle = Win32Native.GetWindowLongPtr(_hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
        Win32Native.SetWindowLongPtr(
            _hwnd,
            Win32Native.GWL_EXSTYLE,
            new IntPtr(exStyle | Win32Native.WS_EX_TOOLWINDOW));

        _controller.ApplySurfaceToWindow(_hwnd, AppBarDockEdge.Bottom);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        _shellHookMsg = Win32Native.RegisterWindowMessage("SHELLHOOK");
        _shellHookRegistered = Win32Native.RegisterShellHookWindow(_hwnd);

        bool reserve = string.Equals(_controller.PinnedStore.Settings.DockMode, "always", StringComparison.OrdinalIgnoreCase);
        _appBarManager.Register(this, reserveWorkArea: reserve);

        _controller.RegisterBar(
            AppBarDockEdge.Bottom,
            _hwnd,
            () =>
            {
                _controller.ApplySurfaceToWindow(_hwnd, AppBarDockEdge.Bottom);
                RefreshDock(force: true);
            },
            () => _appBarManager.UpdatePosition(force: true),
            hide =>
            {
                _appBarManager.SetFullscreenAutoHide(hide, restoreVisible: !_controller.IsDockHidden);
                UpdateFlashingAnimations(paused: hide || _controller.IsDockHidden);
            },
            visible => _appBarManager.SetVisibility(visible),
            res => _appBarManager.SetWorkAreaReservation(res),
            ApplyInvertedLayout,
            widthDip => _appBarManager.SetCustomWidth(widthDip),
            () => _appBarManager.CurrentPhysicalBounds,
            GetAnchorEdgeDip,
            GetWindowLeftDip,
            ApplySizeHeight);
    }

    private void OnControllerStateChanged()
    {
        if (_disposed) return;
        Dispatcher.BeginInvoke(() => RefreshDock(force: false));
    }

    private void RefreshDock(bool force)
    {
        if (_disposed) return;

        var settings = _controller.PinnedStore.Settings;
        _metrics = GetMetrics(settings.DockSize);
        bool inverted = settings.InvertedLayout;
        string theme = settings.Theme ?? "adaptive";
        string iconStyle = settings.IconStyle ?? "original";
        bool magnification = settings.DockMagnification;
        bool isDark = theme.Equals("adaptive", StringComparison.OrdinalIgnoreCase)
            ? !_controller.BottomLuminance.Current.CenterLightBackdrop
            : !theme.Equals("light", StringComparison.OrdinalIgnoreCase);
        bool searchIsDarkBg = theme.Equals("adaptive", StringComparison.OrdinalIgnoreCase)
            ? !_controller.BottomLuminance.Current.LeftLightBackdrop
            : !theme.Equals("light", StringComparison.OrdinalIgnoreCase);

        // Animate IntelliHide state cleanly
        bool nextHidden = _controller.IsDockHidden;
        if (nextHidden != _dockHidden || force)
        {
            _dockHidden = nextHidden;
            double targetY = nextHidden ? (inverted ? -_metrics.HideSlideOffset : _metrics.HideSlideOffset) : 0;
            double targetOpacity = nextHidden ? 0 : 1;
            var slide = new DoubleAnimation(targetY, TimeSpan.FromMilliseconds(180)) { EasingFunction = EaseOut };
            var fade = new DoubleAnimation(targetOpacity, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseOut };
            DockSlideTransform.BeginAnimation(TranslateTransform.YProperty, slide);
            DockPill.BeginAnimation(OpacityProperty, fade);
            UpdateFlashingAnimations(paused: nextHidden || _controller.IsFullscreen);
        }

        // Update pill edge alignment, size & surface style
        DockPill.Height = _metrics.PillHeight;
        DockPill.CornerRadius = new CornerRadius(_metrics.PillCornerRadius);
        DockPill.Padding = new Thickness(_metrics.PillPadX, 0, _metrics.PillPadX, 0);
        DockPill.VerticalAlignment = inverted ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        DockPill.Margin = inverted ? new Thickness(0, _metrics.PillMarginEdge, 0, 0) : new Thickness(0, 0, 0, _metrics.PillMarginEdge);
        ApplyPillSurface(theme);

        // Do not tear down the visual tree mid-drag
        if (_dragActive) return;

        var apps = _controller.WindowTracker.CurrentApps;
        string sig = BuildSignature(apps, theme, iconStyle, inverted, isDark, searchIsDarkBg, magnification, _metrics.Preset, _controller.GetActiveWallpaperPalette());
        if (!force && string.Equals(sig, _lastBuildSignature, StringComparison.Ordinal))
        {
            return;
        }
        _lastBuildSignature = sig;

        RebuildSlots(apps, iconStyle, inverted, isDark, searchIsDarkBg, magnification);
    }

    private void ApplyPillSurface(string theme)
    {
        var wp = _controller.GetActiveWallpaperPalette();
        switch (theme.ToLowerInvariant())
        {
            case "scrim":
                DockPill.Background = new LinearGradientBrush(
                    wp != null ? MixColors(Color.FromArgb(118, 16, 20, 30), wp.Dominant, 0.14) : Color.FromArgb(118, 16, 20, 30),
                    wp != null ? MixColors(Color.FromArgb(164, 10, 13, 22), wp.Dominant, 0.14) : Color.FromArgb(164, 10, 13, 22),
                    new Point(0, 0),
                    new Point(0, 1));
                DockPill.BorderBrush = new SolidColorBrush(wp != null
                    ? Color.FromArgb(44, wp.AccentDark.R, wp.AccentDark.G, wp.AccentDark.B)
                    : Color.FromArgb(34, 255, 255, 255));
                DockPill.BorderThickness = new Thickness(1);
                break;

            case "dark":
                DockPill.Background = new LinearGradientBrush(
                    wp != null ? MixColors(Color.FromArgb(220, 36, 38, 46), wp.Dominant, 0.14) : Color.FromArgb(220, 36, 38, 46),
                    wp != null ? MixColors(Color.FromArgb(232, 20, 22, 28), wp.Dominant, 0.14) : Color.FromArgb(232, 20, 22, 28),
                    new Point(0, 0),
                    new Point(0, 1));
                DockPill.BorderBrush = new SolidColorBrush(wp != null
                    ? Color.FromArgb(46, wp.AccentDark.R, wp.AccentDark.G, wp.AccentDark.B)
                    : Color.FromArgb(36, 255, 255, 255));
                DockPill.BorderThickness = new Thickness(1);
                break;

            case "light":
                DockPill.Background = new LinearGradientBrush(
                    wp != null ? MixColors(Color.FromArgb(224, 252, 253, 255), wp.Dominant, 0.08) : Color.FromArgb(224, 252, 253, 255),
                    wp != null ? MixColors(Color.FromArgb(214, 235, 239, 248), wp.Dominant, 0.10) : Color.FromArgb(214, 235, 239, 248),
                    new Point(0, 0),
                    new Point(0, 1));
                DockPill.BorderBrush = new SolidColorBrush(wp != null
                    ? Color.FromArgb(38, wp.AccentLight.R, wp.AccentLight.G, wp.AccentLight.B)
                    : Color.FromArgb(28, 15, 23, 42));
                DockPill.BorderThickness = new Thickness(1);
                break;

            default: // adaptive
                DockPill.Background = Brushes.Transparent;
                DockPill.BorderBrush = Brushes.Transparent;
                DockPill.BorderThickness = new Thickness(1);
                break;
        }
    }

    private static string BuildSignature(
        IReadOnlyList<DockAppDto> apps,
        string theme,
        string iconStyle,
        bool inverted,
        bool isDark,
        bool searchIsDarkBg,
        bool magnification,
        string sizePreset,
        WallpaperPalette? wp)
    {
        var sb = new System.Text.StringBuilder(256);
        sb.Append(theme).Append('|').Append(iconStyle).Append('|')
          .Append(inverted).Append('|').Append(isDark).Append('|').Append(searchIsDarkBg).Append('|')
          .Append(magnification).Append('|').Append(sizePreset).Append('|').Append(Loc.CurrentCode).Append('|')
          .Append(wp?.AccentDark.ToString() ?? "-").Append('|');
        foreach (var a in apps)
        {
            sb.Append(a.Id).Append(':')
              .Append(a.Pinned ? 'P' : 'U')
              .Append(a.Running ? 'R' : 'S')
              .Append(a.Focused ? 'F' : '-')
              .Append(a.Minimized ? 'M' : '-')
              .Append(a.Flashing ? 'L' : '-')
              .Append(a.WindowCount).Append(':')
              .Append(a.BadgeCount ?? 0).Append(':')
              .Append(a.IconDataUrl?.Length ?? 0).Append(':')
              .Append(a.WindowTitle ?? string.Empty).Append(';');
        }
        return sb.ToString();
    }

    private void RebuildSlots(
        IReadOnlyList<DockAppDto> apps,
        string iconStyle,
        bool inverted,
        bool isDark,
        bool searchIsDarkBg,
        bool magnification)
    {
        int prevHovered = IsMouseOver ? _hoveredVisualIndex : -1;
        DockItemsPanel.Children.Clear();
        _slots.Clear();
        _flashingDots.Clear();
        _insertAfterIndicator = null;
        _hoveredVisualIndex = -1;

        var pinnedApps = apps.Where(a => a.Pinned).ToList();
        var runningOnlyApps = apps.Where(a => !a.Pinned && a.Running).ToList();
        _pinnedIdsSnapshot = pinnedApps.Select(a => a.Id).ToList();

        int vIdx = 0;

        // 1. Windows 11 Start button
        AddDockSlot(
            visualIndex: vIdx++,
            app: null,
            label: Loc.T("dock.start"),
            iconVisual: BuildWindowsStartIcon(_metrics.StartIconSize),
            iconStyle: iconStyle,
            isPinned: false,
            pinnedIndex: -1,
            inverted: inverted,
            isDark: isDark,
            magnification: magnification,
            marginRight: _metrics.IconGap,
            onClick: () => _controller.TriggerStartMenuFromBar());

        // 2. Windows Search button
        AddDockSlot(
            visualIndex: vIdx++,
            app: null,
            label: Loc.T("dock.windowsSearch"),
            iconVisual: BuildWindowsSearchIcon(searchIsDarkBg, _metrics.SearchImgSize, _metrics.SearchFallbackSize),
            iconStyle: iconStyle,
            isPinned: false,
            pinnedIndex: -1,
            inverted: inverted,
            isDark: isDark,
            magnification: magnification,
            marginRight: pinnedApps.Count > 0 || runningOnlyApps.Count > 0 ? _metrics.IconGap : 0,
            onClick: () => _controller.TriggerWindowsSearchFromBar());

        // 3. Pinned apps (reorderable via native drag)
        for (int i = 0; i < pinnedApps.Count; i++)
        {
            var app = pinnedApps[i];
            bool isLastPinned = i == pinnedApps.Count - 1;
            double gapRight = !isLastPinned ? _metrics.IconGap : 0;
            string appId = app.Id;
            AddDockSlot(
                visualIndex: vIdx++,
                app: app,
                label: string.IsNullOrWhiteSpace(app.WindowTitle) || !app.Running ? app.Name : app.WindowTitle!,
                iconVisual: BuildAppIconVisual(app, iconStyle),
                iconStyle: iconStyle,
                isPinned: true,
                pinnedIndex: i,
                inverted: inverted,
                isDark: isDark,
                magnification: magnification,
                marginRight: gapRight,
                onClick: () => _controller.WindowTracker.ActivateApp(appId));
        }

        // Hairline separator before unpinned running apps
        if (runningOnlyApps.Count > 0)
        {
            DockItemsPanel.Children.Add(new Border
            {
                Width = 1,
                Height = _metrics.SeparatorHeight,
                CornerRadius = new CornerRadius(0.5),
                Margin = new Thickness(_metrics.SeparatorMarginX, 0, _metrics.SeparatorMarginX, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(isDark ? Color.FromArgb(56, 255, 255, 255) : Color.FromArgb(46, 15, 23, 42)),
            });
        }

        // 4. Unpinned running apps
        for (int i = 0; i < runningOnlyApps.Count; i++)
        {
            var app = runningOnlyApps[i];
            string appId = app.Id;
            AddDockSlot(
                visualIndex: vIdx++,
                app: app,
                label: string.IsNullOrWhiteSpace(app.WindowTitle) ? app.Name : app.WindowTitle!,
                iconVisual: BuildAppIconVisual(app, iconStyle),
                iconStyle: iconStyle,
                isPinned: false,
                pinnedIndex: -1,
                inverted: inverted,
                isDark: isDark,
                magnification: magnification,
                marginRight: i < runningOnlyApps.Count - 1 ? _metrics.IconGap : 0,
                onClick: () => _controller.WindowTracker.ActivateApp(appId));
        }

        if (prevHovered >= 0 && prevHovered < _slots.Count && IsMouseOver)
        {
            _hoveredVisualIndex = prevHovered;
            double liftDir = inverted ? 1 : -1;
            if (magnification)
            {
                foreach (var s in _slots)
                {
                    int dist = Math.Abs(s.VisualIndex - prevHovered);
                    if (dist == 0)
                    {
                        s.IconScaleTransform.ScaleX = 1.09;
                        s.IconScaleTransform.ScaleY = 1.09;
                        s.IconLiftTransform.Y = 1.2 * liftDir;
                    }
                    else if (dist == 1)
                    {
                        s.IconScaleTransform.ScaleX = 1.03;
                        s.IconScaleTransform.ScaleY = 1.03;
                        s.IconLiftTransform.Y = 0.5 * liftDir;
                    }
                }
            }
        }
    }

    private void AddDockSlot(
        int visualIndex,
        DockAppDto? app,
        string label,
        UIElement iconVisual,
        string iconStyle,
        bool isPinned,
        int pinnedIndex,
        bool inverted,
        bool isDark,
        bool magnification,
        double marginRight,
        Action onClick)
    {
        var slotShift = new TranslateTransform(0, 0);
        var iconScale = new ScaleTransform(1, 1);
        var iconLift = new TranslateTransform(0, 0);
        var iconTransforms = new TransformGroup();
        iconTransforms.Children.Add(iconScale);
        iconTransforms.Children.Add(iconLift);

        var iconContainer = new Grid
        {
            Width = _metrics.SlotSize,
            Height = _metrics.SlotSize,
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = iconTransforms,
        };
        iconContainer.Children.Add(iconVisual);

        // Notification badge
        if (app?.BadgeCount is int badgeCount && badgeCount > 0)
        {
            iconContainer.Children.Add(new Border
            {
                MinWidth = 16,
                Height = 16,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4, 0, 4, 0),
                Background = new SolidColorBrush(Color.FromRgb(244, 63, 94)),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(64, 0, 0, 0)),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -2, -2, 0),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = badgeCount.ToString(),
                    FontFamily = UiFont,
                    FontSize = 9.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            });
        }

        // Wrapper holds dead-centered icon + absolute running-window indicator dots in the pill margin
        var wrapper = new Grid
        {
            Width = _metrics.SlotSize,
            Height = _metrics.SlotSize,
            Margin = new Thickness(0, 0, marginRight, 0),
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = slotShift,
        };
        wrapper.Children.Add(iconContainer);

        if (app is { Running: true })
        {
            wrapper.Children.Add(BuildRunningIndicators(app, inverted, isDark, _metrics.IndicatorOffset));
        }

        var slot = new DockSlot
        {
            VisualIndex = visualIndex,
            IsPinned = isPinned,
            PinnedIndex = pinnedIndex,
            AppId = app?.Id,
            Root = wrapper,
            SlotShiftTransform = slotShift,
            IconScaleTransform = iconScale,
            IconLiftTransform = iconLift,
        };
        _slots.Add(slot);

        iconContainer.MouseEnter += (_, _) =>
        {
            if (_dragActive) return;
            _hoveredVisualIndex = visualIndex;
            UpdateMagnification(magnification, inverted);
            _controller.ShowBarTooltip(label, GetSlotScreenCenterX(wrapper), fromStatusBar: false, appId: app?.Id);
        };

        iconContainer.MouseLeave += (_, _) =>
        {
            if (_dragActive) return;
            if (_hoveredVisualIndex == visualIndex)
            {
                _hoveredVisualIndex = -1;
                UpdateMagnification(magnification, inverted);
            }
            else
            {
                AnimateTransform(slot.IconScaleTransform, ScaleTransform.ScaleXProperty, 1.0, 120);
                AnimateTransform(slot.IconScaleTransform, ScaleTransform.ScaleYProperty, 1.0, 120);
            }
            _controller.HideBarTooltip();
        };

        iconContainer.MouseLeftButtonDown += (_, e) =>
        {
            AnimateTransform(slot.IconScaleTransform, ScaleTransform.ScaleXProperty, 0.95, 60);
            AnimateTransform(slot.IconScaleTransform, ScaleTransform.ScaleYProperty, 0.95, 60);
            if (isPinned && app != null)
            {
                _dragCandidate = slot;
                _dragStartInWindow = e.GetPosition(this);
                _dragTargetPinnedIndex = pinnedIndex;
                iconContainer.CaptureMouse();
            }
        };

        iconContainer.MouseMove += (_, e) =>
        {
            if (_dragCandidate != slot || e.LeftButton != MouseButtonState.Pressed) return;
            Point cur = e.GetPosition(this);
            double dx = cur.X - _dragStartInWindow.X;

            if (!_dragActive)
            {
                if (Math.Abs(dx) < DragThresholdDip) return;
                _dragActive = true;
                _controller.SetDockDragging(true);
                _hoveredVisualIndex = -1;
                _controller.HideBarTooltip();
                Panel.SetZIndex(wrapper, 50);
                UpdateMagnification(false, inverted);
                AnimateTransform(slot.IconScaleTransform, ScaleTransform.ScaleXProperty, 1.10, 110);
                AnimateTransform(slot.IconScaleTransform, ScaleTransform.ScaleYProperty, 1.10, 110);
                AnimateTransform(slot.IconLiftTransform, TranslateTransform.YProperty, inverted ? 1.5 : -1.5, 110);
            }

            UpdateActiveDrag(slot, dx);
        };

        iconContainer.MouseLeftButtonUp += (_, _) =>
        {
            bool wasDragging = _dragActive;
            if (wasDragging && _dragCandidate == slot)
            {
                if (iconContainer.IsMouseCaptured) iconContainer.ReleaseMouseCapture();
                FinishDragCommit();
                return;
            }

            _dragCandidate = null;
            if (iconContainer.IsMouseCaptured) iconContainer.ReleaseMouseCapture();
            if (_suppressNextClick)
            {
                _suppressNextClick = false;
                UpdateMagnification(magnification, inverted);
                return;
            }
            UpdateMagnification(magnification, inverted);
            if (app is { Running: false })
            {
                PlayLaunchHop(slot, inverted, magnification);
            }
            onClick();
        };

        iconContainer.LostMouseCapture += (_, _) =>
        {
            if (_dragActive && _dragCandidate == slot)
            {
                CancelDrag();
            }
            else if (_dragCandidate == slot)
            {
                _dragCandidate = null;
                UpdateMagnification(magnification, inverted);
            }
        };

        if (app != null)
        {
            string appId = app.Id;
            iconContainer.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (_dragActive) return;
                _controller.OpenDockAppMenu(appId, GetSlotScreenCenterX(wrapper));
            };
        }

        DockItemsPanel.Children.Add(wrapper);
    }

    private void UpdateMagnification(bool enabled, bool inverted)
    {
        double liftDir = inverted ? 1 : -1;
        foreach (var s in _slots)
        {
            double targetScale = 1.0;
            double targetLift = 0.0;
            if (enabled && _hoveredVisualIndex >= 0)
            {
                int dist = Math.Abs(s.VisualIndex - _hoveredVisualIndex);
                if (dist == 0)
                {
                    targetScale = 1.09;
                    targetLift = 1.2 * liftDir;
                }
                else if (dist == 1)
                {
                    targetScale = 1.03;
                    targetLift = 0.5 * liftDir;
                }
            }

            AnimateTransform(s.IconScaleTransform, ScaleTransform.ScaleXProperty, targetScale, 130);
            AnimateTransform(s.IconScaleTransform, ScaleTransform.ScaleYProperty, targetScale, 130);
            AnimateTransform(s.IconLiftTransform, TranslateTransform.YProperty, targetLift, 130);
        }
    }

    private void PlayLaunchHop(DockSlot slot, bool inverted, bool magnification)
    {
        double restLift = 0.0;
        if (magnification && _hoveredVisualIndex >= 0)
        {
            double liftDir = inverted ? 1 : -1;
            int dist = Math.Abs(slot.VisualIndex - _hoveredVisualIndex);
            if (dist == 0) restLift = 1.2 * liftDir;
            else if (dist == 1) restLift = 0.5 * liftDir;
        }

        double peakY = inverted ? 7.5 : -7.5;
        var anim = new DoubleAnimationUsingKeyFrames();
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(peakY, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140)))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(restLift, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(360)))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        });
        slot.IconLiftTransform.BeginAnimation(TranslateTransform.YProperty, anim);
    }

    private void UpdateActiveDrag(DockSlot dragged, double rawDeltaX)
    {
        int count = _pinnedIdsSnapshot.Count;
        if (count <= 1) return;

        double step = _metrics.SlotStep;
        double minDx = -dragged.PinnedIndex * step - 8;
        double maxDx = (count - 1 - dragged.PinnedIndex) * step + 8;
        double clampedDx = Math.Clamp(rawDeltaX, minDx, maxDx);

        dragged.SlotShiftTransform.BeginAnimation(TranslateTransform.XProperty, null);
        dragged.SlotShiftTransform.X = clampedDx;

        int nextTarget = Math.Clamp(
            dragged.PinnedIndex + (int)Math.Round(clampedDx / step),
            0,
            count - 1);
        _dragTargetPinnedIndex = nextTarget;

        foreach (var s in _slots)
        {
            if (!s.IsPinned || s == dragged) continue;
            double shift = 0;
            if (dragged.PinnedIndex < nextTarget && s.PinnedIndex > dragged.PinnedIndex && s.PinnedIndex <= nextTarget)
            {
                shift = -step;
            }
            else if (dragged.PinnedIndex > nextTarget && s.PinnedIndex >= nextTarget && s.PinnedIndex < dragged.PinnedIndex)
            {
                shift = step;
            }
            AnimateTransform(s.SlotShiftTransform, TranslateTransform.XProperty, shift, 120);
        }
    }

    private void FinishDragCommit()
    {
        var dragged = _dragCandidate;
        int fromIdx = dragged?.PinnedIndex ?? -1;
        int toIdx = _dragTargetPinnedIndex;

        ResetDragVisuals();
        _suppressNextClick = true;

        if (fromIdx >= 0 && toIdx >= 0 && fromIdx != toIdx && fromIdx < _pinnedIdsSnapshot.Count)
        {
            var ordered = new List<string>(_pinnedIdsSnapshot);
            string moved = ordered[fromIdx];
            ordered.RemoveAt(fromIdx);
            ordered.Insert(toIdx, moved);
            _controller.WindowTracker.ReorderPinnedApps(ordered);
        }
    }

    private void CancelDrag()
    {
        ResetDragVisuals();
        RefreshDock(force: true);
    }

    private void ResetDragVisuals()
    {
        _dragActive = false;
        _controller.SetDockDragging(false);
        _dragCandidate = null;
        if (_insertAfterIndicator != null) _insertAfterIndicator.Visibility = Visibility.Collapsed;

        foreach (var s in _slots)
        {
            Panel.SetZIndex(s.Root, 0);
            s.SlotShiftTransform.BeginAnimation(TranslateTransform.XProperty, null);
            s.SlotShiftTransform.X = 0;
            s.IconScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            s.IconScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            s.IconLiftTransform.BeginAnimation(TranslateTransform.YProperty, null);
            s.IconScaleTransform.ScaleX = 1;
            s.IconScaleTransform.ScaleY = 1;
            s.IconLiftTransform.Y = 0;
        }
    }

    private static void AnimateTransform(Animatable target, DependencyProperty prop, double toValue, int durationMs)
    {
        var anim = new DoubleAnimation(toValue, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = EaseOut };
        target.BeginAnimation(prop, anim);
    }

    private UIElement BuildRunningIndicators(DockAppDto app, bool inverted, bool isDark, double indicatorOffset)
    {
        int count = Math.Clamp(app.WindowCount > 0 ? app.WindowCount : 1, 1, 4);
        bool singleFocused = app.Focused && count == 1;

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = inverted ? VerticalAlignment.Top : VerticalAlignment.Bottom,
            Margin = inverted ? new Thickness(0, -indicatorOffset, 0, 0) : new Thickness(0, 0, 0, -indicatorOffset),
            IsHitTestVisible = false,
        };

        bool isFlashing = app.Flashing && !app.Focused;
        Color dotColor = isFlashing
            ? Color.FromRgb(245, 158, 11)
            : (isDark
                ? Colors.White
                : (app.Focused ? Color.FromRgb(0, 103, 192) : Color.FromArgb(204, 51, 65, 85)));

        double opacity = isFlashing ? 1.0 : (app.Focused ? 1.0 : app.Minimized ? 0.45 : 0.80);

        for (int i = 0; i < count; i++)
        {
            double w = isFlashing ? (count == 1 ? 6.0 : 4.5) : (singleFocused ? 14 : (app.Focused ? 4.5 : 4));
            double h = isFlashing ? 4.5 : (singleFocused ? 4 : (app.Focused ? 4.5 : 4));
            var dot = new Border
            {
                Width = w,
                Height = h,
                CornerRadius = new CornerRadius(h / 2.0),
                Background = new SolidColorBrush(dotColor),
                Opacity = opacity,
                Margin = new Thickness(i == 0 ? 0 : 3.5, 0, 0, 0),
            };
            if (isFlashing)
            {
                _flashingDots.Add(dot);
                if (!_flashingPaused)
                {
                    StartFlashingAnimation(dot);
                }
            }
            row.Children.Add(dot);
        }
        return row;
    }

    private static void StartFlashingAnimation(Border dot)
    {
        var pulse = new DoubleAnimation(0.50, 1.0, TimeSpan.FromMilliseconds(650))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Timeline.SetDesiredFrameRate(pulse, 30);
        dot.BeginAnimation(OpacityProperty, pulse);
    }

    private void UpdateFlashingAnimations(bool paused)
    {
        if (_flashingPaused == paused) return;
        _flashingPaused = paused;
        foreach (var dot in _flashingDots)
        {
            if (paused)
            {
                dot.BeginAnimation(OpacityProperty, null);
                dot.Opacity = 1.0;
            }
            else
            {
                StartFlashingAnimation(dot);
            }
        }
    }

    private static UIElement BuildWindowsStartIcon(double size)
    {
        var grid = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.2) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2.2) });
        grid.RowDefinitions.Add(new RowDefinition());

        Border Pane(Color top, Color bottom, int r, int c)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(1.2),
                Background = new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 1)),
            };
            Grid.SetRow(b, r);
            Grid.SetColumn(b, c);
            return b;
        }

        grid.Children.Add(Pane(Color.FromRgb(0x77, 0xD9, 0xFE), Color.FromRgb(0x61, 0xCC, 0xFD), 0, 0));
        grid.Children.Add(Pane(Color.FromRgb(0x51, 0xD4, 0xFF), Color.FromRgb(0x3F, 0xC6, 0xFF), 0, 2));
        grid.Children.Add(Pane(Color.FromRgb(0x43, 0xCA, 0xFF), Color.FromRgb(0x2F, 0xB9, 0xFF), 2, 0));
        grid.Children.Add(Pane(Color.FromRgb(0x2E, 0xB9, 0xFF), Color.FromRgb(0x1A, 0xA9, 0xFF), 2, 2));
        return grid;
    }

    private static BitmapImage? LoadNativeWindowsSearchIcon(bool isDark)
    {
        if (!_nativeSearchIconsLoaded)
        {
            _nativeSearchIconsLoaded = true;
            try
            {
                string sysAppsDir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    "SystemApps");

                string? iconsDir = System.IO.Path.Combine(
                    sysAppsDir,
                    "MicrosoftWindows.Client.Core_cw5n1h2txyewy",
                    "StartMenu",
                    "Assets",
                    "SearchIcons");

                if (!Directory.Exists(iconsDir))
                {
                    iconsDir = null;
                    if (Directory.Exists(sysAppsDir))
                    {
                        foreach (string dir in Directory.EnumerateDirectories(sysAppsDir, "MicrosoftWindows.Client.Core*"))
                        {
                            string candidate = System.IO.Path.Combine(dir, "StartMenu", "Assets", "SearchIcons");
                            if (Directory.Exists(candidate))
                            {
                                iconsDir = candidate;
                                break;
                            }
                        }
                    }
                }

                if (iconsDir != null)
                {
                    _nativeSearchIconDark = TryLoadIconFile(
                        iconsDir,
                        "SearchIconOffDark.scale-400.png",
                        "SearchIconOffDark.scale-200.png",
                        "SearchIconOffDark.scale-100.png");
                    _nativeSearchIconLight = TryLoadIconFile(
                        iconsDir,
                        "SearchIconOffLight.scale-400.png",
                        "SearchIconOffLight.scale-200.png",
                        "SearchIconOffLight.scale-100.png");
                }
            }
            catch
            {
                // Fall back silently to minimal WPF vector icon on restricted or older Windows builds.
            }
        }

        return isDark ? _nativeSearchIconDark : _nativeSearchIconLight;
    }

    private static BitmapImage? TryLoadIconFile(string dir, params string[] candidates)
    {
        foreach (string name in candidates)
        {
            string fullPath = System.IO.Path.Combine(dir, name);
            if (!File.Exists(fullPath)) continue;
            try
            {
                byte[] bytes = File.ReadAllBytes(fullPath);
                using var ms = new MemoryStream(bytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.StreamSource = ms;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                // Try next scale candidate.
            }
        }

        return null;
    }

    private static UIElement BuildWindowsSearchIcon(bool isDark, double imgSize, double fallbackSize)
    {
        BitmapImage? nativeBmp = LoadNativeWindowsSearchIcon(isDark);
        if (nativeBmp != null)
        {
            var img = new Image
            {
                Source = nativeBmp,
                Width = imgSize,
                Height = imgSize,
                Margin = new Thickness(1, 0, 0, 1),
                Stretch = Stretch.Uniform,
                Opacity = isDark ? 0.96 : 0.78,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Effect = isDark ? SearchIconShadowDark : SearchIconShadowLight,
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }

        var strokeBrush = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(isDark ? Color.FromArgb(0xF2, 0xF8, 0xFA, 0xFC) : Color.FromArgb(0xEA, 0x1E, 0x29, 0x3B), 0.00),
                new(isDark ? Color.FromArgb(0xDC, 0xD8, 0xE2, 0xEE) : Color.FromArgb(0xDC, 0x33, 0x41, 0x55), 1.00),
            })
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(3, 3),
            EndPoint = new Point(21, 21),
        };
        if (strokeBrush.CanFreeze) strokeBrush.Freeze();

        var canvas = new Canvas
        {
            Width = 24,
            Height = 24,
            SnapsToDevicePixels = false,
            UseLayoutRounding = false,
        };

        var ring = new Ellipse
        {
            Width = 13.5,
            Height = 13.5,
            Stroke = strokeBrush,
            StrokeThickness = 2.1,
            Fill = Brushes.Transparent,
        };
        Canvas.SetLeft(ring, 3.75);
        Canvas.SetTop(ring, 3.75);
        canvas.Children.Add(ring);

        canvas.Children.Add(new Line
        {
            X1 = 15.6,
            Y1 = 15.6,
            X2 = 20.1,
            Y2 = 20.1,
            Stroke = strokeBrush,
            StrokeThickness = 2.15,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        });

        var viewbox = new Viewbox
        {
            Width = fallbackSize,
            Height = fallbackSize,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = false,
            Child = canvas,
        };

        if (isDark)
        {
            viewbox.Effect = SearchFallbackShadowDark;
        }

        return viewbox;
    }

    private UIElement BuildAppIconVisual(DockAppDto app, string iconStyle)
    {
        BitmapImage? bmp = GetCachedIconBitmap(app.IconDataUrl);
        if (bmp == null)
        {
            return new Border
            {
                Width = _metrics.FallbackIconSize,
                Height = _metrics.FallbackIconSize,
                CornerRadius = new CornerRadius(_metrics.TileCornerRadius),
                Background = new SolidColorBrush(ParseAccentColor(app.IconAccentHex)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = app.Name.Length > 0 ? app.Name.Substring(0, 1).ToUpperInvariant() : "?",
                    FontFamily = UiFont,
                    FontSize = _metrics.FallbackFontSize,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
        }

        if (iconStyle.Equals("original", StringComparison.OrdinalIgnoreCase))
        {
            var img = new Image
            {
                Source = bmp,
                Width = _metrics.OriginalIconSize,
                Height = _metrics.OriginalIconSize,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Effect = OriginalAppIconShadow,
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }

        Color accent = ParseAccentColor(app.IconAccentHex);
        if (app.IconFullBleed)
        {
            var tile = new Border
            {
                Width = _metrics.TileIconSize,
                Height = _metrics.TileIconSize,
                CornerRadius = new CornerRadius(_metrics.TileCornerRadius),
                ClipToBounds = true,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill },
            };
            return tile;
        }

        bool useDarkTile = iconStyle.Equals("dark-tile", StringComparison.OrdinalIgnoreCase) || app.IconLightMono;
        Brush tileBg = useDarkTile
            ? new LinearGradientBrush(
                MixColors(Color.FromRgb(0x2E, 0x37, 0x4B), accent, 0.20),
                MixColors(Color.FromRgb(0x14, 0x19, 0x25), accent, 0.16),
                new Point(0, 0),
                new Point(1, 1))
            : new LinearGradientBrush(
                Colors.White,
                MixColors(Color.FromRgb(0xF2, 0xF6, 0xFC), accent, 0.20),
                new Point(0, 0),
                new Point(1, 1));

        var innerImg = new Image
        {
            Source = bmp,
            Stretch = Stretch.Uniform,
        };
        RenderOptions.SetBitmapScalingMode(innerImg, BitmapScalingMode.HighQuality);

        return new Border
        {
            Width = _metrics.TileIconSize,
            Height = _metrics.TileIconSize,
            CornerRadius = new CornerRadius(_metrics.TileCornerRadius),
            Padding = new Thickness(_metrics.TilePadding),
            Background = tileBg,
            BorderThickness = new Thickness(0.5),
            BorderBrush = new SolidColorBrush(useDarkTile ? Color.FromArgb(65, 255, 255, 255) : Color.FromArgb(40, 15, 23, 42)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = innerImg,
        };
    }

    private BitmapImage? GetCachedIconBitmap(string? dataUrl)
    {
        if (string.IsNullOrWhiteSpace(dataUrl)) return null;
        if (_iconCache.TryGetValue(dataUrl, out var cached)) return cached;

        try
        {
            int comma = dataUrl.IndexOf(',');
            if (comma < 0) return null;
            byte[] bytes = Convert.FromBase64String(dataUrl[(comma + 1)..]);
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = ms;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 96;
            bmp.EndInit();
            bmp.Freeze();

            if (_iconCache.Count >= MaxIconCacheEntries && _iconCacheOrder.TryDequeue(out string? oldKey))
            {
                _iconCache.Remove(oldKey);
            }
            _iconCache[dataUrl] = bmp;
            _iconCacheOrder.Enqueue(dataUrl);
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static Color ParseAccentColor(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            try
            {
                return (Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
            }
            catch { }
        }
        return Color.FromRgb(59, 130, 246);
    }

    private static Color MixColors(Color a, Color b, double ratioB)
    {
        double ratioA = 1.0 - ratioB;
        return Color.FromArgb(
            a.A,
            (byte)Math.Clamp(Math.Round(a.R * ratioA + b.R * ratioB), 0, 255),
            (byte)Math.Clamp(Math.Round(a.G * ratioA + b.G * ratioB), 0, 255),
            (byte)Math.Clamp(Math.Round(a.B * ratioA + b.B * ratioB), 0, 255));
    }

    private double GetSlotScreenCenterX(FrameworkElement el)
    {
        Point p = el.TranslatePoint(new Point(el.ActualWidth / 2.0, 0), this);
        return GetWindowLeftDip() + p.X;
    }

    private void DockPill_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_dragActive) return;
        _hoveredVisualIndex = -1;
        UpdateMagnification(_controller.PinnedStore.Settings.DockMagnification, _controller.PinnedStore.Settings.InvertedLayout);
        _controller.HideBarTooltip();
    }

    // ─── Window Geometry & WndProc ───────────────────────────────────────────
    private double GetWindowLeftDip()
    {
        var mon = MonitorService.GetTargetMonitor();
        var rc = _appBarManager.CurrentPhysicalBounds;
        return rc.Right > rc.Left ? rc.Left / mon.DpiScaleX : Left;
    }

    private double GetAnchorEdgeDip()
    {
        var mon = MonitorService.GetTargetMonitor();
        var rc = _appBarManager.CurrentPhysicalBounds;
        bool atTop = _appBarManager.CurrentEdge == AppBarDockEdge.Top;
        if (atTop)
        {
            return rc.Bottom > rc.Top ? rc.Bottom / mon.DpiScaleY : (mon.DipTop + AppBarManager.BottomBarDipHeight);
        }
        return rc.Bottom > rc.Top ? rc.Top / mon.DpiScaleY : (mon.DipBottom - AppBarManager.BottomBarDipHeight);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == (int)Win32Native.WM_MOUSEACTIVATE
            || (msg == (int)Win32Native.WM_ACTIVATE && (wParam.ToInt64() & 0xFFFF) != 0)
            || (msg == (int)Win32Native.WM_PARENTNOTIFY && (wParam.ToInt64() & 0xFFFF) == 0x0201))
        {
            _controller.NotifyDockInteracted();
        }

        if (msg == (int)Win32Native.WM_DPICHANGED)
        {
            MonitorService.Current?.NotifyDpiChanged();
        }

        if (_shellHookMsg != 0 && msg == (int)_shellHookMsg && wParam.ToInt32() == Win32Native.HSHELL_FLASH && lParam != IntPtr.Zero)
        {
            _controller.WindowTracker.NotifyWindowFlashing(lParam);
        }

        if (msg == (int)_appBarManager.CallbackMessage)
        {
            int abn = wParam.ToInt32();
            if (abn == 1) _appBarManager.UpdatePosition();
            else if (abn == 2) _controller.CheckFullscreenStateNow();
            handled = true;
        }

        return IntPtr.Zero;
    }

    public void Cleanup()
    {
        if (_disposed) return;
        _disposed = true;
        if (_shellHookRegistered && _hwnd != IntPtr.Zero)
        {
            Win32Native.DeregisterShellHookWindow(_hwnd);
            _shellHookRegistered = false;
        }
        _controller.NativeDockStateChanged -= OnControllerStateChanged;
        _iconCache.Clear();
        _iconCacheOrder.Clear();
        _appBarManager.Dispose();
    }
}
