using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SertachUI.Models;
using SertachUI.Native;
using SertachUI.Services;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;
using PasswordBox = System.Windows.Controls.PasswordBox;

namespace SertachUI.Windows;

internal enum StatusFlyoutMode
{
    None,
    ControlCenter,
    Wifi,
    Battery,
    Volume,
    Calendar,
    Search,
    SystemTray,
}

/// <summary>
/// Single reusable Windows 11 Fluent Acrylic flyout anchored cleanly to SertachUI's Status Bar.
/// Uses authentic Windows 11 DWMSBT_TRANSIENTWINDOW Acrylic + DWMWCP_ROUND corners + Segoe Fluent Icons,
/// sliding DOWN from top in Standart Mod and UP from bottom in Ters Mod, with dedicated real-hardware
/// panels for Wi-Fi, Volume/Output Devices, Battery/Power Modes, Control Center, Calendar, and Search.
/// Zero idle CPU timers when closed; zero extra WebView2 processes.
/// </summary>
public partial class StatusFlyoutWindow : Window
{
    private sealed record SearchEntry(string Name, string Subtitle, string TargetPath, string? FallbackGlyph = null);

    private static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Segoe UI");
    private static readonly FontFamily FluentIconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly Style CleanButtonStyle = CreateCleanButtonStyle();
    private const double PadLeft = 24.0;
    private const double PadTop = 20.0;
    private const double CardCornerRadius = 12.0;

    private readonly ShellController _controller;
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _deferredDeactivateTimer;
    private readonly DispatcherTimer _nativeTrayMenuWatchTimer;

    private IntPtr _hwnd;
    private StatusFlyoutMode _currentMode = StatusFlyoutMode.None;
    private DateTime _lastClosedUtc = DateTime.MinValue;
    private StatusFlyoutMode _lastClosedMode = StatusFlyoutMode.None;
    private bool _isDark = true;
    private bool _openBelow = true;
    private double _anchorEdgeDipY = 26;
    private double? _anchorCenterDipX;
    private bool _isClosing;
    internal StatusFlyoutMode CurrentMode => _currentMode;
    private int _closeSeq;
    private int _pendingHorizontalSlideDir;
    private bool _animateExpandedWifiCard;
    private bool _animateSelectedTrayCard;
    private int _calendarSlideDir;
    private DateTime _calendarMonth = new(DateTime.Now.Year, DateTime.Now.Month, 1);
    private TextBlock? _liveClockText;
    private TextBlock? _liveTimerCountdownText;
    private TextBlock? _notifEmptyText;
    private DateTime _lastBrightnessApplyUtc = DateTime.MinValue;
    private DateTime _wifiRefreshAnimationUntilUtc = DateTime.MinValue;
    private string? _wifiActionPendingSsid;
    private PasswordBox? _wifiPasswordBox;
    private TextBox? _wifiPasswordPlainBox;
    private string _wifiPassword = string.Empty;
    private string? _wifiPasswordSsid;
    private bool _wifiPasswordVisible;
    private string? _wifiForcePasswordSsid;
    private string? _wifiConnectionErrorSsid;
    private string? _wifiConnectionErrorKey;
    private List<SearchEntry>? _cachedSearchIndex;
    private const int MaxSearchIconCacheEntries = 128;
    private readonly Dictionary<string, ImageSource?> _searchIconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _searchIconCacheOrder = new();
    private string? _selectedWifiSsid;
    private bool _wifiAutoConnect = true;
    private string? _selectedTrayExePath;
    private bool _keepOpenForNativeTrayMenu;
    private DateTime _keepOpenUntilUtc = DateTime.MinValue;
    private IntPtr _activeNativeTrayMenuHwnd = IntPtr.Zero;
    private Win32Native.RECT _activeNativeTrayMenuRect;

    internal StatusFlyoutWindow(ShellController controller)
    {
        InitializeComponent();
        _controller = controller;

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) =>
        {
            if (_currentMode == StatusFlyoutMode.Calendar && IsVisible)
            {
                if (_liveClockText != null)
                {
                    _liveClockText.Text = DateTime.Now.ToString("HH:mm:ss", Loc.Culture);
                }
                if (_liveTimerCountdownText != null)
                {
                    var t = _controller.IslandTimer.Current;
                    if (t.IsActive)
                    {
                        var ts = TimeSpan.FromSeconds(Math.Max(0, t.RemainingSeconds));
                        _liveTimerCountdownText.Text = ts.Hours > 0
                            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                            : $"{ts.Minutes}:{ts.Seconds:D2}";
                    }
                    else
                    {
                        _liveTimerCountdownText = null;
                        RenderAndPosition(animateEntrance: false);
                    }
                }
            }
        };

        _deferredDeactivateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _deferredDeactivateTimer.Tick += (_, _) =>
        {
            _deferredDeactivateTimer.Stop();
            if (IsVisible && !IsActive && !_keepOpenForNativeTrayMenu)
            {
                CloseFlyout();
            }
        };

        _nativeTrayMenuWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        _nativeTrayMenuWatchTimer.Tick += (_, _) =>
        {
            if (!_keepOpenForNativeTrayMenu || !IsVisible)
            {
                _nativeTrayMenuWatchTimer.Stop();
                return;
            }

            if (_activeNativeTrayMenuHwnd != IntPtr.Zero)
            {
                bool stillVisible = Win32Native.IsWindow(_activeNativeTrayMenuHwnd)
                    && Win32Native.IsWindowVisible(_activeNativeTrayMenuHwnd)
                    && !(Win32Native.DwmGetWindowAttribute(_activeNativeTrayMenuHwnd, Win32Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0);

                if (stillVisible)
                {
                    Win32Native.GetWindowRect(_activeNativeTrayMenuHwnd, out _activeNativeTrayMenuRect);
                    return; // Native tray context menu is still open -> keep our SystemTray drawer visible!
                }

                // Native tray menu just closed — determine whether user clicked ANOTHER icon inside our drawer
                var lastMenuRc = _activeNativeTrayMenuRect;
                _nativeTrayMenuWatchTimer.Stop();
                _keepOpenForNativeTrayMenu = false;
                _activeNativeTrayMenuHwnd = IntPtr.Zero;
                _activeNativeTrayMenuRect = default;

                bool clickedElsewhereInsideDrawer = Win32Native.GetCursorPos(out var pt)
                    && IsPointInsideSelf(pt)
                    && !IsPointInsideRect(pt, lastMenuRc);

                if (clickedElsewhereInsideDrawer)
                {
                    // User dismissed the menu by clicking inside our SystemTray drawer (e.g. another icon)
                    // Keep the drawer open and re-activate it cleanly so the next click works immediately!
                    Activate();
                    return;
                }

                _controller.TrayApps.EnsureOverflowClosedAsync();
                if (!IsActive)
                {
                    CloseFlyout();
                }
                return;
            }

            if (DateTime.UtcNow >= _keepOpenUntilUtc)
            {
                _nativeTrayMenuWatchTimer.Stop();
                _keepOpenForNativeTrayMenu = false;
                _controller.TrayApps.EnsureOverflowClosedAsync();
                if (!IsActive)
                {
                    CloseFlyout();
                }
            }
        };

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = Win32Native.GetWindowLongPtr(_hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
            Win32Native.SetWindowLongPtr(_hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(ex | Win32Native.WS_EX_TOOLWINDOW));
        };

        Activated += (_, _) =>
        {
            _deferredDeactivateTimer.Stop();
            _controller.KeepStatusBarOnTop();
        };
        Deactivated += (_, _) =>
        {
            if (!IsVisible || _isClosing) return;

            // Keep SystemTray drawer open while an app's native right-click menu is open on top of it
            if (_keepOpenForNativeTrayMenu)
            {
                bool menuAlive = _activeNativeTrayMenuHwnd != IntPtr.Zero
                    && Win32Native.IsWindow(_activeNativeTrayMenuHwnd)
                    && Win32Native.IsWindowVisible(_activeNativeTrayMenuHwnd);
                if (menuAlive || DateTime.UtcNow < _keepOpenUntilUtc)
                {
                    return;
                }
                _keepOpenForNativeTrayMenu = false;
                _activeNativeTrayMenuHwnd = IntPtr.Zero;
                _nativeTrayMenuWatchTimer.Stop();
            }

            // When user clicks another button on the Status Bar, defer hiding briefly so synchronous
            // ShowWindow(SW_HIDE) doesn't cancel WebView2's mouseup/click event on the target button!
            if (Win32Native.GetCursorPos(out var pt) && _controller.IsPointInsideStatusBar(pt))
            {
                _deferredDeactivateTimer.Stop();
                _deferredDeactivateTimer.Start();
                return;
            }
            CloseFlyout();
        };
        SizeChanged += (_, _) =>
        {
            if (IsVisible && !_openBelow && !_isClosing && RootSurface.ActualHeight > 0)
            {
                double dpiY = VisualTreeHelper.GetDpi(this).DpiScaleY;
                Top = SnapDip(Math.Max(10, _anchorEdgeDipY - RootSurface.ActualHeight - 8) - PadTop, dpiY);
            }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseFlyout();
            }
        };
        Closed += (_, _) => SpringMotion.CancelByOwner(this);
    }

    internal void ToggleOrOpen(
        StatusFlyoutMode mode,
        double? anchorCenterDipX,
        double barEdgeDipY,
        bool isDark,
        bool openBelow)
    {
        _deferredDeactivateTimer.Stop();

        if (IsVisible && !_isClosing && _currentMode == mode)
        {
            _lastClosedMode = StatusFlyoutMode.None;
            CloseFlyout();
            return;
        }

        if (IsVisible && _isClosing && _currentMode == mode)
        {
            return;
        }

        if (!IsVisible && _lastClosedMode == mode && (DateTime.UtcNow - _lastClosedUtc).TotalMilliseconds < 260)
        {
            _lastClosedMode = StatusFlyoutMode.None;
            return;
        }

        bool wasVisible = IsVisible && !_isClosing;
        double prevLeft = Left + PadLeft;
        StatusFlyoutMode prevMode = _currentMode;

        if (_isClosing)
        {
            _isClosing = false;
            _closeSeq++;
            SpringMotion.CancelByOwner(this);
        }

        bool animateEntrance = !wasVisible || prevMode != mode;
        _pendingHorizontalSlideDir = 0;
        if (animateEntrance)
        {
            ClearOutgoingSnapshot();
        }
        _currentMode = mode;
        _isDark = isDark;
        _openBelow = openBelow;
        _anchorEdgeDipY = barEdgeDipY;
        _anchorCenterDipX = anchorCenterDipX;
        _calendarMonth = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
        _selectedWifiSsid = null;
        _selectedTrayExePath = null;
        if (mode == StatusFlyoutMode.Calendar)
        {
            _controller.Notifications.MarkAllRead();
        }

        RenderAndPosition(animateEntrance, wasVisible, prevLeft, prevMode);
    }

    public void CloseFlyout(bool immediate = false)
    {
        bool wasSystemTray = _currentMode == StatusFlyoutMode.SystemTray;
        if (_currentMode == StatusFlyoutMode.Wifi)
        {
            ClearWifiPassword();
        }
        _deferredDeactivateTimer.Stop();
        _nativeTrayMenuWatchTimer.Stop();
        _keepOpenForNativeTrayMenu = false;
        _activeNativeTrayMenuHwnd = IntPtr.Zero;
        _activeNativeTrayMenuRect = default;
        _clockTimer.Stop();
        _liveClockText = null;
        _liveTimerCountdownText = null;
        _notifEmptyText = null;

        if (!IsVisible)
        {
            _isClosing = false;
            _currentMode = StatusFlyoutMode.None;
            return;
        }

        if (_isClosing && !immediate)
        {
            return;
        }

        if (immediate)
        {
            SpringMotion.CancelByOwner(this);
            ClearOutgoingSnapshot();
            _isClosing = false;
            _closeSeq++;
            BeginAnimation(TopProperty, null);
            AnimatedRoot.BeginAnimation(OpacityProperty, null);
            SlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
            ResetVisualTransforms();
            _lastClosedMode = _currentMode;
            _lastClosedUtc = DateTime.UtcNow;
            Hide();
            _currentMode = StatusFlyoutMode.None;
            if (wasSystemTray)
            {
                _controller.TrayApps.EnsureOverflowClosedAsync();
            }
            return;
        }

        _isClosing = true;
        int seq = ++_closeSeq;
        _lastClosedMode = _currentMode;
        _lastClosedUtc = DateTime.UtcNow;
        SpringMotion.CancelByOwner(this);

        RootScaleTransform.ScaleX = 1.0;
        RootScaleTransform.ScaleY = 1.0;
        AnimatedRoot.Opacity = 1.0;
        RootSurface.Opacity = 1.0;

        FlyoutFrame.RenderTransformOrigin = _openBelow
            ? new System.Windows.Point(0.5, 0.0)
            : new System.Windows.Point(0.5, 1.0);

        double exitY = _openBelow ? -14.0 : 14.0;
        double exitVelY = _openBelow ? -42.0 : 42.0;
        SpringMotion.Animate(
            this,
            "frame.y",
            FrameSlideTransform.Y,
            exitY,
            SpringPreset.Dismiss,
            v => FrameSlideTransform.Y = v,
            initialVelocity: exitVelY);
        SpringMotion.Animate(
            this,
            "frame.scale",
            FrameScaleTransform.ScaleX,
            0.965,
            SpringPreset.Dismiss with { Precision = 0.002 },
            v =>
            {
                FrameScaleTransform.ScaleX = v;
                FrameScaleTransform.ScaleY = v;
            });
        SpringMotion.Animate(
            this,
            "frame.opacity",
            FlyoutFrame.Opacity,
            0.0,
            SpringPreset.Dismiss with { Precision = 0.015 },
            v => FlyoutFrame.Opacity = Math.Clamp(v, 0.0, 1.0),
            () =>
            {
                if (!_isClosing || seq != _closeSeq) return;
                _isClosing = false;
                Hide();
                ResetVisualTransforms();
                _currentMode = StatusFlyoutMode.None;
                if (wasSystemTray)
                {
                    _controller.TrayApps.EnsureOverflowClosedAsync();
                }
            },
            initialVelocity: -1.4);
    }

    private void RootSurface_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = Math.Max(0, RootSurface.ActualWidth - 2);
        double h = Math.Max(0, RootSurface.ActualHeight - 2);
        if (w <= 0 || h <= 0) return;
        double r = CardCornerRadius - 1;
        var clip = new RectangleGeometry(new Rect(0, 0, w, h), r, r);
        clip.Freeze();
        CardInnerClip.Clip = clip;
    }

    private static double SnapDip(double dip, double dpiScale) =>
        dpiScale > 0 ? Math.Round(dip * dpiScale) / dpiScale : Math.Round(dip);

    private void ResetVisualTransforms()
    {
        ClearOutgoingSnapshot();
        FlyoutFrame.Opacity = 1.0;
        FrameScaleTransform.ScaleX = 1.0;
        FrameScaleTransform.ScaleY = 1.0;
        FrameSlideTransform.X = 0.0;
        FrameSlideTransform.Y = 0.0;
        RootSurface.Opacity = 1.0;
        AnimatedRoot.Opacity = 1.0;
        RootScaleTransform.ScaleX = 1.0;
        RootScaleTransform.ScaleY = 1.0;
        SlideTransform.X = 0.0;
        SlideTransform.Y = 0.0;
        ContentHost.Opacity = 1.0;
        ContentScaleTransform.ScaleX = 1.0;
        ContentScaleTransform.ScaleY = 1.0;
        ContentSlideTransform.X = 0.0;
        ContentSlideTransform.Y = 0.0;
    }

    private void ClearOutgoingSnapshot()
    {
        SpringMotion.Cancel(this, "out.x");
        SpringMotion.Cancel(this, "out.opacity");
        OutgoingSnapshot.Source = null;
        OutgoingSnapshot.Visibility = Visibility.Collapsed;
        OutgoingSnapshot.Opacity = 0.0;
        OutgoingSlideTransform.X = 0.0;
        OutgoingSlideTransform.Y = 0.0;
    }

    private bool CaptureOutgoingSnapshot()
    {
        try
        {
            double w = AnimatedRoot.ActualWidth;
            double h = AnimatedRoot.ActualHeight;
            if (w < 10 || h < 10) return false;

            var dpi = VisualTreeHelper.GetDpi(this);
            int pxW = Math.Max(1, (int)Math.Ceiling(w * dpi.DpiScaleX));
            int pxH = Math.Max(1, (int)Math.Ceiling(h * dpi.DpiScaleY));
            var rtb = new RenderTargetBitmap(pxW, pxH, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            rtb.Render(AnimatedRoot);
            rtb.Freeze();

            OutgoingSnapshot.Source = rtb;
            OutgoingSnapshot.Width = w;
            OutgoingSnapshot.Height = h;
            OutgoingSnapshot.Opacity = 1.0;
            OutgoingSlideTransform.X = 0.0;
            OutgoingSlideTransform.Y = 0.0;
            OutgoingSnapshot.Visibility = Visibility.Visible;
            return true;
        }
        catch
        {
            ClearOutgoingSnapshot();
            return false;
        }
    }

    private bool IsPointInsideSelf(Win32Native.POINT pt)
    {
        if (IsVisible && RootSurface.IsLoaded && RootSurface.ActualWidth > 0 && RootSurface.ActualHeight > 0)
        {
            var topLeft = RootSurface.PointToScreen(new System.Windows.Point(0, 0));
            var bottomRight = RootSurface.PointToScreen(new System.Windows.Point(RootSurface.ActualWidth, RootSurface.ActualHeight));
            var rc = new Win32Native.RECT
            {
                Left = (int)Math.Floor(topLeft.X),
                Top = (int)Math.Floor(topLeft.Y),
                Right = (int)Math.Ceiling(bottomRight.X),
                Bottom = (int)Math.Ceiling(bottomRight.Y),
            };
            return IsPointInsideRect(pt, rc);
        }
        if (_hwnd == IntPtr.Zero || !Win32Native.GetWindowRect(_hwnd, out var fallbackRc)) return false;
        return IsPointInsideRect(pt, fallbackRc);
    }

    private static bool IsPointInsideRect(Win32Native.POINT pt, Win32Native.RECT rc)
    {
        return rc.Right > rc.Left
            && rc.Bottom > rc.Top
            && pt.X >= rc.Left
            && pt.X <= rc.Right
            && pt.Y >= rc.Top
            && pt.Y <= rc.Bottom;
    }

    public void InvalidateLocalizedCaches()
    {
        _cachedSearchIndex = null;
        if (IsVisible)
        {
            RenderAndPosition(animateEntrance: false);
        }
    }

    private void RenderAndPosition(
        bool animateEntrance,
        bool? wasVisibleOverride = null,
        double? prevLeftOverride = null,
        StatusFlyoutMode? prevModeOverride = null)
    {
        bool wasVisible = wasVisibleOverride ?? (IsVisible && !_isClosing);
        double prevLeft = prevLeftOverride ?? (Left + PadLeft);
        StatusFlyoutMode prevMode = prevModeOverride ?? _currentMode;

        FlowDirection = Loc.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
        _clockTimer.Stop();
        _liveClockText = null;
        _liveTimerCountdownText = null;
        _notifEmptyText = null;
        ContentHost.Children.Clear();
        FooterHost.Children.Clear();
        ApplySurfaceTheme(_isDark);

        RootSurface.Width = _currentMode switch
        {
            StatusFlyoutMode.Volume => 336,
            StatusFlyoutMode.Battery => 336,
            StatusFlyoutMode.Wifi => 360,
            StatusFlyoutMode.Calendar => 348,
            StatusFlyoutMode.Search => 368,
            StatusFlyoutMode.SystemTray => 284,
            _ => 356,
        };

        var sys = _controller.SystemStatus.ReadStatus(
            _controller.WindowTracker.LastExternalForegroundWindow,
            _controller.TaskbarGuard.IsTaskbarHidden);

        switch (_currentMode)
        {
            case StatusFlyoutMode.ControlCenter:
                BuildControlCenter(sys);
                break;
            case StatusFlyoutMode.Wifi:
                BuildWifiPanel(sys);
                break;
            case StatusFlyoutMode.Battery:
                BuildBatteryPanel(sys);
                break;
            case StatusFlyoutMode.Volume:
                BuildVolumePanel(sys);
                break;
            case StatusFlyoutMode.Calendar:
                BuildCalendarPanel();
                _clockTimer.Start();
                break;
            case StatusFlyoutMode.Search:
                BuildSearchPanel();
                break;
            case StatusFlyoutMode.SystemTray:
                BuildSystemTrayPanel();
                break;
        }

        FooterSurface.Visibility = FooterHost.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var mon = MonitorService.GetTargetMonitor();
        double minX = mon.DipLeft + 10;
        double minY = mon.DipTop + 10;
        double screenH = mon.DipHeight;

        // Pre-hide the incoming state BEFORE UpdateLayout() so zero un-animated frames flash
        if (animateEntrance && wasVisible && _pendingHorizontalSlideDir != 0)
        {
            AnimatedRoot.Opacity = 0.0;
            SlideTransform.X = _pendingHorizontalSlideDir * 12.0;
            SlideTransform.Y = 0.0;
        }
        else if (animateEntrance)
        {
            ClearOutgoingSnapshot();
            FlyoutFrame.RenderTransformOrigin = _openBelow
                ? new System.Windows.Point(0.5, 0.0)
                : new System.Windows.Point(0.5, 1.0);
            FlyoutFrame.Opacity = 0.0;
            FrameSlideTransform.Y = _openBelow
                ? (wasVisible ? -10.0 : -14.0)
                : (wasVisible ? 10.0 : 14.0);
            double preScale = wasVisible ? 0.975 : 0.965;
            FrameScaleTransform.ScaleX = preScale;
            FrameScaleTransform.ScaleY = preScale;
            RootSurface.Opacity = 1.0;
            AnimatedRoot.Opacity = 1.0;
            SlideTransform.X = 0.0;
            SlideTransform.Y = 0.0;
            ContentSlideTransform.X = 0.0;
            ContentSlideTransform.Y = 0.0;
            ContentHost.Opacity = 1.0;
        }

        // Pre-position before first Show() and start invisible so the window never flashes at (0,0) or pops in raw
        if (!IsVisible)
        {
            RootScaleTransform.ScaleX = 1.0;
            RootScaleTransform.ScaleY = 1.0;
            RootSurface.Measure(new System.Windows.Size(RootSurface.Width, screenH));
            double estW = RootSurface.Width;
            double estH = Math.Max(140, RootSurface.DesiredSize.Height);
            double preVisualLeft = _anchorCenterDipX.HasValue
                ? _anchorCenterDipX.Value - estW / 2.0
                : mon.DipRight - estW - 10;
            preVisualLeft = Math.Clamp(preVisualLeft, minX, Math.Max(minX, mon.DipRight - estW - 10));
            double preVisualTop = _openBelow
                ? Math.Clamp(_anchorEdgeDipY + 8, minY, Math.Max(minY, mon.DipBottom - estH - 10))
                : Math.Max(minY, _anchorEdgeDipY - estH - 8);
            var preDpi = VisualTreeHelper.GetDpi(this);
            Left = SnapDip(preVisualLeft - PadLeft, preDpi.DpiScaleX);
            Top = SnapDip(preVisualTop - PadTop, preDpi.DpiScaleY);
            Show();
        }
        MonitorService.EnsureWindowOnTargetMonitor(this, mon);

        InvalidateMeasure();
        RootSurface.Measure(new System.Windows.Size(RootSurface.Width, screenH));
        UpdateLayout();

        var dpi = VisualTreeHelper.GetDpi(this);
        double w = RootSurface.Width;
        double h = RootSurface.DesiredSize.Height > 40
            ? RootSurface.DesiredSize.Height
            : (RootSurface.ActualHeight > 0 ? RootSurface.ActualHeight : 280);

        double targetVisualLeft = _anchorCenterDipX.HasValue
            ? _anchorCenterDipX.Value - w / 2.0
            : mon.DipRight - w - 10;

        targetVisualLeft = SnapDip(Math.Clamp(targetVisualLeft, minX, Math.Max(minX, mon.DipRight - w - 10)), dpi.DpiScaleX);
        double targetVisualTop = SnapDip(_openBelow
            ? Math.Clamp(_anchorEdgeDipY + 8, minY, Math.Max(minY, mon.DipBottom - h - 10))
            : Math.Max(minY, _anchorEdgeDipY - h - 8), dpi.DpiScaleY);

        BeginAnimation(TopProperty, null);
        AnimatedRoot.BeginAnimation(OpacityProperty, null);
        SlideTransform.BeginAnimation(TranslateTransform.YProperty, null);

        PlayFluidTransition(animateEntrance, wasVisible, prevLeft, prevMode, targetVisualLeft, targetVisualTop, dpi.DpiScaleX, dpi.DpiScaleY);

        Activate();
        _controller.KeepStatusBarOnTop();
    }

    private void PlayFluidTransition(
        bool animateEntrance,
        bool wasVisible,
        double prevVisualLeft,
        StatusFlyoutMode prevMode,
        double targetVisualLeft,
        double targetVisualTop,
        double dpiX,
        double dpiY)
    {
        var opacityPreset = SpringPreset.Snappy with { Precision = 0.004 };
        var scalePreset = SpringPreset.Snappy with { Precision = 0.002 };

        // Place Win32 HWND exactly ONCE at pixel-snapped padded coordinates
        SpringMotion.Cancel(this, "win.left");
        SpringMotion.Cancel(this, "win.top");
        Left = SnapDip(targetVisualLeft - PadLeft, dpiX);
        Top = SnapDip(targetVisualTop - PadTop, dpiY);

        // Keep inner ContentHost completely static; animate either FlyoutFrame (panel switch) or AnimatedRoot (SwitchMode push/pop)
        SpringMotion.Cancel(this, "root.scale");
        SpringMotion.Cancel(this, "content.scale");
        SpringMotion.Cancel(this, "content.x");
        SpringMotion.Cancel(this, "content.y");
        SpringMotion.Cancel(this, "content.opacity");
        RootScaleTransform.ScaleX = 1.0;
        RootScaleTransform.ScaleY = 1.0;
        ContentScaleTransform.ScaleX = 1.0;
        ContentScaleTransform.ScaleY = 1.0;
        ContentSlideTransform.X = 0.0;
        ContentSlideTransform.Y = 0.0;
        ContentHost.Opacity = 1.0;
        RootSurface.Opacity = 1.0;

        // Case A: In-flyout drill-in or back navigation (ControlCenter <-> Wifi / Volume / Battery)
        if (wasVisible && _pendingHorizontalSlideDir != 0)
        {
            int dir = _pendingHorizontalSlideDir;
            _pendingHorizontalSlideDir = 0;

            SettleFrameImmediate();

            SlideTransform.Y = 0.0;
            SpringMotion.AnimateFrom(this, "root.x", dir * 12.0, 0.0, SpringPreset.Smooth, v => SlideTransform.X = v);
            SpringMotion.AnimateFrom(this, "root.opacity", 0.0, 1.0, SpringPreset.Snappy with { Precision = 0.005 }, v => AnimatedRoot.Opacity = Math.Clamp(v, 0.0, 1.0));

            if (OutgoingSnapshot.Visibility == Visibility.Visible)
            {
                SpringMotion.AnimateFrom(this, "out.x", 0.0, -dir * 12.0, SpringPreset.Smooth, v => OutgoingSlideTransform.X = v);
                SpringMotion.AnimateFrom(
                    this,
                    "out.opacity",
                    1.0,
                    0.0,
                    SpringPreset.QuickExit with { Precision = 0.02 },
                    v => OutgoingSnapshot.Opacity = Math.Clamp(v, 0.0, 1.0),
                    ClearOutgoingSnapshot);
            }
            return;
        }

        // Case B: Fresh entrance OR switching between ANY two top-bar panels (unified vertical glide, zero right-then-left jump)
        if (animateEntrance)
        {
            ClearOutgoingSnapshot();
            SpringMotion.Cancel(this, "root.x");
            SpringMotion.Cancel(this, "root.y");
            SpringMotion.Cancel(this, "root.opacity");
            SlideTransform.X = 0.0;
            SlideTransform.Y = 0.0;
            AnimatedRoot.Opacity = 1.0;

            FlyoutFrame.RenderTransformOrigin = _openBelow
                ? new System.Windows.Point(0.5, 0.0)
                : new System.Windows.Point(0.5, 1.0);
            double startY = _openBelow
                ? (wasVisible ? -10.0 : -14.0)
                : (wasVisible ? 10.0 : 14.0);
            double startScale = wasVisible ? 0.975 : 0.965;
            SpringMotion.AnimateFrom(this, "frame.y", startY, 0.0, SpringPreset.Snappy, v => FrameSlideTransform.Y = v);
            SpringMotion.AnimateFrom(this, "frame.scale", startScale, 1.0, scalePreset, v =>
            {
                FrameScaleTransform.ScaleX = v;
                FrameScaleTransform.ScaleY = v;
            });
            SpringMotion.AnimateFrom(this, "frame.opacity", 0.0, 1.0, opacityPreset, v => FlyoutFrame.Opacity = Math.Clamp(v, 0.0, 1.0));
            return;
        }

        // Case C: In-place updates (Wi-Fi expand, Tray card select, Calendar month change, mute toggle)
        ClearOutgoingSnapshot();
        SettleFrameImmediate();
        SlideTransform.X = 0.0;
        SlideTransform.Y = 0.0;
        AnimatedRoot.Opacity = 1.0;
    }

    private void SettleFrameImmediate()
    {
        SpringMotion.Cancel(this, "frame.y");
        SpringMotion.Cancel(this, "frame.scale");
        SpringMotion.Cancel(this, "frame.opacity");
        FlyoutFrame.Opacity = 1.0;
        FrameScaleTransform.ScaleX = 1.0;
        FrameScaleTransform.ScaleY = 1.0;
        FrameSlideTransform.X = 0.0;
        FrameSlideTransform.Y = 0.0;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 1. CONTROL CENTER (Windows 11 Quick Settings Exact Aesthetic)
    // ─────────────────────────────────────────────────────────────────────────
    private void BuildControlCenter(SystemStatusDto sys)
    {
        var tileGrid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 14) };
        bool inverted = _controller.PinnedStore.Settings.InvertedLayout;

        bool isEthernet = string.Equals(sys.NetworkType, "ethernet", StringComparison.OrdinalIgnoreCase);
        tileGrid.Children.Add(BuildWin11Tile(
            isEthernet ? "\uE839" : GetWifiGlyph(sys.WifiConnected ? sys.WifiStrength : 0, sys.WifiConnected),
            isEthernet ? Loc.T("system.ethernet") : (sys.WifiConnected ? sys.WifiSsid : Loc.T("flyout.wifi")),
            active: sys.WifiConnected,
            hasChevron: true,
            margin: new Thickness(0, 0, 5, 8),
            onClick: () => SwitchMode(StatusFlyoutMode.Wifi)));

        tileGrid.Children.Add(BuildWin11Tile(
            "\uE702",
            Loc.T("flyout.bluetooth"),
            active: false,
            hasChevron: false,
            margin: new Thickness(3, 0, 3, 8),
            onClick: () => OpenUriAndClose("ms-settings:bluetooth")));

        tileGrid.Children.Add(BuildWin11Tile(
            "\uE708",
            Loc.T("flyout.nightLight"),
            active: false,
            hasChevron: false,
            margin: new Thickness(5, 0, 0, 8),
            onClick: () => OpenUriAndClose("ms-settings:nightlight")));

        tileGrid.Children.Add(BuildWin11Tile(
            "\uE722",
            Loc.T("flyout.screenshot"),
            active: false,
            hasChevron: false,
            margin: new Thickness(0, 0, 5, 0),
            onClick: () =>
            {
                CloseFlyout(immediate: true);
                Dispatcher.InvokeAsync(async () =>
                {
                    await Task.Delay(65);
                    Win32Native.SendKeyCombo(Win32Native.VK_LWIN, Win32Native.VK_LSHIFT, Win32Native.VK_S);
                });
            }));

        tileGrid.Children.Add(BuildWin11Tile(
            "\uE7F4",
            Loc.T("flyout.project"),
            active: false,
            hasChevron: false,
            margin: new Thickness(3, 0, 3, 0),
            onClick: () =>
            {
                CloseFlyout(immediate: true);
                Win32Native.SendKeyCombo(Win32Native.VK_LWIN, Win32Native.VK_P);
            }));

        tileGrid.Children.Add(BuildWin11Tile(
            "\uE8AB",
            inverted ? Loc.T("flyout.invertedMode") : Loc.T("flyout.standardMode"),
            active: inverted,
            hasChevron: false,
            margin: new Thickness(5, 0, 0, 0),
            onClick: () =>
            {
                CloseFlyout(immediate: true);
                _controller.ToggleInvertedLayout();
            }));

        ContentHost.Children.Add(tileGrid);

        // Live Master Volume Slider + chevron into Audio Output Device selector
        ContentHost.Children.Add(BuildFluentSliderRow(
            GetVolumeGlyph(sys.Volume, sys.Muted),
            sys.Muted ? 0 : sys.Volume,
            onValueChanged: val =>
            {
                _controller.SystemStatus.SetVolume(val);
                _controller.BroadcastSystemIfChanged(force: true);
            },
            onIconClick: () =>
            {
                _controller.SystemStatus.ToggleMute();
                _controller.BroadcastSystemIfChanged(force: true);
                RenderAndPosition(animateEntrance: false);
            },
            onChevronClick: () => SwitchMode(StatusFlyoutMode.Volume)));

        // Live Brightness Slider directly below the Volume Slider
        if (SystemStatusService.TryGetBrightness(out int brightness))
        {
            ContentHost.Children.Add(BuildFluentSliderRow(
                "\uE706",
                brightness,
                onValueChanged: ApplyBrightnessThrottled,
                onIconClick: null,
                onChevronClick: null,
                reserveChevronSpace: true));
        }

        // Windows 11 Elevated Footer: Battery on left, Settings & Lock icon buttons on right
        var footerDock = new DockPanel { LastChildFill = true };
        var rightIcons = new StackPanel { Orientation = Orientation.Horizontal };
        rightIcons.Children.Add(BuildIconButton("\uE713", Loc.T("common.settings"), () => OpenUriAndClose("ms-settings:")));
        rightIcons.Children.Add(BuildIconButton("\uE72E", Loc.T("flyout.lockScreen"), () =>
        {
            CloseFlyout(immediate: true);
            Win32Native.LockWorkStation();
        }, marginLeft: 4));
        DockPanel.SetDock(rightIcons, Dock.Right);
        footerDock.Children.Add(rightIcons);

        if (sys.HasBattery)
        {
            var batStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            batStack.Children.Add(new TextBlock
            {
                Text = GetBatteryGlyph(sys.BatteryPercent, sys.BatteryCharging),
                FontFamily = FluentIconFont,
                FontSize = 15,
                Foreground = PrimaryBrush(),
                VerticalAlignment = VerticalAlignment.Center,
            });
            batStack.Children.Add(new TextBlock
            {
                Text = $"%{sys.BatteryPercent}",
                Margin = new Thickness(7, 0, 0, 0),
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = PrimaryBrush(),
                VerticalAlignment = VerticalAlignment.Center,
            });
            footerDock.Children.Add(BuildFooterPillButton(batStack, () => SwitchMode(StatusFlyoutMode.Battery)));
        }
        else
        {
            footerDock.Children.Add(new TextBlock
            {
                Text = "Sertach UI",
                FontFamily = UiFont,
                FontSize = 11.5,
                Foreground = MutedBrush(),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        FooterHost.Children.Add(footerDock);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 2. DEDICATED WI-FI FLYOUT (Pixel-Accurate Windows 11 Wi-Fi Subpage)
    // ─────────────────────────────────────────────────────────────────────────
    private void BuildWifiPanel(SystemStatusDto sys)
    {
        bool wifiRadioOn = _controller.SystemStatus.IsWifiRadioOn();

        // Top Windows 11 Header: [ ←  Wi-Fi                     ( ● ) ]
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };

        var toggleSwitch = BuildWin11ToggleSwitch(wifiRadioOn, nextOn =>
        {
            if (!_controller.SystemStatus.SetWifiRadioState(nextOn))
            {
                OpenUriAndClose("ms-settings:network-wifi");
                return;
            }
            _controller.BroadcastSystemIfChanged(force: true);
            Dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(350);
                if (IsVisible && _currentMode == StatusFlyoutMode.Wifi)
                {
                    _controller.SystemStatus.InvalidateNetworkCache();
                    _controller.BroadcastSystemIfChanged(force: true);
                    RenderAndPosition(animateEntrance: false);
                }
            });
        });
        DockPanel.SetDock(toggleSwitch, Dock.Right);
        header.Children.Add(toggleSwitch);

        var leftGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftGroup.Children.Add(BuildIconButton("\uE72B", Loc.T("flyout.controlCenter"), () => SwitchMode(StatusFlyoutMode.ControlCenter)));
        leftGroup.Children.Add(new TextBlock
        {
            Text = Loc.T("flyout.wifi"),
            Margin = new Thickness(6, 0, 0, 0),
            FontFamily = UiFont,
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
        });
        header.Children.Add(leftGroup);
        ContentHost.Children.Add(header);

        if (string.Equals(sys.NetworkType, "ethernet", StringComparison.OrdinalIgnoreCase))
        {
            var ethDock = new DockPanel { LastChildFill = true };
            var ethIcon = new TextBlock
            {
                Text = "\uE839",
                FontFamily = FluentIconFont,
                FontSize = 18,
                Foreground = PrimaryBrush(),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 14, 0),
            };
            DockPanel.SetDock(ethIcon, Dock.Left);
            ethDock.Children.Add(ethIcon);

            var ethInfo = BuildIconButton("\uE946", Loc.T("desktop.properties"), () => OpenUriAndClose("ms-settings:network-ethernet"));
            DockPanel.SetDock(ethInfo, Dock.Right);
            ethDock.Children.Add(ethInfo);

            var ethStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            ethStack.Children.Add(new TextBlock
            {
                Text = Loc.T("system.ethernet"),
                FontFamily = UiFont,
                FontSize = 13.5,
                Foreground = PrimaryBrush(),
            });
            ethStack.Children.Add(new TextBlock
            {
                Text = Loc.T("flyout.ethernetConnected"),
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = MutedBrush(),
            });
            ethDock.Children.Add(ethStack);

            ContentHost.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 10, 10),
                Margin = new Thickness(0, 0, 0, 6),
                Background = new SolidColorBrush(_isDark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0)),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0)),
                Child = ethDock,
            });
        }

        if (!wifiRadioOn)
        {
            ClearWifiPassword();
            var offStack = new StackPanel
            {
                Margin = new Thickness(6, 26, 6, 30),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            offStack.Children.Add(new TextBlock
            {
                Text = Loc.T("flyout.wifiOff"),
                FontFamily = UiFont,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = PrimaryBrush(),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            offStack.Children.Add(new TextBlock
            {
                Text = Loc.T("flyout.wifiOffHint"),
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = MutedBrush(),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0),
            });
            ContentHost.Children.Add(offStack);
        }
        else
        {
            var networks = _controller.SystemStatus.GetAvailableWifiNetworks();
            if (networks.Count == 0)
            {
                ClearWifiPassword();
                var emptyBox = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(8, 24, 8, 26),
                };
                emptyBox.Children.Add(new TextBlock
                {
                    Text = Loc.T("flyout.wifiNoNetworks"),
                    FontFamily = UiFont,
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = PrimaryBrush(),
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
                emptyBox.Children.Add(new TextBlock
                {
                    Text = Loc.T("flyout.wifiNoNetworksHint"),
                    FontFamily = UiFont,
                    FontSize = 12,
                    Foreground = MutedBrush(),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 4, 0, 0),
                });
                ContentHost.Children.Add(emptyBox);
            }
            else
            {
                if (string.IsNullOrEmpty(_selectedWifiSsid)
                    || !networks.Any(n => string.Equals(n.Ssid, _selectedWifiSsid, StringComparison.OrdinalIgnoreCase)))
                {
                    _selectedWifiSsid = networks.FirstOrDefault(n => n.Connected)?.Ssid;
                }

                if (!string.Equals(_wifiPasswordSsid, _selectedWifiSsid, StringComparison.OrdinalIgnoreCase))
                {
                    _wifiPassword = string.Empty;
                    _wifiPasswordSsid = _selectedWifiSsid;
                    _wifiPasswordVisible = false;
                    _wifiForcePasswordSsid = null;
                    _wifiConnectionErrorSsid = null;
                    _wifiConnectionErrorKey = null;
                }

                _wifiPasswordBox = null;
                _wifiPasswordPlainBox = null;
                int selectedIndex = networks.FindIndex(n => string.Equals(n.Ssid, _selectedWifiSsid, StringComparison.OrdinalIgnoreCase));
                if (selectedIndex > 0)
                {
                    WifiNetworkInfo selectedNetwork = networks[selectedIndex];
                    networks.RemoveAt(selectedIndex);
                    networks.Insert(0, selectedNetwork);
                }

                var stack = new StackPanel { Margin = new Thickness(0, 0, 4, 0) };
                foreach (var net in networks)
                {
                    bool expanded = string.Equals(net.Ssid, _selectedWifiSsid, StringComparison.OrdinalIgnoreCase);
                    stack.Children.Add(BuildWifiNetworkCard(net, expanded));
                }
                ContentHost.Children.Add(new ScrollViewer
                {
                    Content = stack,
                    MaxHeight = 310,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                });
            }
        }

        // Authentic Windows 11 Footer: "Diğer Wi-Fi ayarları" on left, Refresh icon on right
        var footerDock = new DockPanel();
        var refreshBtn = BuildIconButton("\uE72C", Loc.T("common.refresh"), () =>
        {
            _wifiRefreshAnimationUntilUtc = DateTime.UtcNow.AddMilliseconds(1500);
            _controller.SystemStatus.RequestWifiScan();
            RenderAndPosition(animateEntrance: false);
            Dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(900);
                if (IsVisible && _currentMode == StatusFlyoutMode.Wifi)
                {
                    _controller.SystemStatus.InvalidateNetworkCache();
                    RenderAndPosition(animateEntrance: false);
                }
            });
        }, onIconCreated: icon =>
        {
            if (_wifiRefreshAnimationUntilUtc > DateTime.UtcNow)
            {
                var remaining = _wifiRefreshAnimationUntilUtc - DateTime.UtcNow;
                icon.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
                var rotation = new RotateTransform();
                icon.RenderTransform = rotation;
                rotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(500))
                {
                    RepeatBehavior = new RepeatBehavior(remaining),
                    FillBehavior = FillBehavior.Stop,
                });
            }
        });
        DockPanel.SetDock(refreshBtn, Dock.Right);
        footerDock.Children.Add(refreshBtn);
        footerDock.Children.Add(BuildFooterLink(Loc.T("flyout.wifiMoreSettings"), () => OpenUriAndClose("ms-settings:network-wifi")));
        FooterHost.Children.Add(footerDock);
    }

    private UIElement BuildWifiNetworkCard(WifiNetworkInfo net, bool expanded)
    {
        var idleBg = expanded
            ? new SolidColorBrush(_isDark ? Color.FromArgb(16, 255, 255, 255) : Color.FromArgb(150, 255, 255, 255))
            : Brushes.Transparent;
        var hoverBg = new SolidColorBrush(_isDark ? Color.FromArgb(14, 255, 255, 255) : Color.FromArgb(12, 0, 0, 0));
        var cardBorder = expanded
            ? new SolidColorBrush(_isDark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0))
            : Brushes.Transparent;

        int bars = net.SignalQuality >= 75 ? 3 : net.SignalQuality >= 50 ? 2 : net.SignalQuality >= 25 ? 1 : 0;

        var outerStack = new StackPanel();
        var rowDock = new DockPanel { LastChildFill = true };

        // Authentic Windows 11 Wi-Fi icon: crisp white/primary glyph + tiny bottom-right lock badge when secured
        var iconContainer = new Grid
        {
            Width = 24,
            Height = 22,
            Margin = new Thickness(0, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        iconContainer.Children.Add(new TextBlock
        {
            Text = GetWifiGlyph(bars, connected: true),
            FontFamily = FluentIconFont,
            FontSize = 18,
            Foreground = PrimaryBrush(),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (net.Secured)
        {
            iconContainer.Children.Add(new TextBlock
            {
                Text = "\uE72E",
                FontFamily = FluentIconFont,
                FontSize = 8.5,
                Foreground = PrimaryBrush(),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 0),
            });
        }
        DockPanel.SetDock(iconContainer, Dock.Left);
        rowDock.Children.Add(iconContainer);

        // Windows 11 Info (i) properties icon on expanded connected network
        if (expanded && net.Connected)
        {
            var infoBtn = BuildIconButton("\uE946", Loc.T("desktop.properties"), () => OpenUriAndClose("ms-settings:network-wifi"));
            DockPanel.SetDock(infoBtn, Dock.Right);
            rowDock.Children.Add(infoBtn);
        }

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock
        {
            Text = net.Ssid,
            FontFamily = UiFont,
            FontSize = 13.5,
            FontWeight = FontWeights.Normal,
            Foreground = PrimaryBrush(),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        // Windows 11 shows subtitle ONLY on Connected or Selected/Expanded items (unselected rows stay super clean!)
        if (net.Connected)
        {
            textStack.Children.Add(new TextBlock
            {
                Text = net.Secured ? Loc.T("flyout.wifiConnectedSecured") : Loc.T("flyout.wifiConnectedOpen"),
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = MutedBrush(),
                Margin = new Thickness(0, 2, 0, 0),
            });
        }
        else if (expanded)
        {
            textStack.Children.Add(new TextBlock
            {
                Text = net.Secured ? Loc.T("flyout.wifiSecured") : Loc.T("flyout.wifiOpen"),
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = MutedBrush(),
                Margin = new Thickness(0, 2, 0, 0),
            });
        }

        rowDock.Children.Add(textStack);
        outerStack.Children.Add(rowDock);

        // Windows 11 Expanded Body
        if (expanded)
        {
            var detailsPanel = new StackPanel { RenderTransformOrigin = new System.Windows.Point(0.5, 0.0) };
            bool wifiActionPending = string.Equals(_wifiActionPendingSsid, net.Ssid, StringComparison.OrdinalIgnoreCase);
            bool wifiActionBlocked = _wifiActionPendingSsid is not null;
            bool showingPasswordInput = !net.Connected
                && CanEnterWifiPassword(net)
                && (!net.HasProfile || string.Equals(_wifiForcePasswordSsid, net.Ssid, StringComparison.OrdinalIgnoreCase));

            Action triggerConnect = () =>
            {
                if (wifiActionBlocked) return;
                string password = _wifiPasswordVisible
                    ? (_wifiPasswordPlainBox?.Text ?? _wifiPassword)
                    : (_wifiPasswordBox?.Password ?? _wifiPassword);

                if (showingPasswordInput)
                {
                    if (string.IsNullOrEmpty(password))
                    {
                        _wifiConnectionErrorSsid = net.Ssid;
                        _wifiConnectionErrorKey = "flyout.wifiPasswordRequired";
                        RenderAndPosition(animateEntrance: false);
                        return;
                    }

                    if (!_controller.SystemStatus.IsWifiPasswordValid(net, password))
                    {
                        _wifiConnectionErrorSsid = net.Ssid;
                        _wifiConnectionErrorKey = "flyout.wifiPasswordInvalid";
                        RenderAndPosition(animateEntrance: false);
                        return;
                    }

                    _wifiPassword = password;
                    _wifiPasswordSsid = net.Ssid;
                    _wifiConnectionErrorSsid = null;
                    _wifiConnectionErrorKey = null;
                    BeginWifiConnect(net, password);
                    return;
                }

                if (net.HasProfile)
                {
                    _wifiConnectionErrorSsid = null;
                    _wifiConnectionErrorKey = null;
                    BeginWifiConnect(net, null);
                    return;
                }

                if (!net.Secured)
                {
                    _wifiConnectionErrorSsid = null;
                    _wifiConnectionErrorKey = null;
                    BeginWifiConnect(net, string.Empty);
                    return;
                }

                OpenUriAndClose("ms-settings:network-wifi");
            };

            if (!net.Connected)
            {
                // Authentic Windows 11 "Connect automatically" checkbox aligned cleanly under SSID text
                detailsPanel.Children.Add(BuildWin11Checkbox(Loc.T("flyout.wifiAutoConnect"), _wifiAutoConnect, val =>
                {
                    if (_wifiActionPendingSsid is not null) return;
                    _wifiAutoConnect = val;
                    RenderAndPosition(animateEntrance: false);
                }));

                if (showingPasswordInput)
                {
                    var passwordPanel = new StackPanel { Margin = new Thickness(38, 10, 0, 0) };
                    TextBlock? passwordError = null;
                    passwordPanel.Children.Add(new TextBlock
                    {
                        Text = Loc.T("flyout.wifiPassword"),
                        FontFamily = UiFont,
                        FontSize = 12,
                        Foreground = MutedBrush(),
                        Margin = new Thickness(0, 0, 0, 5),
                    });

                    string currentPassword = string.Equals(_wifiPasswordSsid, net.Ssid, StringComparison.OrdinalIgnoreCase)
                        ? _wifiPassword
                        : string.Empty;

                    var inputGrid = new Grid();
                    inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    if (_wifiPasswordVisible)
                    {
                        var plainBox = new TextBox
                        {
                            Text = currentPassword,
                            FontFamily = UiFont,
                            FontSize = 13,
                            Foreground = PrimaryBrush(),
                            CaretBrush = PrimaryBrush(),
                            Background = Brushes.Transparent,
                            BorderThickness = new Thickness(0),
                            Padding = new Thickness(8, 4, 4, 4),
                            VerticalContentAlignment = VerticalAlignment.Center,
                            IsEnabled = _wifiActionPendingSsid is null,
                        };
                        plainBox.TextChanged += (_, _) =>
                        {
                            _wifiPassword = plainBox.Text;
                            _wifiPasswordSsid = net.Ssid;
                            _wifiConnectionErrorSsid = null;
                            _wifiConnectionErrorKey = null;
                            if (passwordError is not null)
                            {
                                passwordError.Text = string.Empty;
                            }
                        };
                        plainBox.KeyDown += (_, e) =>
                        {
                            if (e.Key == Key.Enter)
                            {
                                e.Handled = true;
                                triggerConnect();
                            }
                        };
                        _wifiPasswordPlainBox = plainBox;
                        _wifiPasswordBox = null;
                        Grid.SetColumn(plainBox, 0);
                        inputGrid.Children.Add(plainBox);
                    }
                    else
                    {
                        var passwordBox = new PasswordBox
                        {
                            Password = currentPassword,
                            FontFamily = UiFont,
                            FontSize = 13,
                            Foreground = PrimaryBrush(),
                            CaretBrush = PrimaryBrush(),
                            Background = Brushes.Transparent,
                            BorderThickness = new Thickness(0),
                            Padding = new Thickness(8, 4, 4, 4),
                            VerticalContentAlignment = VerticalAlignment.Center,
                            IsEnabled = _wifiActionPendingSsid is null,
                        };
                        passwordBox.PasswordChanged += (_, _) =>
                        {
                            _wifiPassword = passwordBox.Password;
                            _wifiPasswordSsid = net.Ssid;
                            _wifiConnectionErrorSsid = null;
                            _wifiConnectionErrorKey = null;
                            if (passwordError is not null)
                            {
                                passwordError.Text = string.Empty;
                            }
                        };
                        passwordBox.KeyDown += (_, e) =>
                        {
                            if (e.Key == Key.Enter)
                            {
                                e.Handled = true;
                                triggerConnect();
                            }
                        };
                        _wifiPasswordBox = passwordBox;
                        _wifiPasswordPlainBox = null;
                        Grid.SetColumn(passwordBox, 0);
                        inputGrid.Children.Add(passwordBox);
                    }

                    var eyeBtn = new Button
                    {
                        Width = 28,
                        Height = 28,
                        Margin = new Thickness(0, 0, 2, 0),
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        Cursor = Cursors.Hand,
                        ToolTip = Loc.T("flyout.wifiShowPassword"),
                        IsEnabled = _wifiActionPendingSsid is null,
                        Style = CleanButtonStyle,
                        Content = new TextBlock
                        {
                            Text = _wifiPasswordVisible ? "\uED1A" : "\uE7B3",
                            FontFamily = FluentIconFont,
                            FontSize = 12,
                            Foreground = MutedBrush(),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                    };
                    eyeBtn.Click += (_, _) =>
                    {
                        if (_wifiActionPendingSsid is not null) return;
                        _wifiPassword = _wifiPasswordVisible
                            ? (_wifiPasswordPlainBox?.Text ?? _wifiPassword)
                            : (_wifiPasswordBox?.Password ?? _wifiPassword);
                        _wifiPasswordSsid = net.Ssid;
                        _wifiPasswordVisible = !_wifiPasswordVisible;
                        RenderAndPosition(animateEntrance: false);
                    };
                    Grid.SetColumn(eyeBtn, 1);
                    inputGrid.Children.Add(eyeBtn);

                    var passwordBorder = new Border
                    {
                        Height = 32,
                        CornerRadius = new CornerRadius(4),
                        BorderThickness = new Thickness(1),
                        BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(42, 255, 255, 255) : Color.FromArgb(42, 0, 0, 0)),
                        Background = new SolidColorBrush(_isDark ? Color.FromArgb(12, 255, 255, 255) : Color.FromArgb(10, 0, 0, 0)),
                        Child = inputGrid,
                    };
                    passwordPanel.Children.Add(passwordBorder);
                    if (string.Equals(_wifiConnectionErrorSsid, net.Ssid, StringComparison.OrdinalIgnoreCase)
                        && _wifiConnectionErrorKey is not null)
                    {
                        passwordError = new TextBlock
                        {
                            Text = Loc.T(_wifiConnectionErrorKey),
                            FontFamily = UiFont,
                            FontSize = 11,
                            Foreground = new SolidColorBrush(Color.FromRgb(255, 105, 97)),
                            Margin = new Thickness(0, 5, 0, 0),
                            TextWrapping = TextWrapping.Wrap,
                        };
                        passwordPanel.Children.Add(passwordError);
                    }
                    outerStack.Children.Add(detailsPanel);
                    detailsPanel.Children.Add(passwordPanel);
                }
                else if (string.Equals(_wifiConnectionErrorSsid, net.Ssid, StringComparison.OrdinalIgnoreCase)
                    && _wifiConnectionErrorKey is not null)
                {
                    detailsPanel.Children.Add(new TextBlock
                    {
                        Text = Loc.T(_wifiConnectionErrorKey),
                        FontFamily = UiFont,
                        FontSize = 11,
                        Foreground = new SolidColorBrush(Color.FromRgb(255, 105, 97)),
                        Margin = new Thickness(38, 8, 0, 0),
                        TextWrapping = TextWrapping.Wrap,
                    });
                }
            }

            var actionRow = new DockPanel { Margin = new Thickness(0, 14, 0, 2) };
            UIElement actionBtn = net.Connected
                ? BuildWin11WifiActionButton(Loc.T("flyout.wifiDisconnect"), accent: false, isPending: wifiActionPending, isBlocked: wifiActionBlocked, onClick: () =>
                {
                    if (wifiActionBlocked) return;
                    _controller.SystemStatus.DisconnectWifi();
                    _controller.BroadcastSystemIfChanged(force: true);
                    BeginWifiAction(net.Ssid, shouldBeConnected: false);
                })
                : BuildWin11WifiActionButton(Loc.T("flyout.wifiConnect"), accent: true, isPending: wifiActionPending, isBlocked: wifiActionBlocked, onClick: triggerConnect);

            DockPanel.SetDock(actionBtn, Dock.Right);
            actionRow.Children.Add(actionBtn);
            detailsPanel.Children.Add(actionRow);
            if (detailsPanel.Parent == null)
            {
                outerStack.Children.Add(detailsPanel);
            }
            if (_animateExpandedWifiCard)
            {
                _animateExpandedWifiCard = false;
                SpringMotion.AnimateEntrance(this, "wifi.expand", detailsPanel, 0, -7, 1.0, 0.0, SpringPreset.Snappy);
            }
        }

        var card = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, expanded ? 12 : 11, 12, expanded ? 12 : 11),
            Margin = new Thickness(0, 0, 0, 4),
            Background = idleBg,
            BorderThickness = new Thickness(1),
            BorderBrush = cardBorder,
            Cursor = expanded ? Cursors.Arrow : Cursors.Hand,
            Child = outerStack,
        };

        if (!expanded)
        {
            card.MouseEnter += (_, _) => card.Background = hoverBg;
            card.MouseLeave += (_, _) => card.Background = idleBg;
            card.MouseLeftButtonUp += (_, _) =>
            {
                if (_wifiActionPendingSsid is not null) return;
                if (!string.Equals(_selectedWifiSsid, net.Ssid, StringComparison.OrdinalIgnoreCase))
                {
                    _wifiPassword = string.Empty;
                    _wifiPasswordSsid = null;
                    _wifiPasswordVisible = false;
                    _wifiForcePasswordSsid = null;
                    _wifiConnectionErrorSsid = null;
                    _wifiConnectionErrorKey = null;
                }
                _selectedWifiSsid = net.Ssid;
                _animateExpandedWifiCard = true;
                RenderAndPosition(animateEntrance: false);
            };
        }

        return card;
    }

    private void BeginWifiConnect(WifiNetworkInfo net, string? password)
    {
        _wifiActionPendingSsid = net.Ssid;
        RenderAndPosition(animateEntrance: false);
        _ = MonitorWifiConnectAsync(net, password);
    }

    private async Task MonitorWifiConnectAsync(WifiNetworkInfo net, string? password)
    {
        WifiConnectResult result = await _controller.SystemStatus.ConnectWifiAndWaitAsync(net, password, _wifiAutoConnect);

        if (!string.Equals(_wifiActionPendingSsid, net.Ssid, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _wifiActionPendingSsid = null;
        if (result.Status == WifiConnectStatus.Connected)
        {
            _wifiPassword = string.Empty;
            _wifiPasswordSsid = null;
            _wifiPasswordVisible = false;
            _wifiForcePasswordSsid = null;
            _wifiConnectionErrorSsid = null;
            _wifiConnectionErrorKey = null;
        }
        else if (result.Status == WifiConnectStatus.InvalidPasswordLength)
        {
            _wifiConnectionErrorSsid = net.Ssid;
            _wifiConnectionErrorKey = "flyout.wifiPasswordInvalid";
        }
        else
        {
            _wifiConnectionErrorSsid = net.Ssid;
            _wifiConnectionErrorKey = "flyout.wifiConnectionFailed";
            if (net.HasProfile && CanEnterWifiPassword(net))
            {
                _wifiForcePasswordSsid = net.Ssid;
            }
        }

        _controller.BroadcastSystemIfChanged(force: true);
        if (IsVisible && _currentMode == StatusFlyoutMode.Wifi)
        {
            RenderAndPosition(animateEntrance: false);
        }
    }

    private void BeginWifiAction(string ssid, bool shouldBeConnected)
    {
        _wifiActionPendingSsid = ssid;
        RenderAndPosition(animateEntrance: false);
        _ = MonitorWifiActionAsync(ssid, shouldBeConnected);
    }

    private async Task MonitorWifiActionAsync(string ssid, bool shouldBeConnected)
    {
        bool completed = false;
        for (int attempt = 0; attempt < 20; attempt++)
        {
            await Task.Delay(500);
            _controller.SystemStatus.InvalidateNetworkCache();
            var network = _controller.SystemStatus.GetAvailableWifiNetworks()
                .FirstOrDefault(candidate => string.Equals(candidate.Ssid, ssid, StringComparison.OrdinalIgnoreCase));
            if (network?.Connected == shouldBeConnected || (network is null && !shouldBeConnected))
            {
                completed = true;
                break;
            }
        }

        if (!string.Equals(_wifiActionPendingSsid, ssid, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _wifiActionPendingSsid = null;
        if (completed && !shouldBeConnected)
        {
            _selectedWifiSsid = null;
        }
        if (completed)
        {
            _wifiPassword = string.Empty;
            _wifiPasswordSsid = null;
            _wifiPasswordVisible = false;
            _wifiForcePasswordSsid = null;
            _wifiConnectionErrorSsid = null;
            _wifiConnectionErrorKey = null;
        }
        else if (shouldBeConnected)
        {
            _wifiConnectionErrorSsid = ssid;
            _wifiConnectionErrorKey = "flyout.wifiConnectionFailed";
        }
        _controller.BroadcastSystemIfChanged(force: true);
        if (IsVisible && _currentMode == StatusFlyoutMode.Wifi)
        {
            RenderAndPosition(animateEntrance: false);
        }
    }

    private static bool CanEnterWifiPassword(WifiNetworkInfo network) =>
        network.Secured && (network.AuthAlgorithm is 2 or 4 or 7 or 9 || network.CipherAlgorithm is 1 or 5);

    private UIElement BuildWin11ToggleSwitch(bool isOn, Action<bool> onToggle)
    {
        var trackBg = isOn
            ? AccentBrush()
            : Brushes.Transparent;
        var trackBorder = isOn
            ? AccentBrush()
            : new SolidColorBrush(_isDark ? Color.FromArgb(165, 255, 255, 255) : Color.FromArgb(150, 0, 0, 0));
        var thumbFill = isOn
            ? (_isDark ? new SolidColorBrush(Color.FromRgb(18, 18, 18)) : Brushes.White)
            : new SolidColorBrush(_isDark ? Color.FromArgb(200, 255, 255, 255) : Color.FromArgb(160, 0, 0, 0));

        var thumb = new Border
        {
            Width = 12,
            Height = 12,
            CornerRadius = new CornerRadius(6),
            Background = thumbFill,
            HorizontalAlignment = isOn ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3, 0, 3, 0),
        };

        var track = new Border
        {
            Width = 40,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Background = trackBg,
            BorderThickness = new Thickness(1),
            BorderBrush = trackBorder,
            VerticalAlignment = VerticalAlignment.Center,
            Child = thumb,
        };

        var btn = new Button
        {
            Content = track,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = isOn ? Loc.T("flyout.wifiOn") : Loc.T("flyout.wifiOff"),
            Style = CleanButtonStyle,
        };
        btn.MouseEnter += (_, _) =>
        {
            if (isOn) track.Background = AccentHoverBrush();
            else track.Background = new SolidColorBrush(_isDark ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0));
        };
        btn.MouseLeave += (_, _) => track.Background = trackBg;
        btn.Click += (_, _) => onToggle(!isOn);
        return btn;
    }

    private UIElement BuildWin11Checkbox(string label, bool isChecked, Action<bool> onChanged)
    {
        var box = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(3.5),
            Background = isChecked ? AccentBrush() : Brushes.Transparent,
            BorderThickness = new Thickness(1),
            BorderBrush = isChecked
                ? AccentBrush()
                : new SolidColorBrush(_isDark ? Color.FromArgb(140, 255, 255, 255) : Color.FromArgb(120, 0, 0, 0)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = isChecked
                ? new TextBlock
                {
                    Text = "\uE73E",
                    FontFamily = FluentIconFont,
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    Foreground = _isDark ? new SolidColorBrush(Color.FromRgb(18, 18, 18)) : Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                }
                : null,
        };

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(38, 10, 0, 0),
        };
        row.Children.Add(box);
        row.Children.Add(new TextBlock
        {
            Text = label,
            Margin = new Thickness(8, 0, 0, 0),
            FontFamily = UiFont,
            FontSize = 12,
            Foreground = PrimaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
        });

        var btn = new Button
        {
            Content = row,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Cursor = Cursors.Hand,
            Style = CleanButtonStyle,
        };
        btn.Click += (_, _) => onChanged(!isChecked);
        return btn;
    }

    private UIElement BuildWin11WifiActionButton(string label, bool accent, bool isPending, bool isBlocked, Action onClick)
    {
        var idleBg = accent
            ? AccentBrush()
            : new SolidColorBrush(_isDark ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0));
        var hoverBg = accent
            ? AccentHoverBrush()
            : new SolidColorBrush(_isDark ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0));
        var contentBrush = accent
            ? (_isDark ? new SolidColorBrush(Color.FromRgb(18, 18, 18)) : Brushes.White)
            : PrimaryBrush();
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (isPending)
        {
            var spinner = new System.Windows.Shapes.Ellipse
            {
                Width = 13,
                Height = 13,
                Stroke = contentBrush,
                StrokeThickness = 1.5,
                StrokeDashArray = new DoubleCollection { 2, 2 },
                RenderTransformOrigin = new System.Windows.Point(0.5, 0.5),
                RenderTransform = new RotateTransform(),
                Margin = new Thickness(0, 0, 8, 0),
            };
            ((RotateTransform)spinner.RenderTransform).BeginAnimation(
                RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(700))
                {
                    RepeatBehavior = RepeatBehavior.Forever,
                });
            content.Children.Add(spinner);
        }
        content.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = UiFont,
            FontSize = 13,
            FontWeight = accent ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = contentBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var box = new Border
        {
            MinWidth = 118,
            Height = 32,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(16, 0, 16, 0),
            Background = idleBg,
            BorderThickness = new Thickness(accent ? 0 : 1),
            BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0)),
            Child = content,
        };
        var btn = new Button
        {
            Content = box,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = isBlocked ? Cursors.Wait : Cursors.Hand,
            IsEnabled = !isBlocked,
            Style = CleanButtonStyle,
        };
        btn.MouseEnter += (_, _) => box.Background = hoverBg;
        btn.MouseLeave += (_, _) => box.Background = idleBg;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 3. DEDICATED VOLUME & REAL AUDIO OUTPUT DEVICE SWITCHER
    // ─────────────────────────────────────────────────────────────────────────
    private void BuildVolumePanel(SystemStatusDto sys)
    {
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var leftGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftGroup.Children.Add(BuildIconButton("\uE72B", Loc.T("flyout.controlCenter"), () => SwitchMode(StatusFlyoutMode.ControlCenter)));
        leftGroup.Children.Add(new TextBlock
        {
            Text = Loc.T("flyout.soundOutput"),
            Margin = new Thickness(8, 0, 0, 0),
            FontFamily = DisplayFont,
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
        });
        header.Children.Add(leftGroup);
        ContentHost.Children.Add(header);

        // Master Volume Fluent Slider
        ContentHost.Children.Add(BuildFluentSliderRow(
            GetVolumeGlyph(sys.Volume, sys.Muted),
            sys.Muted ? 0 : sys.Volume,
            onValueChanged: val =>
            {
                _controller.SystemStatus.SetVolume(val);
                _controller.BroadcastSystemIfChanged(force: true);
            },
            onIconClick: () =>
            {
                _controller.SystemStatus.ToggleMute();
                _controller.BroadcastSystemIfChanged(force: true);
                RenderAndPosition(animateEntrance: false);
            },
            onChevronClick: null));

        ContentHost.Children.Add(BuildDivider(new Thickness(0, 8, 0, 10)));

        ContentHost.Children.Add(new TextBlock
        {
            Text = Loc.T("flyout.outputDevice"),
            FontFamily = UiFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = MutedBrush(),
            Margin = new Thickness(2, 0, 0, 6),
        });

        var devices = _controller.SystemStatus.GetAudioOutputDevices();
        if (devices.Count == 0)
        {
            ContentHost.Children.Add(new TextBlock
            {
                Text = Loc.T("flyout.noAudioDevices"),
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = MutedBrush(),
                Margin = new Thickness(4, 4, 4, 6),
            });
        }
        else
        {
            var devStack = new StackPanel();
            foreach (var dev in devices)
            {
                devStack.Children.Add(BuildAudioDeviceRow(dev));
            }
            ContentHost.Children.Add(new ScrollViewer
            {
                Content = devStack,
                MaxHeight = 200,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            });
        }

        var footerDock = new DockPanel();
        var rightLink = BuildFooterLink(Loc.T("flyout.soundSettings"), () => OpenUriAndClose("ms-settings:sound"));
        DockPanel.SetDock(rightLink, Dock.Right);
        footerDock.Children.Add(rightLink);
        footerDock.Children.Add(BuildFooterLink(Loc.T("flyout.volumeMixer"), () => OpenUriAndClose("ms-settings:apps-volume")));
        FooterHost.Children.Add(footerDock);
    }

    private UIElement BuildAudioDeviceRow(AudioOutputDeviceInfo dev)
    {
        var idleBg = dev.IsDefault
            ? new SolidColorBrush(_isDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0))
            : Brushes.Transparent;
        var hoverBg = new SolidColorBrush(_isDark ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0));

        bool isHeadphone = dev.Name.Contains("Head", StringComparison.OrdinalIgnoreCase)
            || dev.Name.Contains("Kulak", StringComparison.OrdinalIgnoreCase)
            || dev.Name.Contains("Pods", StringComparison.OrdinalIgnoreCase)
            || dev.Name.Contains("Buds", StringComparison.OrdinalIgnoreCase)
            || dev.Name.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase);

        var dock = new DockPanel { LastChildFill = true };

        // Left active accent indicator bar (Windows 11 Fluent selection pill)
        var accentBar = new Border
        {
            Width = 3,
            Height = 16,
            CornerRadius = new CornerRadius(1.5),
            Margin = new Thickness(0, 0, 8, 0),
            Background = dev.IsDefault ? AccentBrush() : Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(accentBar, Dock.Left);
        dock.Children.Add(accentBar);

        var devIcon = new TextBlock
        {
            Text = isHeadphone ? "\uE7F6" : "\uE7F5",
            FontFamily = FluentIconFont,
            FontSize = 15,
            Foreground = dev.IsDefault ? AccentBrush() : PrimaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        DockPanel.SetDock(devIcon, Dock.Left);
        dock.Children.Add(devIcon);

        if (dev.IsDefault)
        {
            var check = new TextBlock
            {
                Text = "\uE73E",
                FontFamily = FluentIconFont,
                FontSize = 12,
                Foreground = AccentBrush(),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
            };
            DockPanel.SetDock(check, Dock.Right);
            dock.Children.Add(check);
        }

        dock.Children.Add(new TextBlock
        {
            Text = dev.Name,
            FontFamily = UiFont,
            FontSize = 12.5,
            FontWeight = dev.IsDefault ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = PrimaryBrush(),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var border = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(6, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 3),
            Background = idleBg,
            Child = dock,
        };

        var btn = new Button
        {
            Content = border,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = Cursors.Hand,
            Style = CleanButtonStyle,
        };
        btn.MouseEnter += (_, _) => { if (!dev.IsDefault) border.Background = hoverBg; };
        btn.MouseLeave += (_, _) => border.Background = idleBg;
        btn.Click += (_, _) =>
        {
            if (!dev.IsDefault && _controller.SystemStatus.SetDefaultAudioOutputDevice(dev.Id))
            {
                _controller.BroadcastSystemIfChanged(force: true);
                RenderAndPosition(animateEntrance: false);
            }
        };
        return btn;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 4. DEDICATED BATTERY & WINDOWS POWER MODE PANEL
    // ─────────────────────────────────────────────────────────────────────────
    private void BuildBatteryPanel(SystemStatusDto sys)
    {
        var topDock = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };

        var iconBox = new TextBlock
        {
            Text = GetBatteryGlyph(sys.BatteryPercent, sys.BatteryCharging),
            FontFamily = FluentIconFont,
            FontSize = 28,
            Foreground = sys.BatteryPercent <= 20
                ? new SolidColorBrush(Color.FromRgb(244, 63, 94))
                : sys.BatteryCharging
                    ? new SolidColorBrush(Color.FromRgb(52, 211, 153))
                    : PrimaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };
        DockPanel.SetDock(iconBox, Dock.Left);
        topDock.Children.Add(iconBox);

        var pctBlock = new TextBlock
        {
            Text = $"{sys.BatteryPercent}%",
            FontFamily = DisplayFont,
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };
        DockPanel.SetDock(pctBlock, Dock.Left);
        topDock.Children.Add(pctBlock);

        var statusStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        statusStack.Children.Add(new TextBlock
        {
            Text = sys.BatteryCharging ? Loc.T("system.charging") : Loc.T("system.onBattery"),
            FontFamily = UiFont,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
        });
        statusStack.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(sys.BatteryRemainingText) ? Loc.T("system.normalStatus") : sys.BatteryRemainingText,
            FontFamily = UiFont,
            FontSize = 11.5,
            Foreground = MutedBrush(),
        });
        topDock.Children.Add(statusStack);
        ContentHost.Children.Add(topDock);

        // Sleek battery meter
        var track = new Border
        {
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(_isDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0)),
            Margin = new Thickness(0, 0, 0, 14),
        };
        var fillBrush = sys.BatteryPercent <= 20
            ? new SolidColorBrush(Color.FromRgb(244, 63, 94))
            : sys.BatteryCharging
                ? new SolidColorBrush(Color.FromRgb(52, 211, 153))
                : AccentBrush();
        track.Child = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = Math.Max(6, 300 * (sys.BatteryPercent / 100.0)),
            CornerRadius = new CornerRadius(3),
            Background = fillBrush,
        };
        ContentHost.Children.Add(track);

        // Windows 11 Power Mode selector (Efficiency / Balanced / Performance)
        ContentHost.Children.Add(new TextBlock
        {
            Text = Loc.T("flyout.powerMode"),
            FontFamily = UiFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = MutedBrush(),
            Margin = new Thickness(2, 0, 0, 6),
        });

        string currentPowerMode = SystemStatusService.GetPowerMode();
        var modeGrid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 12) };
        modeGrid.Children.Add(BuildPowerModeChip(Loc.T("flyout.powerEfficiency"), currentPowerMode == "efficiency", new Thickness(0, 0, 4, 0), () =>
        {
            SystemStatusService.SetPowerMode("efficiency");
            RenderAndPosition(animateEntrance: false);
        }));
        modeGrid.Children.Add(BuildPowerModeChip(Loc.T("flyout.powerBalanced"), currentPowerMode == "balanced", new Thickness(2, 0, 2, 0), () =>
        {
            SystemStatusService.SetPowerMode("balanced");
            RenderAndPosition(animateEntrance: false);
        }));
        modeGrid.Children.Add(BuildPowerModeChip(Loc.T("flyout.powerPerformance"), currentPowerMode == "performance", new Thickness(4, 0, 0, 0), () =>
        {
            SystemStatusService.SetPowerMode("performance");
            RenderAndPosition(animateEntrance: false);
        }));
        ContentHost.Children.Add(modeGrid);

        // Live Brightness Slider
        if (SystemStatusService.TryGetBrightness(out int brightness))
        {
            ContentHost.Children.Add(BuildFluentSliderRow(
                "\uE706",
                brightness,
                onValueChanged: ApplyBrightnessThrottled,
                onIconClick: null,
                onChevronClick: null));
        }

        // Footer: Power settings + Sleep + Lock
        var footerDock = new DockPanel();
        var powerBtns = new StackPanel { Orientation = Orientation.Horizontal };
        powerBtns.Children.Add(BuildIconButton("\uE708", Loc.T("flyout.sleepMode"), () =>
        {
            CloseFlyout(immediate: true);
            Win32Native.SetSuspendState(false, false, false);
        }));
        powerBtns.Children.Add(BuildIconButton("\uE72E", Loc.T("flyout.lockScreen"), () =>
        {
            CloseFlyout(immediate: true);
            Win32Native.LockWorkStation();
        }, marginLeft: 4));
        DockPanel.SetDock(powerBtns, Dock.Right);
        footerDock.Children.Add(powerBtns);
        footerDock.Children.Add(BuildFooterLink(Loc.T("flyout.powerSettings"), () => OpenUriAndClose("ms-settings:powersleep")));
        FooterHost.Children.Add(footerDock);
    }

    private UIElement BuildPowerModeChip(string label, bool selected, Thickness margin, Action onClick)
    {
        var idleBg = selected
            ? AccentBrush()
            : new SolidColorBrush(_isDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0));
        var hoverBg = selected
            ? AccentHoverBrush()
            : new SolidColorBrush(_isDark ? Color.FromArgb(38, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0));

        var border = new Border
        {
            Height = 32,
            CornerRadius = new CornerRadius(6),
            Margin = margin,
            Background = idleBg,
            Child = new TextBlock
            {
                Text = label,
                FontFamily = UiFont,
                FontSize = 11.5,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = selected
                    ? (_isDark ? new SolidColorBrush(Color.FromRgb(18, 18, 18)) : Brushes.White)
                    : PrimaryBrush(),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var btn = new Button
        {
            Content = border,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            Style = CleanButtonStyle,
        };
        btn.MouseEnter += (_, _) => border.Background = hoverBg;
        btn.MouseLeave += (_, _) => border.Background = idleBg;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 5. DEDICATED CALENDAR & LIVE CLOCK PANEL
    // ─────────────────────────────────────────────────────────────────────────
    private void BuildCalendarPanel()
    {
        var now = DateTime.Now;
        var culture = Loc.Culture;
        bool dndOn = _controller.Notifications.DoNotDisturb;

        var topHeaderRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 12) };
        var dndPill = BuildCompactAnimatedDndPill(dndOn);
        DockPanel.SetDock(dndPill, Dock.Right);
        topHeaderRow.Children.Add(dndPill);

        var clockStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _liveClockText = new TextBlock
        {
            Text = now.ToString("HH:mm:ss", culture),
            FontFamily = DisplayFont,
            FontSize = 26,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
        };
        clockStack.Children.Add(_liveClockText);

        clockStack.Children.Add(new TextBlock
        {
            Text = now.ToString("D", culture),
            FontFamily = UiFont,
            FontSize = 12,
            Foreground = MutedBrush(),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0),
        });
        topHeaderRow.Children.Add(clockStack);
        ContentHost.Children.Add(topHeaderRow);

        ContentHost.Children.Add(BuildDivider(new Thickness(0, 0, 0, 10)));

        var navRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var navBtns = new StackPanel { Orientation = Orientation.Horizontal };
        navBtns.Children.Add(BuildIconButton("\uE76B", Loc.T("flyout.prevMonth"), () =>
        {
            _calendarMonth = _calendarMonth.AddMonths(-1);
            _calendarSlideDir = -1;
            RenderAndPosition(animateEntrance: false);
        }));
        navBtns.Children.Add(BuildSmallActionPill(Loc.T("flyout.today"), accent: false, onClick: () =>
        {
            var todayMonth = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
            _calendarSlideDir = todayMonth < _calendarMonth ? -1 : (todayMonth > _calendarMonth ? 1 : 0);
            _calendarMonth = todayMonth;
            RenderAndPosition(animateEntrance: false);
        }));
        navBtns.Children.Add(BuildIconButton("\uE76C", Loc.T("flyout.nextMonth"), () =>
        {
            _calendarMonth = _calendarMonth.AddMonths(1);
            _calendarSlideDir = 1;
            RenderAndPosition(animateEntrance: false);
        }, marginLeft: 2));
        DockPanel.SetDock(navBtns, Dock.Right);
        navRow.Children.Add(navBtns);

        navRow.Children.Add(new TextBlock
        {
            Text = _calendarMonth.ToString("MMMM yyyy", culture),
            FontFamily = UiFont,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
        });
        ContentHost.Children.Add(navRow);

        var daysHeader = new UniformGrid { Columns = 7, Margin = new Thickness(0, 0, 0, 4) };
        string[] dayNames = Loc.GetShortWeekdayHeadersMondayFirst();
        foreach (string dn in dayNames)
        {
            daysHeader.Children.Add(new TextBlock
            {
                Text = dn,
                FontFamily = UiFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = MutedBrush(),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
        }
        ContentHost.Children.Add(daysHeader);

        var daysGrid = new UniformGrid { Columns = 7 };
        int offset = ((int)_calendarMonth.DayOfWeek + 6) % 7;
        int daysInMonth = DateTime.DaysInMonth(_calendarMonth.Year, _calendarMonth.Month);
        for (int i = 0; i < offset; i++) daysGrid.Children.Add(new Border { Height = 30 });

        for (int d = 1; d <= daysInMonth; d++)
        {
            bool isToday = _calendarMonth.Year == now.Year && _calendarMonth.Month == now.Month && d == now.Day;
            daysGrid.Children.Add(new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(15),
                Margin = new Thickness(0, 1, 0, 1),
                Background = isToday ? AccentBrush() : Brushes.Transparent,
                Child = new TextBlock
                {
                    Text = d.ToString(CultureInfo.InvariantCulture),
                    FontFamily = UiFont,
                    FontSize = 12,
                    FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = isToday
                        ? (_isDark ? new SolidColorBrush(Color.FromRgb(18, 18, 18)) : Brushes.White)
                        : PrimaryBrush(),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            });
        }
        ContentHost.Children.Add(daysGrid);
        if (_calendarSlideDir != 0)
        {
            int calDir = _calendarSlideDir;
            _calendarSlideDir = 0;
            daysGrid.Opacity = 0.0;
            daysGrid.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
            SpringMotion.AnimateEntrance(this, "cal.days", daysGrid, calDir * 10.0, 0.0, 1.0, 0.0, SpringPreset.Smooth);
        }

        _liveTimerCountdownText = null;
        if (_controller.PinnedStore.Settings.IslandLiveTimer)
        {
            ContentHost.Children.Add(BuildDivider(new Thickness(0, 10, 0, 10)));

            var timerHeader = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            timerHeader.Children.Add(new TextBlock
            {
                Text = "\uE916",
                FontFamily = FluentIconFont,
                FontSize = 13,
                Foreground = PrimaryBrush(),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0),
            });
            timerHeader.Children.Add(new TextBlock
            {
                Text = Loc.T("timer.quickTitle"),
                FontFamily = UiFont,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = PrimaryBrush(),
                VerticalAlignment = VerticalAlignment.Center,
            });
            ContentHost.Children.Add(timerHeader);

            var activeTimer = _controller.IslandTimer.Current;
            if (!activeTimer.IsActive)
            {
                var presetGrid = new UniformGrid { Columns = 4 };
                int[] presets = { 1, 5, 15, 25 };
                for (int i = 0; i < presets.Length; i++)
                {
                    int mins = presets[i];
                    var margin = new Thickness(i == 0 ? 0 : 3, 0, i == presets.Length - 1 ? 0 : 3, 0);
                    presetGrid.Children.Add(BuildPowerModeChip(
                        Loc.T("timer.minShort", mins),
                        selected: false,
                        margin: margin,
                        onClick: () =>
                        {
                            _controller.IslandTimer.Start(TimeSpan.FromMinutes(mins));
                            CloseFlyout();
                        }));
                }
                ContentHost.Children.Add(presetGrid);
            }
            else
            {
                var activeCard = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 8, 10, 8),
                    Background = new SolidColorBrush(_isDark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0)),
                    BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0)),
                };
                var rowDock = new DockPanel { LastChildFill = true };

                var ts = TimeSpan.FromSeconds(Math.Max(0, activeTimer.RemainingSeconds));
                string formatted = ts.Hours > 0
                    ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                    : $"{ts.Minutes}:{ts.Seconds:D2}";

                _liveTimerCountdownText = new TextBlock
                {
                    Text = activeTimer.IsFinished ? Loc.T("timer.finished") : formatted,
                    FontFamily = DisplayFont,
                    FontSize = 15,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = PrimaryBrush(),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DockPanel.SetDock(_liveTimerCountdownText, Dock.Left);
                rowDock.Children.Add(_liveTimerCountdownText);

                var btnRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                if (!activeTimer.IsFinished)
                {
                    btnRow.Children.Add(BuildSmallActionPill(
                        activeTimer.IsPaused ? Loc.T("timer.resume") : Loc.T("timer.pause"),
                        accent: false,
                        onClick: () =>
                        {
                            _controller.IslandTimer.TogglePause();
                            RenderAndPosition(animateEntrance: false);
                        }));
                    var addWrapper = BuildSmallActionPill(
                        Loc.T("timer.addOneMin"),
                        accent: false,
                        onClick: () =>
                        {
                            _controller.IslandTimer.AddMinutes(1);
                            RenderAndPosition(animateEntrance: false);
                        });
                    if (addWrapper is FrameworkElement fe) fe.Margin = new Thickness(6, 0, 0, 0);
                    btnRow.Children.Add(addWrapper);
                }
                var cancelWrapper = BuildSmallActionPill(
                    activeTimer.IsFinished ? Loc.T("timer.dismiss") : Loc.T("timer.cancel"),
                    accent: false,
                    onClick: () =>
                    {
                        _controller.IslandTimer.Cancel();
                        RenderAndPosition(animateEntrance: false);
                    });
                if (cancelWrapper is FrameworkElement cfe) cfe.Margin = new Thickness(6, 0, 0, 0);
                btnRow.Children.Add(cancelWrapper);

                rowDock.Children.Add(btnRow);
                activeCard.Child = rowDock;
                ContentHost.Children.Add(activeCard);
            }
        }

        // Notification Center section
        ContentHost.Children.Add(BuildDivider(new Thickness(0, 12, 0, 10)));
        BuildNotificationCenterSection();

        var footerDock = new DockPanel();
        var settingsLink = BuildFooterLink(Loc.T("flyout.dateTimeSettings"), () => OpenUriAndClose("ms-settings:dateandtime"));
        DockPanel.SetDock(settingsLink, Dock.Right);
        footerDock.Children.Add(settingsLink);
        footerDock.Children.Add(BuildFooterLink(Loc.T("flyout.windowsNotifications"), () =>
        {
            CloseFlyout();
            Win32Native.SendKeyCombo(Win32Native.VK_LWIN, Win32Native.VK_N);
        }));
        FooterHost.Children.Add(footerDock);
    }

    private static void AnimateBrushColor(SolidColorBrush brush, Color target, int durationMs = 220)
    {
        var anim = new ColorAnimation(target, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        brush.BeginAnimation(SolidColorBrush.ColorProperty, anim);
    }

    private UIElement BuildCompactAnimatedDndPill(bool initialOn)
    {
        bool currentOn = initialOn;
        bool isHovered = false;

        Color PillBgColor(bool on, bool hover) => on
            ? (_isDark
                ? Color.FromArgb((byte)(hover ? 92 : 74), 99, 102, 241)
                : Color.FromArgb((byte)(hover ? 60 : 44), 79, 70, 229))
            : (_isDark
                ? Color.FromArgb((byte)(hover ? 32 : 20), 255, 255, 255)
                : Color.FromArgb((byte)(hover ? 22 : 12), 0, 0, 0));

        Color PillBorderColor(bool on, bool hover) => on
            ? (_isDark
                ? Color.FromArgb((byte)(hover ? 156 : 130), 129, 140, 248)
                : Color.FromArgb((byte)(hover ? 132 : 105), 79, 70, 229))
            : (_isDark
                ? Color.FromArgb((byte)(hover ? 44 : 28), 255, 255, 255)
                : Color.FromArgb((byte)(hover ? 32 : 20), 0, 0, 0));

        Color PillFgColor(bool on) => on
            ? (_isDark ? Color.FromRgb(214, 222, 255) : Color.FromRgb(67, 56, 202))
            : (_isDark ? Color.FromArgb(235, 255, 255, 255) : Color.FromArgb(220, 15, 23, 42));

        // Mutable brushes (never frozen!) for smooth 200ms ColorAnimation transitions
        var bgBrush = new SolidColorBrush(PillBgColor(currentOn, false));
        var borderBrush = new SolidColorBrush(PillBorderColor(currentOn, false));
        var fgBrush = new SolidColorBrush(PillFgColor(currentOn));

        var moonScale = new ScaleTransform(1.0, 1.0);
        var moonRotate = new RotateTransform(0.0);
        var moonGroup = new TransformGroup();
        moonGroup.Children.Add(moonScale);
        moonGroup.Children.Add(moonRotate);

        var label = new TextBlock
        {
            Text = Loc.T("notif.dnd"),
            FontFamily = UiFont,
            FontSize = 11,
            FontWeight = currentOn ? FontWeights.SemiBold : FontWeights.Medium,
            Foreground = fgBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var cardScale = new ScaleTransform(1.0, 1.0);
        var pill = new Border
        {
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(9, 0, 10, 0),
            Margin = new Thickness(8, 2, 0, 0),
            Background = bgBrush,
            BorderThickness = new Thickness(1),
            BorderBrush = borderBrush,
            VerticalAlignment = VerticalAlignment.Top,
            Cursor = Cursors.Hand,
            RenderTransformOrigin = new System.Windows.Point(0.5, 0.5),
            RenderTransform = cardScale,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = "\uE708",
                        FontFamily = FluentIconFont,
                        FontSize = 11,
                        Foreground = fgBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 5, 0),
                        RenderTransformOrigin = new System.Windows.Point(0.5, 0.5),
                        RenderTransform = moonGroup,
                    },
                    label,
                },
            },
        };

        pill.MouseEnter += (_, _) =>
        {
            isHovered = true;
            AnimateBrushColor(bgBrush, PillBgColor(currentOn, true), 130);
            AnimateBrushColor(borderBrush, PillBorderColor(currentOn, true), 130);
        };
        pill.MouseLeave += (_, _) =>
        {
            isHovered = false;
            AnimateBrushColor(bgBrush, PillBgColor(currentOn, false), 130);
            AnimateBrushColor(borderBrush, PillBorderColor(currentOn, false), 130);
            SpringMotion.Animate(this, "dnd.pill.sc", cardScale.ScaleX, 1.0, SpringPreset.Snappy with { Precision = 0.002 }, v =>
            {
                cardScale.ScaleX = v;
                cardScale.ScaleY = v;
            });
        };
        pill.PreviewMouseLeftButtonDown += (_, _) =>
        {
            SpringMotion.Animate(this, "dnd.pill.sc", cardScale.ScaleX, 0.945, SpringPreset.Snappy with { Precision = 0.002 }, v =>
            {
                cardScale.ScaleX = v;
                cardScale.ScaleY = v;
            });
        };
        pill.PreviewMouseLeftButtonUp += (_, _) =>
        {
            SpringMotion.Animate(this, "dnd.pill.sc", cardScale.ScaleX, 1.0, SpringPreset.Snappy with { Precision = 0.002 }, v =>
            {
                cardScale.ScaleX = v;
                cardScale.ScaleY = v;
            });
        };
        pill.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _controller.Notifications.ToggleDoNotDisturb();
            currentOn = _controller.Notifications.DoNotDisturb;

            AnimateBrushColor(bgBrush, PillBgColor(currentOn, isHovered), 200);
            AnimateBrushColor(borderBrush, PillBorderColor(currentOn, isHovered), 200);
            AnimateBrushColor(fgBrush, PillFgColor(currentOn), 200);
            label.FontWeight = currentOn ? FontWeights.SemiBold : FontWeights.Medium;

            SpringMotion.AnimateFrom(this, "dnd.moon.sc", currentOn ? 0.70 : 0.85, 1.0, SpringPreset.Snappy with { Precision = 0.005 }, v =>
            {
                moonScale.ScaleX = v;
                moonScale.ScaleY = v;
            });
            SpringMotion.AnimateFrom(this, "dnd.moon.rot", currentOn ? -32.0 : 18.0, 0.0, SpringPreset.Snappy, v => moonRotate.Angle = v);

            if (_notifEmptyText != null)
            {
                var emptyShift = _notifEmptyText.RenderTransform as TranslateTransform;
                _notifEmptyText.Text = Loc.T(currentOn ? "notif.dndActive" : "notif.empty");
                SpringMotion.AnimateFrom(this, "dnd.empty.op", 0.35, 1.0, SpringPreset.Snappy with { Precision = 0.01 }, v => _notifEmptyText.Opacity = Math.Clamp(v, 0.0, 1.0));
                if (emptyShift != null)
                {
                    SpringMotion.AnimateFrom(this, "dnd.empty.y", currentOn ? 4.0 : -4.0, 0.0, SpringPreset.Snappy, v => emptyShift.Y = v);
                }
            }
        };

        return pill;
    }

    private void BuildNotificationCenterSection()
    {
        var items = _controller.Notifications.Items;
        bool dnd = _controller.Notifications.DoNotDisturb;

        var headerDock = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        if (items.Count > 0)
        {
            var clearBtn = BuildSmallActionPill(Loc.T("notif.clearAll"), accent: false, onClick: () =>
            {
                _controller.Notifications.ClearAll();
                RenderAndPosition(animateEntrance: false);
            });
            DockPanel.SetDock(clearBtn, Dock.Right);
            headerDock.Children.Add(clearBtn);
        }

        var leftTitle = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftTitle.Children.Add(new TextBlock
        {
            Text = "\uEA8F",
            FontFamily = FluentIconFont,
            FontSize = 13,
            Foreground = PrimaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 7, 0),
        });
        leftTitle.Children.Add(new TextBlock
        {
            Text = Loc.T("notif.title"),
            FontFamily = UiFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
        });
        headerDock.Children.Add(leftTitle);
        ContentHost.Children.Add(headerDock);

        if (items.Count == 0)
        {
            _notifEmptyText = new TextBlock
            {
                Text = Loc.T(dnd ? "notif.dndActive" : "notif.empty"),
                FontFamily = UiFont,
                FontSize = 11.8,
                Foreground = MutedBrush(),
                HorizontalAlignment = HorizontalAlignment.Center,
                RenderTransform = new TranslateTransform(0.0, 0.0),
            };
            ContentHost.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 14, 12, 14),
                Background = new SolidColorBrush(_isDark ? Color.FromArgb(14, 255, 255, 255) : Color.FromArgb(10, 0, 0, 0)),
                Child = _notifEmptyText,
            });
            return;
        }

        var listStack = new StackPanel();
        foreach (var notif in items)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 6),
                Background = new SolidColorBrush(_isDark ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0)),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0)),
            };

            var bodyStack = new StackPanel();
            var metaRow = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };

            Guid id = notif.Id;
            var dismissBtn = new TextBlock
            {
                Text = "\uE711",
                FontFamily = FluentIconFont,
                FontSize = 9.5,
                Foreground = MutedBrush(),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
            };
            dismissBtn.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                _controller.Notifications.Dismiss(id);
                RenderAndPosition(animateEntrance: false);
            };
            DockPanel.SetDock(dismissBtn, Dock.Right);
            metaRow.Children.Add(dismissBtn);

            var timeText = new TextBlock
            {
                Text = NotificationCenterService.FormatRelativeTime(notif.ReceivedUtc),
                FontFamily = UiFont,
                FontSize = 10.2,
                Foreground = MutedBrush(),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
            };
            DockPanel.SetDock(timeText, Dock.Right);
            metaRow.Children.Add(timeText);

            metaRow.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(notif.AppName) ? Loc.T("notif.title") : notif.AppName,
                FontFamily = UiFont,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = AccentBrush(),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });
            bodyStack.Children.Add(metaRow);

            bodyStack.Children.Add(new TextBlock
            {
                Text = notif.Title,
                FontFamily = UiFont,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = PrimaryBrush(),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            if (!string.IsNullOrWhiteSpace(notif.Body))
            {
                bodyStack.Children.Add(new TextBlock
                {
                    Text = notif.Body,
                    FontFamily = UiFont,
                    FontSize = 11.2,
                    Foreground = MutedBrush(),
                    TextWrapping = TextWrapping.Wrap,
                    MaxHeight = 32,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 1.5, 0, 0),
                });
            }

            card.Child = bodyStack;
            listStack.Children.Add(card);
        }

        ContentHost.Children.Add(new ScrollViewer
        {
            MaxHeight = 196,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = listStack,
        });
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 6. DEDICATED QUICK SEARCH PANEL
    // ─────────────────────────────────────────────────────────────────────────
    private void BuildSearchPanel()
    {
        EnsureSearchIndex();

        var searchIcon = new TextBlock
        {
            Text = "\uE721",
            FontFamily = FluentIconFont,
            FontSize = 13.5,
            Foreground = AccentBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(11, 0, 0, 0),
            IsHitTestVisible = false,
        };

        var searchBox = new TextBox
        {
            FontFamily = UiFont,
            FontSize = 13,
            Foreground = PrimaryBrush(),
            CaretBrush = PrimaryBrush(),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(34, 8, 10, 8),
            VerticalContentAlignment = VerticalAlignment.Center,
        };

        var placeholder = new TextBlock
        {
            Text = Loc.T("flyout.searchPlaceholder"),
            FontFamily = UiFont,
            FontSize = 12.5,
            Foreground = MutedBrush(),
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(36, 0, 10, 0),
        };

        var inputBox = new Border
        {
            CornerRadius = new CornerRadius(18),
            Margin = new Thickness(0, 0, 0, 10),
            Background = new SolidColorBrush(_isDark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0)),
        };
        var inputGrid = new Grid();
        inputGrid.Children.Add(searchIcon);
        inputGrid.Children.Add(searchBox);
        inputGrid.Children.Add(placeholder);
        inputBox.Child = inputGrid;
        ContentHost.Children.Add(inputBox);

        var resultsStack = new StackPanel { RenderTransformOrigin = new System.Windows.Point(0.5, 0.0) };
        ContentHost.Children.Add(new ScrollViewer
        {
            Content = resultsStack,
            MaxHeight = 250,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });

        List<SearchEntry> currentMatches = new();
        bool isInitialSearchRender = true;

        void RefreshResults(string query)
        {
            placeholder.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;
            resultsStack.Children.Clear();
            string q = query.Trim();
            var index = _cachedSearchIndex ?? new List<SearchEntry>();

            currentMatches = string.IsNullOrEmpty(q)
                ? index.Take(6).ToList()
                : index
                    .Where(e => e.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || e.Subtitle.Contains(q, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(e => e.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase))
                    .ThenBy(e => e.Name.Length)
                    .Take(7)
                    .ToList();

            if (currentMatches.Count == 0)
            {
                resultsStack.Children.Add(new TextBlock
                {
                    Text = Loc.T("flyout.searchNoResults"),
                    FontFamily = UiFont,
                    FontSize = 12,
                    Foreground = MutedBrush(),
                    Margin = new Thickness(6, 6, 6, 6),
                });
            }
            else
            {
                foreach (var entry in currentMatches)
                {
                    resultsStack.Children.Add(BuildSearchRow(entry));
                }
            }

            if (isInitialSearchRender)
            {
                isInitialSearchRender = false;
            }
            else
            {
                SpringMotion.AnimateEntrance(this, "search.res", resultsStack, 0, 5, 1.0, 0.35, SpringPreset.Snappy);
            }
        }

        searchBox.TextChanged += (_, _) => RefreshResults(searchBox.Text);
        searchBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (currentMatches.Count > 0) LaunchSearchEntry(currentMatches[0]);
                else
                {
                    CloseFlyout();
                    Win32Native.SendKeyCombo(Win32Native.VK_LWIN, Win32Native.VK_S);
                }
            }
        };

        RefreshResults(string.Empty);

        FooterHost.Children.Add(BuildFooterLink(Loc.T("flyout.searchOpenWindows"), () =>
        {
            CloseFlyout();
            Win32Native.SendKeyCombo(Win32Native.VK_LWIN, Win32Native.VK_S);
        }));

        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            searchBox.Focus();
            Keyboard.Focus(searchBox);
        }));
    }

    private UIElement BuildSearchRow(SearchEntry entry)
    {
        var hoverBg = new SolidColorBrush(_isDark ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0));
        var dock = new DockPanel();

        // Frameless app / file / setting icon on the LEFT side (zero box background)
        UIElement leftIcon = BuildSearchEntryIcon(entry);
        DockPanel.SetDock(leftIcon, Dock.Left);
        dock.Children.Add(leftIcon);

        var sub = new TextBlock
        {
            Text = entry.Subtitle,
            FontFamily = UiFont,
            FontSize = 11,
            Foreground = MutedBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
        };
        DockPanel.SetDock(sub, Dock.Right);
        dock.Children.Add(sub);

        dock.Children.Add(new TextBlock
        {
            Text = entry.Name,
            FontFamily = UiFont,
            FontSize = 12.5,
            Foreground = PrimaryBrush(),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var border = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(8, 6, 10, 6),
            Background = Brushes.Transparent,
            Child = dock,
        };
        var btn = new Button
        {
            Content = border,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = Cursors.Hand,
            Style = CleanButtonStyle,
        };
        btn.MouseEnter += (_, _) => border.Background = hoverBg;
        btn.MouseLeave += (_, _) => border.Background = Brushes.Transparent;
        btn.Click += (_, _) => LaunchSearchEntry(entry);
        return btn;
    }

    private UIElement BuildSearchEntryIcon(SearchEntry entry)
    {
        var imgSource = GetSearchEntryIconSource(entry);
        if (imgSource != null)
        {
            var img = new Image
            {
                Source = imgSource,
                Width = 20,
                Height = 20,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }

        string glyph = entry.FallbackGlyph ?? "\uE7C3";
        return new TextBlock
        {
            Text = glyph,
            Width = 20,
            TextAlignment = TextAlignment.Center,
            FontFamily = FluentIconFont,
            FontSize = 15,
            Foreground = entry.TargetPath.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)
                ? AccentBrush()
                : PrimaryBrush(),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private ImageSource? GetSearchEntryIconSource(SearchEntry entry)
    {
        if (entry.TargetPath.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (_searchIconCache.TryGetValue(entry.TargetPath, out var cached))
        {
            return cached;
        }

        ImageSource? extracted = null;
        try
        {
            string resolved = ResolveExecutablePath(entry.TargetPath);
            if (!string.IsNullOrWhiteSpace(resolved) && (File.Exists(resolved) || Directory.Exists(resolved)))
            {
                // Fetch raw base icon via SHGFI_SYSICONINDEX + SHIL_EXTRALARGE (48px) so Windows
                // NEVER paints the .lnk shortcut arrow overlay onto the icon!
                IntPtr idxRes = Win32Native.SHGetFileInfo(
                    resolved,
                    0,
                    out var idxShfi,
                    (uint)Marshal.SizeOf<Win32Native.SHFILEINFO>(),
                    Win32Native.SHGFI_SYSICONINDEX);

                if (idxRes != IntPtr.Zero)
                {
                    extracted = TryExtractCleanSystemIcon(idxShfi.iIcon);
                }

                if (extracted == null)
                {
                    IntPtr ok = Win32Native.SHGetFileInfo(
                        resolved,
                        0,
                        out var shfi,
                        (uint)Marshal.SizeOf<Win32Native.SHFILEINFO>(),
                        Win32Native.SHGFI_ICON | Win32Native.SHGFI_LARGEICON);
                    if (ok != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
                    {
                        try
                        {
                            var bmp = Imaging.CreateBitmapSourceFromHIcon(
                                shfi.hIcon,
                                Int32Rect.Empty,
                                BitmapSizeOptions.FromEmptyOptions());
                            bmp.Freeze();
                            extracted = bmp;
                        }
                        finally
                        {
                            Win32Native.DestroyIcon(shfi.hIcon);
                        }
                    }
                }
            }
        }
        catch
        {
            // Fall back cleanly to Fluent glyph
        }

        if (_searchIconCache.TryAdd(entry.TargetPath, extracted))
        {
            _searchIconCacheOrder.Enqueue(entry.TargetPath);
        }
        while (_searchIconCache.Count > MaxSearchIconCacheEntries
            && _searchIconCacheOrder.TryDequeue(out string? oldestPath))
        {
            _searchIconCache.Remove(oldestPath);
        }
        return extracted;
    }

    private static ImageSource? TryExtractCleanSystemIcon(int iconIndex)
    {
        Guid iid = typeof(Win32Native.IImageList).GUID;
        if (Win32Native.SHGetImageList(Win32Native.SHIL_EXTRALARGE, ref iid, out var imageList) != 0 || imageList == null)
        {
            return null;
        }

        IntPtr hIcon = IntPtr.Zero;
        try
        {
            if (imageList.GetIcon(iconIndex, Win32Native.ILD_TRANSPARENT, out hIcon) != 0 || hIcon == IntPtr.Zero)
            {
                return null;
            }

            var bmp = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bmp.Freeze();
            return bmp;
        }
        finally
        {
            if (hIcon != IntPtr.Zero) Win32Native.DestroyIcon(hIcon);
            if (Marshal.IsComObject(imageList)) Marshal.ReleaseComObject(imageList);
        }
    }

    private static string ResolveExecutablePath(string target)
    {
        if (Path.IsPathRooted(target)) return target;
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string inWin = Path.Combine(winDir, target);
        if (File.Exists(inWin)) return inWin;
        string inSys32 = Path.Combine(Environment.SystemDirectory, target);
        if (File.Exists(inSys32)) return inSys32;
        return target;
    }

    private void LaunchSearchEntry(SearchEntry entry)
    {
        CloseFlyout(immediate: true);
        try { Process.Start(new ProcessStartInfo { FileName = entry.TargetPath, UseShellExecute = true }); }
        catch { }
    }

    private void EnsureSearchIndex()
    {
        if (_cachedSearchIndex != null) return;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string catSetting = Loc.T("flyout.searchCategorySetting");
        string catSystem = Loc.T("flyout.searchCategorySystem");
        string catApp = Loc.T("flyout.searchCategoryApp");
        string catFolder = Loc.T("flyout.searchCategoryFolder");
        string catDesktop = Loc.T("flyout.searchCategoryDesktop");

        var entries = new List<SearchEntry>
        {
            new(Loc.T("flyout.searchItemWindowsSettings"), catSetting, "ms-settings:", "\uE713"),
            new(Loc.T("flyout.searchItemDisplaySettings"), catSetting, "ms-settings:display", "\uE7F4"),
            new(Loc.T("flyout.searchItemWifiSettings"), catSetting, "ms-settings:network-wifi", "\uE701"),
            new(Loc.T("flyout.searchItemBluetooth"), catSetting, "ms-settings:bluetooth", "\uE702"),
            new(Loc.T("flyout.searchItemSoundSettings"), catSetting, "ms-settings:sound", "\uE767"),
            new(Loc.T("flyout.searchItemPowerSettings"), catSetting, "ms-settings:powersleep", "\uE83F"),
            new(Loc.T("flyout.searchItemPersonalization"), catSetting, "ms-settings:personalization", "\uE771"),
            new(Loc.T("flyout.searchItemTaskManager"), catSystem, "taskmgr.exe", "\uE9D9"),
            new(Loc.T("system.fileExplorer"), catApp, "explorer.exe", "\uE8B7"),
            new(Loc.T("flyout.searchItemNotepad"), catApp, "notepad.exe", "\uE70B"),
            new(Loc.T("flyout.searchItemCalculator"), catApp, "calc.exe", "\uE8EF"),
        };
        foreach (var e in entries) seen.Add(e.Name);

        string[] startMenuRoots =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
        };
        foreach (string root in startMenuRoots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (string file in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (string.IsNullOrWhiteSpace(name) || name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase)) continue;
                    if (seen.Add(name)) entries.Add(new SearchEntry(name, catApp, file));
                }
            }
            catch { }
        }

        string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (Directory.Exists(desktopDir))
        {
            try
            {
                foreach (string entryPath in Directory.EnumerateFileSystemEntries(desktopDir))
                {
                    string rawName = Path.GetFileName(entryPath);
                    if (string.IsNullOrWhiteSpace(rawName) || rawName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    bool isDir = Directory.Exists(entryPath);
                    string display = isDir ? rawName : Path.GetFileNameWithoutExtension(rawName);
                    if (string.IsNullOrWhiteSpace(display)) display = rawName;
                    if (seen.Add(display))
                    {
                        entries.Add(new SearchEntry(display, isDir ? catFolder : catDesktop, entryPath, isDir ? "\uE8B7" : "\uE7C3"));
                    }
                }
            }
            catch { }
        }

        _cachedSearchIndex = entries;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 7. DEDICATED WINDOWS 11 SYSTEM TRAY OVERFLOW DRAWER (100% Dynamic)
    // ─────────────────────────────────────────────────────────────────────────
    private void BuildSystemTrayPanel()
    {
        var apps = _controller.TrayApps.GetRunningTrayApps();
        string? ownExePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(ownExePath))
        {
            ShellLogger.Error("System tray panel could not resolve the Sertach UI executable path.");
        }
        else
        {
            int ownPid = Environment.ProcessId;
            apps.Insert(0, new TrayAppEntry(
                "Sertach UI",
                "Sertach UI",
                "Sertach UI",
                ownExePath,
                new[] { "Sertach UI", "sertachUI" },
                ownPid,
                new List<int> { ownPid },
                null,
                true));
        }

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = Loc.T("tray.title"),
            FontFamily = UiFont,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (apps.Count > 0)
        {
            titleStack.Children.Add(new TextBlock
            {
                Text = $"•  {apps.Count}",
                Margin = new Thickness(7, 0, 0, 0),
                FontFamily = UiFont,
                FontSize = 11.5,
                Foreground = MutedBrush(),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        header.Children.Add(titleStack);
        ContentHost.Children.Add(header);

        if (apps.Count == 0)
        {
            ContentHost.Children.Add(new TextBlock
            {
                Text = Loc.T("tray.empty"),
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = MutedBrush(),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(8, 16, 8, 18),
            });
        }
        else
        {
            var grid = new WrapPanel { Orientation = Orientation.Horizontal };
            TrayAppEntry? selectedApp = null;

            foreach (var app in apps)
            {
                bool isSelected = !string.IsNullOrEmpty(_selectedTrayExePath)
                    && string.Equals(app.ExecutablePath, _selectedTrayExePath, StringComparison.OrdinalIgnoreCase);
                if (isSelected) selectedApp = app;
                grid.Children.Add(BuildTrayIconTile(app, isSelected));
            }

            ContentHost.Children.Add(new ScrollViewer
            {
                Content = grid,
                MaxHeight = 200,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            });

            // Inline Windows 11 Action Strip when user right-clicks any tray icon
            if (selectedApp != null)
            {
                var actionCard = BuildTraySelectedActionCard(selectedApp);
                ContentHost.Children.Add(actionCard);
                if (_animateSelectedTrayCard)
                {
                    _animateSelectedTrayCard = false;
                    if (actionCard is FrameworkElement afe) afe.RenderTransformOrigin = new System.Windows.Point(0.5, 0.0);
                    SpringMotion.AnimateEntrance(this, "tray.card", actionCard, 0, -7, 1.0, 0.0, SpringPreset.Snappy);
                }
            }
        }

        var footerDock = new DockPanel();
        var hint = new TextBlock
        {
            Text = Loc.T("tray.rightClickHint"),
            FontFamily = UiFont,
            FontSize = 11,
            Foreground = MutedBrush(),
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(hint, Dock.Right);
        footerDock.Children.Add(hint);
        footerDock.Children.Add(BuildFooterLink(Loc.T("tray.traySettings"), () => OpenUriAndClose("ms-settings:taskbar")));
        FooterHost.Children.Add(footerDock);
    }

    private UIElement BuildTrayIconTile(TrayAppEntry app, bool isSelected)
    {
        var idleBg = isSelected
            ? new SolidColorBrush(_isDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0))
            : Brushes.Transparent;
        var hoverBg = new SolidColorBrush(_isDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0));
        var borderBrush = isSelected
            ? AccentBrush()
            : Brushes.Transparent;

        UIElement iconEl;
        var iconSrc = _controller.TrayApps.GetTrayAppIcon(app);
        if (iconSrc != null)
        {
            var img = new Image
            {
                Source = iconSrc,
                Width = 18,
                Height = 18,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            iconEl = img;
        }
        else
        {
            iconEl = new TextBlock
            {
                Text = "\uE737",
                FontFamily = FluentIconFont,
                FontSize = 14,
                Foreground = PrimaryBrush(),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        var tile = new Border
        {
            Width = 40,
            Height = 38,
            Margin = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Background = idleBg,
            BorderThickness = new Thickness(1),
            BorderBrush = borderBrush,
            Cursor = Cursors.Hand,
            ToolTip = app.Tooltip,
            Child = iconEl,
        };

        tile.MouseEnter += (_, _) => { if (!isSelected) tile.Background = hoverBg; };
        tile.MouseLeave += (_, _) => tile.Background = idleBg;
        tile.MouseLeftButtonUp += (_, _) =>
        {
            if (IsOwnTrayEntry(app))
            {
                CloseFlyout(immediate: true);
                _controller.OpenSettingsWindow(0);
                return;
            }

            Win32Native.GetCursorPos(out var clickPt);
            bool inverted = _controller.PinnedStore.Settings.InvertedLayout;
            bool isDark = _isDark;
            var statusRc = _controller.GetStatusBarPhysicalBounds();
            CloseFlyout(immediate: true);
            _ = HandleTrayLeftClickAsync(app, clickPt, inverted, isDark, statusRc);
        };
        tile.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (IsOwnTrayEntry(app))
            {
                _selectedTrayExePath = app.ExecutablePath;
                _animateSelectedTrayCard = true;
                RenderAndPosition(animateEntrance: false);
                return;
            }

            Win32Native.GetCursorPos(out var clickPt);
            _ = HandleTrayRightClickAsync(app, clickPt);
        };
        return tile;
    }

    private static bool IsOwnTrayEntry(TrayAppEntry app) =>
        app.PrimaryPid == Environment.ProcessId;

    private async Task HandleTrayLeftClickAsync(
        TrayAppEntry app,
        Win32Native.POINT clickPt,
        bool inverted,
        bool isDark,
        Win32Native.RECT statusRc)
    {
        Win32Native.AllowSetForegroundWindow(Win32Native.ASFW_ANY);
        bool nativeOk = await _controller.TrayApps.TriggerNativeTrayInteractionAsync(
            app,
            rightClick: false,
            clickPt,
            inverted,
            isDark,
            statusRc);
        if (!nativeOk)
        {
            _controller.TrayApps.ActivateOrWakeApp(app);
        }
    }

    private async Task HandleTrayRightClickAsync(TrayAppEntry app, Win32Native.POINT clickPt)
    {
        // Grant Explorer and the target tray app foreground activation right from our active UI thread
        Win32Native.AllowSetForegroundWindow(Win32Native.ASFW_ANY);

        // Keep SystemTray drawer OPEN while the app's own real native Windows right-click menu opens on top!
        bool inverted = _controller.PinnedStore.Settings.InvertedLayout;
        bool isDark = _isDark;
        var statusRc = _controller.GetStatusBarPhysicalBounds();

        _selectedTrayExePath = null;
        _keepOpenForNativeTrayMenu = true;
        _activeNativeTrayMenuHwnd = IntPtr.Zero;
        _activeNativeTrayMenuRect = default;
        _keepOpenUntilUtc = DateTime.UtcNow.AddMilliseconds(2500);
        _deferredDeactivateTimer.Stop();
        _nativeTrayMenuWatchTimer.Start();

        bool nativeOpened = await _controller.TrayApps.TriggerNativeTrayInteractionAsync(
            app,
            rightClick: true,
            clickPt,
            inverted,
            isDark,
            statusRc,
            onPopupDetected: popupHwnd =>
            {
                // Called IMMEDIATELY in parallel the moment the native menu HWND appears (even while ShowContextMenu blocks!)
                Dispatcher.BeginInvoke(() =>
                {
                    if (_keepOpenForNativeTrayMenu)
                    {
                        _activeNativeTrayMenuHwnd = popupHwnd;
                        Win32Native.GetWindowRect(popupHwnd, out _activeNativeTrayMenuRect);
                        _keepOpenUntilUtc = DateTime.UtcNow.AddMinutes(5);
                    }
                });
            });

        await Dispatcher.InvokeAsync(() =>
        {
            if (nativeOpened)
            {
                if (_activeNativeTrayMenuHwnd == IntPtr.Zero && DateTime.UtcNow.AddMilliseconds(1200) < _keepOpenUntilUtc)
                {
                    _keepOpenUntilUtc = DateTime.UtcNow.AddMilliseconds(1200);
                }
                return;
            }

            // Graceful inline fallback ONLY when app has no live UIA NotifyItemIcon
            _keepOpenForNativeTrayMenu = false;
            _activeNativeTrayMenuHwnd = IntPtr.Zero;
            _nativeTrayMenuWatchTimer.Stop();
            if (IsVisible && _currentMode == StatusFlyoutMode.SystemTray)
            {
                _selectedTrayExePath = app.ExecutablePath;
                _animateSelectedTrayCard = true;
                RenderAndPosition(animateEntrance: false);
            }
        });
    }

    private UIElement BuildTraySelectedActionCard(TrayAppEntry app)
    {
        var stack = new StackPanel();

        var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var dismissBtn = BuildIconButton("\uE711", Loc.T("common.hide"), () =>
        {
            _selectedTrayExePath = null;
            RenderAndPosition(animateEntrance: false);
        });
        DockPanel.SetDock(dismissBtn, Dock.Right);
        topRow.Children.Add(dismissBtn);

        var iconSrc = _controller.TrayApps.GetTrayAppIcon(app);
        if (iconSrc != null)
        {
            var img = new Image
            {
                Source = iconSrc,
                Width = 16,
                Height = 16,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            DockPanel.SetDock(img, Dock.Left);
            topRow.Children.Add(img);
        }

        topRow.Children.Add(new TextBlock
        {
            Text = app.DisplayName,
            FontFamily = UiFont,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        stack.Children.Add(topRow);

        var btnGrid = new UniformGrid { Columns = 2 };
        if (IsOwnTrayEntry(app))
        {
            btnGrid.Children.Add(BuildTrayMiniButton("\uE713", Loc.T("common.settings"), accent: true, danger: false, new Thickness(0, 0, 4, 0), () =>
            {
                CloseFlyout();
                _controller.OpenSettingsWindow(0);
            }, toolTip: Loc.T("tray.sertachUISettings")));
            btnGrid.Children.Add(BuildTrayMiniButton("\uE7E8", Loc.T("settings.about.exitBtn"), accent: false, danger: true, new Thickness(4, 0, 0, 0), () =>
            {
                CloseFlyout();
                _controller.RequestShutdown();
            }, toolTip: Loc.T("tray.exitRestore")));
        }
        else
        {
            btnGrid.Children.Add(BuildTrayMiniButton("\uE8A7", Loc.T("common.open"), accent: true, danger: false, new Thickness(0, 0, 4, 0), () =>
            {
                CloseFlyout();
                _controller.TrayApps.ActivateOrWakeApp(app);
            }));
            btnGrid.Children.Add(BuildTrayMiniButton(null, Loc.T("common.close"), accent: false, danger: true, new Thickness(4, 0, 0, 0), () =>
            {
                TrayAppsService.CloseApp(app);
                _selectedTrayExePath = null;
                Dispatcher.InvokeAsync(async () =>
                {
                    await Task.Delay(300);
                    if (IsVisible && _currentMode == StatusFlyoutMode.SystemTray)
                    {
                        RenderAndPosition(animateEntrance: false);
                    }
                });
            }));
        }
        stack.Children.Add(btnGrid);

        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 10),
            Margin = new Thickness(0, 10, 0, 0),
            Background = new SolidColorBrush(_isDark ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0)),
            Child = stack,
        };
    }

    private UIElement BuildTrayMiniButton(string? glyph, string label, bool accent, bool danger, Thickness margin, Action onClick, string? toolTip = null)
    {
        var idleBg = accent
            ? new SolidColorBrush(_isDark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0))
            : danger
                ? new SolidColorBrush(Color.FromRgb(196, 43, 28))
                : new SolidColorBrush(_isDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0));
        var hoverBg = accent
            ? new SolidColorBrush(_isDark ? Color.FromArgb(42, 255, 255, 255) : Color.FromArgb(28, 0, 0, 0))
            : danger
                ? new SolidColorBrush(Color.FromRgb(220, 53, 42))
                : new SolidColorBrush(_isDark ? Color.FromArgb(38, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0));
        var borderBrush = danger
            ? new SolidColorBrush(Color.FromArgb(48, 255, 255, 255))
            : new SolidColorBrush(_isDark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0));
        var fg = danger
            ? Brushes.White
            : PrimaryBrush();

        var inner = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (!string.IsNullOrEmpty(glyph))
        {
            var icon = new TextBlock
            {
                Text = glyph,
                FontFamily = FluentIconFont,
                FontSize = danger ? 11 : 12,
                Foreground = fg,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
            };
            Grid.SetColumn(icon, 0);
            inner.Children.Add(icon);
        }
        var text = new TextBlock
        {
            Text = label,
            FontFamily = UiFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = fg,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(text, 1);
        inner.Children.Add(text);

        var box = new Border
        {
            Height = 31,
            CornerRadius = new CornerRadius(6),
            Margin = margin,
            Padding = new Thickness(8, 0, 8, 0),
            Background = idleBg,
            BorderThickness = new Thickness(1),
            BorderBrush = borderBrush,
            ClipToBounds = true,
            Child = inner,
        };
        var btn = new Button
        {
            Content = box,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = toolTip ?? label,
            Style = CleanButtonStyle,
        };
        btn.MouseEnter += (_, _) => box.Background = hoverBg;
        btn.MouseLeave += (_, _) => box.Background = idleBg;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // AUTHENTIC WINDOWS 11 FLUENT BUILDING BLOCKS
    // ─────────────────────────────────────────────────────────────────────────
    private UIElement BuildWin11Tile(
        string glyph,
        string label,
        bool active,
        bool hasChevron,
        Thickness margin,
        Action onClick)
    {
        var idleBg = active
            ? AccentBrush()
            : new SolidColorBrush(_isDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0));
        var hoverBg = active
            ? AccentHoverBrush()
            : new SolidColorBrush(_isDark ? Color.FromArgb(38, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0));
        var iconFg = active
            ? (_isDark ? new SolidColorBrush(Color.FromRgb(18, 18, 18)) : Brushes.White)
            : PrimaryBrush();

        var pillGrid = new Grid();
        pillGrid.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = FluentIconFont,
            FontSize = 16,
            Foreground = iconFg,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = hasChevron ? new Thickness(0, 0, 18, 0) : new Thickness(0),
        });
        if (hasChevron)
        {
            pillGrid.Children.Add(new Border
            {
                Width = 1,
                Height = 20,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 28, 0),
                Background = active
                    ? new SolidColorBrush(_isDark ? Color.FromArgb(42, 0, 0, 0) : Color.FromArgb(56, 255, 255, 255))
                    : new SolidColorBrush(_isDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0)),
            });
            pillGrid.Children.Add(new TextBlock
            {
                Text = "\uE76C",
                FontFamily = FluentIconFont,
                FontSize = 10,
                Foreground = iconFg,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                Opacity = 0.85,
            });
        }

        var tilePill = new Border
        {
            Height = 46,
            CornerRadius = new CornerRadius(6),
            Background = idleBg,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(16, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0)),
            Child = pillGrid,
        };

        var tileBtn = new Button
        {
            Content = tilePill,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Cursor = Cursors.Hand,
            Style = CleanButtonStyle,
        };
        tileBtn.MouseEnter += (_, _) => tilePill.Background = hoverBg;
        tileBtn.MouseLeave += (_, _) => tilePill.Background = idleBg;
        tileBtn.Click += (_, _) => onClick();

        var wrapper = new StackPanel { Margin = margin };
        wrapper.Children.Add(tileBtn);
        wrapper.Children.Add(new TextBlock
        {
            Text = label,
            Margin = new Thickness(0, 5, 0, 0),
            FontFamily = UiFont,
            FontSize = 11.5,
            Foreground = PrimaryBrush(),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        return wrapper;
    }

    private UIElement BuildFluentSliderRow(
        string glyph,
        int initialValue,
        Action<int> onValueChanged,
        Action? onIconClick,
        Action? onChevronClick,
        bool reserveChevronSpace = false)
    {
        var dock = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };

        if (onChevronClick != null)
        {
            var chevBtn = BuildIconButton("\uE76C", "Çıkış aygıtı seç", onChevronClick, marginLeft: 4);
            DockPanel.SetDock(chevBtn, Dock.Right);
            dock.Children.Add(chevBtn);
        }
        else if (reserveChevronSpace)
        {
            var spacer = new Border { Width = 30, Height = 30, Margin = new Thickness(4, 0, 0, 0) };
            DockPanel.SetDock(spacer, Dock.Right);
            dock.Children.Add(spacer);
        }

        var pctText = new TextBlock
        {
            Text = $"{initialValue}",
            Width = 26,
            TextAlignment = TextAlignment.Right,
            FontFamily = UiFont,
            FontSize = 11.5,
            Foreground = MutedBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 2, 0),
        };
        DockPanel.SetDock(pctText, Dock.Right);
        dock.Children.Add(pctText);

        UIElement leftIcon = onIconClick != null
            ? BuildIconButton(glyph, "Sessize al / aç", onIconClick)
            : new Border
            {
                Width = 30,
                Height = 30,
                Child = new TextBlock
                {
                    Text = glyph,
                    FontFamily = FluentIconFont,
                    FontSize = 15.5,
                    Foreground = PrimaryBrush(),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
        DockPanel.SetDock(leftIcon, Dock.Left);
        dock.Children.Add(leftIcon);

        var slider = new Slider
        {
            Style = (Style)FindResource("Win11FluentSlider"),
            Minimum = 0,
            Maximum = 100,
            Value = Math.Clamp(initialValue, 0, 100),
            Foreground = AccentBrush(),
            BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(62, 255, 255, 255) : Color.FromArgb(46, 0, 0, 0)),
            Background = new SolidColorBrush(_isDark ? Color.FromRgb(64, 64, 64) : Colors.White),
            Margin = new Thickness(6, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        slider.ValueChanged += (_, e) =>
        {
            int v = (int)Math.Round(e.NewValue);
            pctText.Text = $"{v}";
            onValueChanged(v);
        };
        dock.Children.Add(slider);

        return dock;
    }

    private UIElement BuildIconButton(
        string glyph,
        string tooltip,
        Action onClick,
        double marginLeft = 0,
        Action<TextBlock>? onIconCreated = null)
    {
        var hoverBg = new SolidColorBrush(_isDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0));
        var icon = new TextBlock
        {
            Text = glyph,
            FontFamily = FluentIconFont,
            FontSize = 14,
            Foreground = PrimaryBrush(),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        onIconCreated?.Invoke(icon);
        var box = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(marginLeft, 0, 0, 0),
            Background = Brushes.Transparent,
            Child = icon,
        };
        var btn = new Button
        {
            Content = box,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            ToolTip = tooltip,
            Cursor = Cursors.Hand,
            Style = CleanButtonStyle,
        };
        btn.MouseEnter += (_, _) => box.Background = hoverBg;
        btn.MouseLeave += (_, _) => box.Background = Brushes.Transparent;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private UIElement BuildSmallActionPill(string text, bool accent, Action onClick)
    {
        var idleBg = accent
            ? AccentBrush()
            : new SolidColorBrush(_isDark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0));
        var hoverBg = accent
            ? AccentHoverBrush()
            : new SolidColorBrush(_isDark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0));

        var box = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(6, 0, 0, 0),
            Background = idleBg,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontFamily = UiFont,
                FontSize = 11.5,
                FontWeight = accent ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = accent
                    ? (_isDark ? new SolidColorBrush(Color.FromRgb(18, 18, 18)) : Brushes.White)
                    : PrimaryBrush(),
            },
        };
        var btn = new Button
        {
            Content = box,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            Style = CleanButtonStyle,
        };
        btn.MouseEnter += (_, _) => box.Background = hoverBg;
        btn.MouseLeave += (_, _) => box.Background = idleBg;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private UIElement BuildFooterPillButton(UIElement content, Action onClick)
    {
        var hoverBg = new SolidColorBrush(_isDark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0));
        var box = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 5, 8, 5),
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = content,
        };
        var btn = new Button
        {
            Content = box,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            Style = CleanButtonStyle,
        };
        btn.MouseEnter += (_, _) => box.Background = hoverBg;
        btn.MouseLeave += (_, _) => box.Background = Brushes.Transparent;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private UIElement BuildFooterLink(string text, Action onClick) =>
        BuildFooterPillButton(new TextBlock
        {
            Text = text,
            FontFamily = UiFont,
            FontSize = 12,
            Foreground = PrimaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
        }, onClick);

    private Border BuildDivider(Thickness margin) => new()
    {
        Height = 1,
        Margin = margin,
        Background = new SolidColorBrush(_isDark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0)),
    };

    private void SwitchMode(StatusFlyoutMode next)
    {
        bool captureOk = IsVisible && !_isClosing && CaptureOutgoingSnapshot();
        if (_currentMode == StatusFlyoutMode.Wifi && next != StatusFlyoutMode.Wifi)
        {
            ClearWifiPassword();
        }
        StatusFlyoutMode prev = _currentMode;
        if (prev == StatusFlyoutMode.ControlCenter && next != StatusFlyoutMode.ControlCenter)
        {
            _pendingHorizontalSlideDir = 1;
        }
        else if (prev != StatusFlyoutMode.ControlCenter && next == StatusFlyoutMode.ControlCenter)
        {
            _pendingHorizontalSlideDir = -1;
        }
        else
        {
            _pendingHorizontalSlideDir = 0;
            if (captureOk) ClearOutgoingSnapshot();
        }
        _currentMode = next;
        RenderAndPosition(animateEntrance: true, wasVisibleOverride: IsVisible && !_isClosing, prevLeftOverride: Left + PadLeft, prevModeOverride: prev);
    }

    private void ClearWifiPassword()
    {
        _wifiPasswordBox?.Clear();
        _wifiPasswordBox = null;
        _wifiPasswordPlainBox?.Clear();
        _wifiPasswordPlainBox = null;
        _wifiPassword = string.Empty;
        _wifiPasswordSsid = null;
        _wifiPasswordVisible = false;
        _wifiForcePasswordSsid = null;
    }

    private static string GetWifiGlyph(int bars, bool connected)
    {
        if (!connected) return "\uF384"; // Official Windows 11 NetworkOffline (crossed globe)
        return bars switch
        {
            >= 3 => "\uE701",
            2 => "\uE874",
            1 => "\uE873",
            _ => "\uE872",
        };
    }

    private static string GetVolumeGlyph(int volume, bool muted)
    {
        if (muted || volume <= 0) return "\uE74F";
        if (volume < 33) return "\uE993";
        if (volume < 66) return "\uE994";
        return "\uE995";
    }

    private static readonly string[] BatteryGlyphs =
    {
        "\uE850", "\uE851", "\uE852", "\uE853", "\uE854",
        "\uE855", "\uE856", "\uE857", "\uE858", "\uE859", "\uE83F",
    };

    private static readonly string[] BatteryChargingGlyphs =
    {
        "\uE85A", "\uE85B", "\uE85C", "\uE85D", "\uE85E",
        "\uE85F", "\uE860", "\uE861", "\uE862", "\uE83E", "\uEA93",
    };

    private static string GetBatteryGlyph(int pct, bool charging)
    {
        int step = Math.Clamp((pct + 5) / 10, 0, 10);
        return charging ? BatteryChargingGlyphs[step] : BatteryGlyphs[step];
    }

    private SolidColorBrush PrimaryBrush() =>
        new(_isDark ? Color.FromArgb(245, 255, 255, 255) : Color.FromArgb(238, 24, 24, 24));

    private SolidColorBrush MutedBrush() =>
        new(_isDark ? Color.FromArgb(160, 255, 255, 255) : Color.FromArgb(142, 24, 24, 24));

    private SolidColorBrush AccentBrush() =>
        new(_isDark ? Color.FromRgb(96, 205, 255) : Color.FromRgb(0, 103, 192));

    private SolidColorBrush AccentHoverBrush() =>
        new(_isDark ? Color.FromRgb(122, 214, 255) : Color.FromRgb(22, 122, 214));

    private void ApplyBrightnessThrottled(int val)
    {
        var now = DateTime.UtcNow;
        if ((now - _lastBrightnessApplyUtc).TotalMilliseconds < 35) return;
        _lastBrightnessApplyUtc = now;
        SystemStatusService.SetBrightness(val);
    }

    private void OpenUriAndClose(string uri)
    {
        CloseFlyout(immediate: true);
        try { Process.Start(new ProcessStartInfo { FileName = uri, UseShellExecute = true }); }
        catch { }
    }

    private void ApplySurfaceTheme(bool isDark)
    {
        if (isDark)
        {
            var cardBg = new SolidColorBrush(Color.FromArgb(236, 31, 32, 36));
            RootSurface.Background = cardBg;
            FlyoutShadow.Background = cardBg;
            RootSurface.BorderBrush = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255));
            FooterSurface.Background = new SolidColorBrush(Color.FromArgb(242, 24, 25, 29));
            FooterSurface.BorderBrush = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255));
            FlyoutShadowEffect.Opacity = 0.50;
            GlassSheenOverlay.Opacity = 1.0;
        }
        else
        {
            var cardBg = new SolidColorBrush(Color.FromArgb(244, 244, 245, 248));
            RootSurface.Background = cardBg;
            FlyoutShadow.Background = cardBg;
            RootSurface.BorderBrush = new SolidColorBrush(Color.FromArgb(34, 0, 0, 0));
            FooterSurface.Background = new SolidColorBrush(Color.FromArgb(246, 234, 237, 241));
            FooterSurface.BorderBrush = new SolidColorBrush(Color.FromArgb(18, 0, 0, 0));
            FlyoutShadowEffect.Opacity = 0.22;
            GlassSheenOverlay.Opacity = 0.35;
        }
    }

    private static Style CreateCleanButtonStyle()
    {
        var style = new Style(typeof(Button));
        var factory = new FrameworkElementFactory(typeof(ContentPresenter));
        var template = new ControlTemplate(typeof(Button)) { VisualTree = factory };
        style.Setters.Add(new Setter(TemplateProperty, template));
        return style;
    }
}
