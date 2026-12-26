using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SertachUI.Native;
using SertachUI.Services;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using Point = System.Windows.Point;

namespace SertachUI.Windows;

/// <summary>
/// Pure native WPF Top Status Bar replacing the TopBar WebView2 instance (zero Chromium overhead,
/// instant startup, real DWM Acrylic/transparent surface, adaptive left/right contrast, 1s clock timer).
/// </summary>
public partial class NativeTopBarWindow : Window
{
    private const int EmergencyRestoreHotkeyId = 0x5201;
    private const int LauncherHotkeyId = 0x5202;

    private readonly ShellController _controller;
    private readonly AppBarManager _appBarManager;
    private readonly Action _requestShutdown;
    private readonly DispatcherTimer _clockTimer;
    private readonly BitmapImage? _logoWhite;
    private readonly BitmapImage? _logoBlack;

    private IntPtr _hwnd;
    private bool _disposed;
    private bool _isLeftDarkBg = true;
    private bool _isRightDarkBg = true;
    private bool _dndStateInitialized;
    private bool _lastDndState;
    private string _appliedSizePreset = string.Empty;

    internal NativeTopBarWindow(ShellController controller, Action requestShutdown)
    {
        InitializeComponent();
        _controller = controller;
        _requestShutdown = requestShutdown;

        _logoWhite = LoadPackBitmap("pack://application:,,,/Assets/sertach-ui-logo-white.png");
        _logoBlack = LoadPackBitmap("pack://application:,,,/Assets/sertach-ui-logo-black.png");

        bool inverted = controller.PinnedStore.Settings.InvertedLayout;
        AppBarDockEdge initialEdge = inverted ? AppBarDockEdge.Bottom : AppBarDockEdge.Top;
        _appBarManager = new AppBarManager(initialEdge, AppBarManager.TopBarDipHeight);
        _appBarManager.Positioned += () => _controller.EnsureDynamicIslandAboveStatusBar();

        var mon = MonitorService.GetTargetMonitor();
        Left = mon.DipLeft;
        Width = mon.DipWidth;
        Height = AppBarManager.TopBarDipHeight;
        Top = initialEdge == AppBarDockEdge.Top
            ? mon.DipTop
            : Math.Max(mon.DipTop, mon.DipBottom - AppBarManager.TopBarDipHeight);

        _clockTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _clockTimer.Tick += (_, _) => UpdateClockText();

        _controller.NativeTopBarStateChanged += OnControllerStateChanged;

        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) =>
        {
            _appBarManager.UpdatePosition();
            _controller.SampleLuminanceNow();
            RefreshUi();
            _clockTimer.Start();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && !_disposed)
            {
                UpdateClockText();
                if (!_clockTimer.IsEnabled) _clockTimer.Start();
            }
            else
            {
                _clockTimer.Stop();
            }
        };
        ContentRendered += (_, _) => _appBarManager.UpdatePosition();
        Closing += (_, _) => Cleanup();
    }

    private static BitmapImage? LoadPackBitmap(string uri)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(uri, UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public void ApplyInvertedLayout(bool inverted, bool reserveWorkArea)
    {
        _appBarManager.SetEdge(inverted ? AppBarDockEdge.Bottom : AppBarDockEdge.Top, reserveWorkArea);
        RefreshUi();
    }

    public void ApplySizeHeight(double dipHeight)
    {
        _appBarManager.SetHeight(dipHeight);
        RefreshUi();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        ShellLogger.Info($"NativeTopBarWindow SourceInitialized hwnd=0x{_hwnd.ToInt64():X}");

        if (HwndSource.FromHwnd(_hwnd)?.CompositionTarget != null)
        {
            HwndSource.FromHwnd(_hwnd)!.CompositionTarget!.BackgroundColor = Colors.Transparent;
        }

        long exStyle = Win32Native.GetWindowLongPtr(_hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
        Win32Native.SetWindowLongPtr(
            _hwnd,
            Win32Native.GWL_EXSTYLE,
            new IntPtr(exStyle | Win32Native.WS_EX_TOOLWINDOW));

        _controller.ApplySurfaceToWindow(_hwnd, AppBarDockEdge.Top);

        bool hk = Win32Native.RegisterHotKey(
            _hwnd,
            EmergencyRestoreHotkeyId,
            Win32Native.MOD_CONTROL | Win32Native.MOD_ALT | Win32Native.MOD_SHIFT,
            Win32Native.VK_R);
        ShellLogger.Info($"Emergency hotkey registered={hk}");

        _controller.RegisterLauncherHotkeyHandler(ApplyLauncherHotkey);
        ApplyLauncherHotkey(_controller.PinnedStore.Settings.LauncherEnabled);

        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        _appBarManager.Register(this, reserveWorkArea: true);

        _controller.RegisterBar(
            AppBarDockEdge.Top,
            _hwnd,
            () =>
            {
                _controller.ApplySurfaceToWindow(_hwnd, AppBarDockEdge.Top);
                if (HwndSource.FromHwnd(_hwnd)?.CompositionTarget is { } ct)
                {
                    ct.BackgroundColor = Colors.Transparent;
                }
                RefreshUi();
                InvalidateVisual();
            },
            () => _appBarManager.UpdatePosition(force: true),
            hide => _appBarManager.SetFullscreenAutoHide(hide, restoreVisible: true),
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
        Dispatcher.BeginInvoke(RefreshUi);
    }

    private void ApplySizeVisuals(string? size)
    {
        string normalized = AppBarManager.NormalizeSizePreset(size);
        if (string.Equals(normalized, _appliedSizePreset, StringComparison.Ordinal)) return;
        _appliedSizePreset = normalized;

        double padX, btnH, logoBtnW, logoSize, narrowBtnW, iconBtnW;
        double chevFont, shotFont, volFont, netFont, searchFont, clockFont, dndSize, boltW, boltH, vecScale;

        switch (normalized)
        {
            case "small":
                padX = 9; btnH = 19; logoBtnW = 22; logoSize = 14; narrowBtnW = 21; iconBtnW = 23;
                chevFont = 9.8; shotFont = 11.5; volFont = 12; netFont = 12; searchFont = 11.2;
                clockFont = 11; dndSize = 9.5; boltW = 7.4; boltH = 9.5; vecScale = 0.92;
                break;
            case "large":
                padX = 12; btnH = 25; logoBtnW = 28; logoSize = 17; narrowBtnW = 26; iconBtnW = 29;
                chevFont = 12; shotFont = 14; volFont = 14.5; netFont = 14.5; searchFont = 13.5;
                clockFont = 13; dndSize = 12.0; boltW = 9.2; boltH = 12.0; vecScale = 1.12;
                break;
            default:
                padX = 10; btnH = 20; logoBtnW = 24; logoSize = 15; narrowBtnW = 23; iconBtnW = 25;
                chevFont = 10.5; shotFont = 12.5; volFont = 13; netFont = 13; searchFont = 12;
                clockFont = 12; dndSize = 10.5; boltW = 8.0; boltH = 10.5; vecScale = 1.0;
                break;
        }

        RootSurface.Padding = new Thickness(padX, 0, padX, 0);
        LogoBtn.Width = logoBtnW; LogoBtn.Height = btnH;
        LogoImage.Width = logoSize; LogoImage.Height = logoSize;
        TrayBtn.Width = narrowBtnW; TrayBtn.Height = btnH;
        WidgetsBtn.Width = narrowBtnW; WidgetsBtn.Height = btnH;
        ScreenshotBtn.Width = iconBtnW; ScreenshotBtn.Height = btnH;
        VolumeBtn.Width = iconBtnW; VolumeBtn.Height = btnH;
        BatteryBtn.Height = btnH;
        NetworkBtn.Width = iconBtnW; NetworkBtn.Height = btnH;
        SearchBtn.Width = iconBtnW; SearchBtn.Height = btnH;
        ControlCenterBtn.Width = iconBtnW; ControlCenterBtn.Height = btnH;
        ClockBtn.Height = btnH;

        TrayChevron.FontSize = chevFont;
        ScreenshotGlyph.FontSize = shotFont;
        VolumeGlyph.FontSize = volFont;
        NetworkFallbackGlyph.FontSize = netFont;
        WifiBaseGlyph.FontSize = netFont;
        WifiActiveGlyph.FontSize = netFont;
        SearchGlyph.FontSize = searchFont;
        ClockText.FontSize = clockFont;
        DndIndicatorGlyph.Width = dndSize;
        DndIndicatorGlyph.Height = dndSize;
        BatteryBolt.Width = boltW;
        BatteryBolt.Height = boltH;

        WidgetsIconScale.ScaleX = vecScale; WidgetsIconScale.ScaleY = vecScale;
        BatteryIconScale.ScaleX = vecScale; BatteryIconScale.ScaleY = vecScale;
        ControlCenterIconScale.ScaleX = vecScale; ControlCenterIconScale.ScaleY = vecScale;
    }

    private void RefreshUi()
    {
        if (_disposed) return;

        var settings = _controller.PinnedStore.Settings;
        ApplySizeVisuals(settings.TopBarSize);
        var sys = _controller.LastSystemStatus;
        string theme = settings.Theme ?? "adaptive";
        bool inverted = settings.InvertedLayout;
        bool isAdaptive = theme.Equals("adaptive", StringComparison.OrdinalIgnoreCase);
        bool isFloatingTransparent = isAdaptive || theme.Equals("scrim", StringComparison.OrdinalIgnoreCase);

        _isLeftDarkBg = isAdaptive ? !_controller.TopLuminance.Current.LeftLightBackdrop : !theme.Equals("light", StringComparison.OrdinalIgnoreCase);
        _isRightDarkBg = isAdaptive ? !_controller.TopLuminance.Current.RightLightBackdrop : !theme.Equals("light", StringComparison.OrdinalIgnoreCase);

        // Surface styling
        if (theme.Equals("light", StringComparison.OrdinalIgnoreCase))
        {
            RootSurface.Background = new LinearGradientBrush(
                Color.FromArgb(92, 255, 255, 255),
                Color.FromArgb(46, 235, 242, 252),
                new Point(0, inverted ? 1 : 0),
                new Point(0, inverted ? 0 : 1));
            RootSurface.BorderBrush = new SolidColorBrush(Color.FromArgb(22, 15, 23, 42));
            RootSurface.BorderThickness = inverted ? new Thickness(0, 1, 0, 0) : new Thickness(0, 0, 0, 1);
        }
        else if (theme.Equals("dark", StringComparison.OrdinalIgnoreCase))
        {
            RootSurface.Background = new LinearGradientBrush(
                Color.FromArgb(56, 12, 18, 32),
                Color.FromArgb(36, 8, 12, 24),
                new Point(0, inverted ? 1 : 0),
                new Point(0, inverted ? 0 : 1));
            RootSurface.BorderBrush = new SolidColorBrush(Color.FromArgb(36, 206, 228, 255));
            RootSurface.BorderThickness = inverted ? new Thickness(0, 1, 0, 0) : new Thickness(0, 0, 0, 1);
        }
        else if (theme.Equals("scrim", StringComparison.OrdinalIgnoreCase))
        {
            var g = new LinearGradientBrush
            {
                StartPoint = new Point(0, inverted ? 1 : 0),
                EndPoint = new Point(0, inverted ? 0 : 1),
            };
            g.GradientStops.Add(new GradientStop(Color.FromArgb(143, 4, 7, 15), 0.0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(56, 6, 10, 20), 0.6));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 6, 10, 20), 1.0));
            RootSurface.Background = g;
            RootSurface.BorderThickness = new Thickness(0);
        }
        else
        {
            var topLum = _controller.TopLuminance.Current;
            bool needDarkFade = (_isLeftDarkBg || _isRightDarkBg)
                && (topLum.LeftBusyBackdrop
                    || topLum.RightBusyBackdrop
                    || (_isLeftDarkBg && topLum.LeftMeanLum > 0.24)
                    || (_isRightDarkBg && topLum.RightMeanLum > 0.24));

            if (needDarkFade)
            {
                var fade = new LinearGradientBrush
                {
                    StartPoint = new Point(0, inverted ? 1 : 0),
                    EndPoint = new Point(0, inverted ? 0 : 1),
                };
                fade.GradientStops.Add(new GradientStop(Color.FromArgb(92, 6, 8, 14), 0.0));
                fade.GradientStops.Add(new GradientStop(Color.FromArgb(36, 6, 8, 14), 0.65));
                fade.GradientStops.Add(new GradientStop(Color.FromArgb(0, 6, 8, 14), 1.0));
                fade.Freeze();
                RootSurface.Background = fade;
            }
            else
            {
                RootSurface.Background = Brushes.Transparent;
            }
            RootSurface.BorderThickness = new Thickness(0);
        }

        // Foreground & hover brushes
        var leftFg = new SolidColorBrush(_isLeftDarkBg ? Color.FromArgb(240, 255, 255, 255) : Color.FromArgb(236, 15, 23, 42));
        var rightFg = new SolidColorBrush(_isRightDarkBg ? Color.FromArgb(240, 255, 255, 255) : Color.FromArgb(236, 15, 23, 42));
        Resources["BarHoverBg"] = new SolidColorBrush(_isRightDarkBg ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(24, 15, 23, 42));
        Resources["BarPressedBg"] = new SolidColorBrush(_isRightDarkBg ? Color.FromArgb(56, 255, 255, 255) : Color.FromArgb(40, 15, 23, 42));

        // Left logo
        LogoBtn.Foreground = leftFg;
        LogoImage.Source = _isLeftDarkBg ? _logoWhite : _logoBlack;
        LeftZonePanel.Effect = isFloatingTransparent ? GetContrastShadow(_isLeftDarkBg) : null;

        // Right zone foreground & shadow
        RightZonePanel.Effect = isFloatingTransparent ? GetContrastShadow(_isRightDarkBg) : null;
        TrayBtn.Foreground = rightFg;
        TrayChevron.Foreground = rightFg;
        TrayChevronRotate.Angle = inverted ? 180 : 0;
        WidgetsBtn.Foreground = rightFg;
        ScreenshotBtn.Foreground = rightFg;
        VolumeBtn.Foreground = rightFg;
        BatteryBtn.Foreground = rightFg;
        NetworkBtn.Foreground = rightFg;
        SearchBtn.Foreground = rightFg;
        ControlCenterBtn.Foreground = rightFg;
        ClockBtn.Foreground = rightFg;
        bool dndOn = _controller.Notifications.DoNotDisturb;
        DndIndicatorPath.Fill = new SolidColorBrush(_isRightDarkBg ? Color.FromRgb(165, 180, 252) : Color.FromRgb(79, 70, 229));
        if (!_dndStateInitialized)
        {
            _dndStateInitialized = true;
            _lastDndState = dndOn;
            DndIndicatorGlyph.Visibility = dndOn ? Visibility.Visible : Visibility.Collapsed;
            DndIndicatorGlyph.Opacity = dndOn ? 1.0 : 0.0;
            DndIndicatorScale.ScaleX = 1.0;
            DndIndicatorScale.ScaleY = 1.0;
            DndIndicatorRotate.Angle = 0.0;
        }
        else if (dndOn != _lastDndState)
        {
            _lastDndState = dndOn;
            SpringMotion.CancelByOwner(DndIndicatorGlyph);
            if (dndOn)
            {
                DndIndicatorGlyph.Visibility = Visibility.Visible;
                SpringMotion.AnimateFrom(DndIndicatorGlyph, "tb.dnd.op", 0.0, 1.0, SpringPreset.Snappy with { Precision = 0.01 }, v => DndIndicatorGlyph.Opacity = Math.Clamp(v, 0.0, 1.0));
                SpringMotion.AnimateFrom(DndIndicatorGlyph, "tb.dnd.sc", 0.5, 1.0, SpringPreset.Snappy with { Precision = 0.005 }, v =>
                {
                    DndIndicatorScale.ScaleX = v;
                    DndIndicatorScale.ScaleY = v;
                });
                SpringMotion.AnimateFrom(DndIndicatorGlyph, "tb.dnd.rot", -28.0, 0.0, SpringPreset.Snappy, v => DndIndicatorRotate.Angle = v);
            }
            else
            {
                double curOp = DndIndicatorGlyph.Opacity;
                double curSc = DndIndicatorScale.ScaleX;
                SpringMotion.AnimateFrom(DndIndicatorGlyph, "tb.dnd.op", curOp, 0.0, SpringPreset.QuickExit with { Precision = 0.02 }, v => DndIndicatorGlyph.Opacity = Math.Clamp(v, 0.0, 1.0), () =>
                {
                    if (!_lastDndState) DndIndicatorGlyph.Visibility = Visibility.Collapsed;
                });
                SpringMotion.AnimateFrom(DndIndicatorGlyph, "tb.dnd.sc", curSc, 0.55, SpringPreset.QuickExit with { Precision = 0.005 }, v =>
                {
                    DndIndicatorScale.ScaleX = v;
                    DndIndicatorScale.ScaleY = v;
                });
                SpringMotion.AnimateFrom(DndIndicatorGlyph, "tb.dnd.rot", 0.0, -20.0, SpringPreset.QuickExit, v => DndIndicatorRotate.Angle = v);
            }
        }
        NotifUnreadDot.Visibility = (!dndOn && _controller.Notifications.UnreadCount > 0) ? Visibility.Visible : Visibility.Collapsed;
        CcBottomPill.Fill = new SolidColorBrush(_isRightDarkBg ? Color.FromArgb(72, 255, 255, 255) : Color.FromArgb(52, 15, 23, 42));

        // Volume icon
        VolumeGlyph.Text = (sys.Muted || sys.Volume == 0) ? "\uE74F" : sys.Volume < 45 ? "\uE993" : "\uE995";

        // Battery pill
        if (sys.HasBattery)
        {
            BatteryBtn.Visibility = Visibility.Visible;
            var borderClr = _isRightDarkBg ? Color.FromArgb(192, 255, 255, 255) : Color.FromArgb(180, 15, 23, 42);
            BatteryShell.BorderBrush = new SolidColorBrush(borderClr);
            BatteryCap.Background = new SolidColorBrush(borderClr);
            double clampedPct = Math.Clamp(sys.BatteryPercent, 0, 100);
            BatteryFill.Width = Math.Max(0, 15.7 * (clampedPct / 100.0));
            BatteryFill.Background = sys.BatteryPercent <= 20
                ? new SolidColorBrush(Color.FromRgb(251, 113, 133))
                : sys.BatteryCharging
                    ? new SolidColorBrush(Color.FromRgb(52, 211, 153))
                    : new SolidColorBrush(_isRightDarkBg ? Colors.White : Color.FromRgb(15, 23, 42));
            BatteryBoltPath.Fill = new SolidColorBrush(_isRightDarkBg ? Color.FromRgb(52, 211, 153) : Color.FromRgb(5, 150, 105));
            BatteryBolt.Visibility = sys.BatteryCharging ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            BatteryBtn.Visibility = Visibility.Collapsed;
        }

        // Network icon
        string netType = sys.NetworkType ?? (sys.WifiConnected ? "wifi" : "none");
        if (netType == "ethernet")
        {
            WifiGlyphHost.Visibility = Visibility.Collapsed;
            NetworkFallbackGlyph.Visibility = Visibility.Visible;
            NetworkFallbackGlyph.Opacity = 1.0;
            NetworkFallbackGlyph.Text = "\uE839";
        }
        else if (netType == "wifi" && sys.WifiConnected)
        {
            NetworkFallbackGlyph.Visibility = Visibility.Collapsed;
            WifiGlyphHost.Visibility = Visibility.Visible;
            WifiActiveGlyph.Text = sys.WifiStrength switch
            {
                >= 3 => "\uE701",
                2 => "\uE874",
                1 => "\uE873",
                _ => "\uE872",
            };
        }
        else
        {
            WifiGlyphHost.Visibility = Visibility.Collapsed;
            NetworkFallbackGlyph.Visibility = Visibility.Visible;
            NetworkFallbackGlyph.Opacity = 0.78;
            NetworkFallbackGlyph.Text = "\uEB5E";
        }

        UpdateClockText();
    }

    private static readonly DropShadowEffect DarkBackdropShadow = CreateFrozenShadow(Colors.Black, 0.85, 5.0, 1.0);
    private static readonly DropShadowEffect LightBackdropShadow = CreateFrozenShadow(Colors.White, 0.90, 5.0, 0.0);

    private static DropShadowEffect CreateFrozenShadow(Color color, double opacity, double blurRadius, double shadowDepth)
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

    private static DropShadowEffect GetContrastShadow(bool darkBackdrop) =>
        darkBackdrop ? DarkBackdropShadow : LightBackdropShadow;

    private void UpdateClockText()
    {
        var now = DateTime.Now;
        ClockText.Text = now.ToString("ddd d MMM HH:mm", Loc.Culture).Replace(".", string.Empty);
    }

    private double GetElementScreenCenterX(FrameworkElement el)
    {
        var mon = MonitorService.GetTargetMonitor();
        Point p = el.TranslatePoint(new Point(el.ActualWidth / 2.0, 0), this);
        return GetWindowLeftDip() + p.X;
    }

    // ─── Event Handlers ──────────────────────────────────────────────────────
    private void LogoBtn_Click(object sender, RoutedEventArgs e)
    {
        _controller.HideBarTooltip();
        _controller.OpenSettingsWindow(0);
    }

    private void TrayBtn_Click(object sender, RoutedEventArgs e) =>
        _controller.OpenStatusFlyoutFromBar(StatusFlyoutMode.SystemTray, GetElementScreenCenterX(TrayBtn), fromStatusBar: true);

    private void WidgetsBtn_Click(object sender, RoutedEventArgs e)
    {
        _controller.HideBarTooltip();
        _controller.OpenWidgetGallery();
    }

    private void ScreenshotBtn_Click(object sender, RoutedEventArgs e) =>
        _controller.TriggerScreenshotFromBar();

    private void VolumeBtn_Click(object sender, RoutedEventArgs e) =>
        _controller.OpenStatusFlyoutFromBar(StatusFlyoutMode.Volume, GetElementScreenCenterX(VolumeBtn), fromStatusBar: true);

    private void VolumeBtn_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _controller.ToggleMuteFromBar();
    }

    private void VolumeBtn_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        int delta = e.Delta > 0 ? 4 : -4;
        int nextVol = Math.Clamp(_controller.LastSystemStatus.Volume + delta, 0, 100);
        _controller.AdjustVolumeFromBar(nextVol);
        _controller.ShowBarVolumeHud(nextVol, nextVol == 0, GetElementScreenCenterX(VolumeBtn), fromStatusBar: true);
    }

    private void BatteryBtn_Click(object sender, RoutedEventArgs e) =>
        _controller.OpenStatusFlyoutFromBar(StatusFlyoutMode.Battery, GetElementScreenCenterX(BatteryBtn), fromStatusBar: true);

    private void NetworkBtn_Click(object sender, RoutedEventArgs e) =>
        _controller.OpenStatusFlyoutFromBar(StatusFlyoutMode.Wifi, GetElementScreenCenterX(NetworkBtn), fromStatusBar: true);

    private void ApplyLauncherHotkey(bool enabled)
    {
        if (_hwnd == IntPtr.Zero || _disposed) return;
        Win32Native.UnregisterHotKey(_hwnd, LauncherHotkeyId);
        if (enabled)
        {
            string preset = _controller.PinnedStore.Settings.LauncherHotkey ?? "Alt+Space";
            uint mods = preset switch
            {
                "Ctrl+Space" => Win32Native.MOD_CONTROL | Win32Native.MOD_NOREPEAT,
                "Ctrl+Shift+Space" => Win32Native.MOD_CONTROL | Win32Native.MOD_SHIFT | Win32Native.MOD_NOREPEAT,
                "Alt+Shift+Space" => Win32Native.MOD_ALT | Win32Native.MOD_SHIFT | Win32Native.MOD_NOREPEAT,
                _ => Win32Native.MOD_ALT | Win32Native.MOD_NOREPEAT,
            };
            bool ok = Win32Native.RegisterHotKey(_hwnd, LauncherHotkeyId, mods, Win32Native.VK_SPACE);
            ShellLogger.Info($"Launcher hotkey ({preset}) registered={ok}");
        }
    }

    private void SearchBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_controller.PinnedStore.Settings.LauncherEnabled)
        {
            _controller.ToggleSpotlightLauncher(fromBarClick: true);
            return;
        }
        _controller.OpenStatusFlyoutFromBar(StatusFlyoutMode.Search, GetElementScreenCenterX(SearchBtn), fromStatusBar: true);
    }

    private void ControlCenterBtn_Click(object sender, RoutedEventArgs e) =>
        _controller.OpenStatusFlyoutFromBar(StatusFlyoutMode.ControlCenter, GetElementScreenCenterX(ControlCenterBtn), fromStatusBar: true);

    private void ClockBtn_Click(object sender, RoutedEventArgs e) =>
        _controller.OpenStatusFlyoutFromBar(StatusFlyoutMode.Calendar, GetElementScreenCenterX(ClockBtn), fromStatusBar: true);

    private void LogoBtn_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e) =>
        _controller.ShowBarTooltip(Loc.T("topbar.sertachUISettingsTooltip"), GetElementScreenCenterX(LogoBtn), fromStatusBar: true);

    private void WidgetsBtn_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e) =>
        _controller.ShowBarTooltip(Loc.T("widgetLib.modalTitle"), GetElementScreenCenterX(WidgetsBtn), fromStatusBar: true);

    private void ScreenshotBtn_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e) =>
        _controller.ShowBarTooltip(Loc.T("topbar.screenshotTooltip"), GetElementScreenCenterX(ScreenshotBtn), fromStatusBar: true);

    private void VolumeBtn_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var sys = _controller.LastSystemStatus;
        _controller.ShowBarTooltip(Loc.T("topbar.volumeTooltip", sys.Muted ? 0 : sys.Volume), GetElementScreenCenterX(VolumeBtn), fromStatusBar: true);
    }

    private void BatteryBtn_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var sys = _controller.LastSystemStatus;
        _controller.ShowBarTooltip(Loc.T("topbar.batteryTooltip", sys.BatteryPercent, sys.BatteryRemainingText), GetElementScreenCenterX(BatteryBtn), fromStatusBar: true);
    }

    private void NetworkBtn_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var sys = _controller.LastSystemStatus;
        string netType = sys.NetworkType ?? (sys.WifiConnected ? "wifi" : "none");
        string tip = netType == "ethernet"
            ? Loc.T("system.ethernetWired")
            : netType == "wifi" && sys.WifiConnected
                ? (sys.WifiSignalPercent > 0
                    ? Loc.T("topbar.wifiTooltipSignal", sys.WifiSsid, sys.WifiSignalPercent)
                    : Loc.T("topbar.wifiTooltip", sys.WifiSsid))
                : Loc.T("system.noInternetConnection");
        _controller.ShowBarTooltip(tip, GetElementScreenCenterX(NetworkBtn), fromStatusBar: true);
    }

    private void SearchBtn_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e) =>
        _controller.ShowBarTooltip(Loc.T("topbar.searchTooltip"), GetElementScreenCenterX(SearchBtn), fromStatusBar: true);

    private void ControlCenterBtn_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e) =>
        _controller.ShowBarTooltip(Loc.T("topbar.controlCenterTooltip"), GetElementScreenCenterX(ControlCenterBtn), fromStatusBar: true);

    private void ClockBtn_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e) =>
        _controller.ShowBarTooltip(DateTime.Now.ToString("D", Loc.Culture), GetElementScreenCenterX(ClockBtn), fromStatusBar: true);

    private void BarItem_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) =>
        _controller.HideBarTooltip();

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
            return rc.Bottom > rc.Top ? rc.Bottom / mon.DpiScaleY : (mon.DipTop + AppBarManager.TopBarDipHeight);
        }
        return rc.Bottom > rc.Top ? rc.Top / mon.DpiScaleY : (mon.DipBottom - AppBarManager.TopBarDipHeight);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == (int)Win32Native.WM_ACTIVATE && (wParam.ToInt64() & 0xFFFF) != 0)
        {
            _controller.EnsureDynamicIslandAboveStatusBar();
        }

        if (msg == Win32Native.WM_HOTKEY && wParam.ToInt32() == EmergencyRestoreHotkeyId)
        {
            handled = true;
            _requestShutdown();
            return IntPtr.Zero;
        }

        if (msg == Win32Native.WM_HOTKEY && wParam.ToInt32() == LauncherHotkeyId)
        {
            handled = true;
            _controller.ToggleSpotlightLauncher();
            return IntPtr.Zero;
        }

        if (msg == (int)Win32Native.WM_DPICHANGED)
        {
            MonitorService.Current?.NotifyDpiChanged();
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
        _clockTimer.Stop();
        SpringMotion.CancelByOwner(DndIndicatorGlyph);
        _controller.NativeTopBarStateChanged -= OnControllerStateChanged;

        if (_hwnd != IntPtr.Zero)
        {
            Win32Native.UnregisterHotKey(_hwnd, EmergencyRestoreHotkeyId);
            Win32Native.UnregisterHotKey(_hwnd, LauncherHotkeyId);
        }

        _appBarManager.Dispose();
    }
}
