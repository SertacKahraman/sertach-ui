using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using SertachUI.Native;
using SertachUI.Services;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using FontFamily = System.Windows.Media.FontFamily;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using VerticalAlignment = System.Windows.VerticalAlignment;
using Cursors = System.Windows.Input.Cursors;

namespace SertachUI.Windows;

/// <summary>
/// Native Windows 11 Mica Alt Settings window (zero extra WebView2 processes, real DWM accent color,
/// resizable WindowChrome with snap layouts, live search, in-place animated controls, and 0% idle CPU).
/// </summary>
public partial class SettingsWindow : Window
{
    private enum SettingsTab
    {
        General = 0,
        Appearance = 1,
        DockDesktop = 2,
        DynamicIsland = 3,
        About = 4,
    }

    private static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Segoe UI");
    private static readonly FontFamily FluentIconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas");
    private static readonly CubicEase EaseOut = new() { EasingMode = EasingMode.EaseOut };

    private readonly ShellController _controller;
    private readonly DispatcherTimer _telemetryTimer;
    private readonly DispatcherTimer _toastTimer;
    private readonly Style _cleanButtonStyle;

    private IntPtr _hwnd;
    private SettingsTab _activeTab = SettingsTab.General;
    private int _previousTabIndex = -1;
    private bool _navPillInitialized;
    private bool _isDark = true;
    private bool _hasSystemBackdrop;
    private string _searchQuery = string.Empty;
    private bool _suppressSearchEvent;

    private Color _accentColor = Color.FromRgb(96, 205, 255);
    private Color _accentHoverColor = Color.FromRgb(122, 214, 255);
    private Color _accentInkColor = Color.FromRgb(17, 19, 24);

    private TextBlock? _ramMetricText;
    private TextBlock? _dockMetricText;
    private TextBlock? _desktopMetricText;
    private TextBlock? _uptimeMetricText;

    internal SettingsWindow(ShellController controller, int initialTabIndex = 0)
    {
        InitializeComponent();
        _controller = controller;
        _cleanButtonStyle = (Style)FindResource("CleanButtonStyle");
        _activeTab = Enum.IsDefined(typeof(SettingsTab), initialTabIndex)
            ? (SettingsTab)initialTabIndex
            : SettingsTab.General;

        TryLoadWindowIcon();

        _telemetryTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(1500),
        };
        _telemetryTimer.Tick += (_, _) => UpdateTelemetryMetrics();

        _toastTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(2800),
        };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            HideToast();
        };

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            if (HwndSource.FromHwnd(_hwnd)?.CompositionTarget != null)
            {
                HwndSource.FromHwnd(_hwnd)!.CompositionTarget!.BackgroundColor = Colors.Transparent;
            }
            // Disable title-bar double-click maximize (WS_MAXIMIZEBOX) while preserving edge resize
            long style = Win32Native.GetWindowLongPtr(_hwnd, Win32Native.GWL_STYLE).ToInt64();
            Win32Native.SetWindowLongPtr(_hwnd, Win32Native.GWL_STYLE, new IntPtr(style & ~0x00010000L));
            var margins = new Win32Native.MARGINS(-1);
            Win32Native.DwmExtendFrameIntoClientArea(_hwnd, ref margins);
            ApplyWindowThemeAndChrome();
        };

        IsVisibleChanged += (_, _) => SyncTelemetryTimer();

        bool _closed = false;
        RootGrid.Opacity = 0.0;
        WindowSlideTransform.Y = 8.0;
        WindowScaleTransform.ScaleX = 1.0;
        WindowScaleTransform.ScaleY = 1.0;
        ContentRendered += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_closed) return;
            SpringMotion.AnimateFrom(this, "win.y", 8.0, 0.0, SpringPreset.Smooth, v => WindowSlideTransform.Y = v);
            SpringMotion.AnimateFrom(this, "win.opacity", 0.0, 1.0, SpringPreset.Smooth with { Precision = 0.005 }, v => RootGrid.Opacity = Math.Clamp(v, 0.0, 1.0));
        }));

        _controller.Updater.StateChanged += OnUpdaterStateChanged;
        Closed += (_, _) =>
        {
            _closed = true;
            _controller.Updater.StateChanged -= OnUpdaterStateChanged;
            _telemetryTimer.Stop();
            _toastTimer.Stop();
            SpringMotion.CancelByOwner(this);
        };

        PreviewKeyDown += HandleWindowPreviewKeyDown;

        SearchClearBtn.MouseEnter += (_, _) =>
            SearchClearBg.Background = new SolidColorBrush(_isDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0));
        SearchClearBtn.MouseLeave += (_, _) =>
            SearchClearBg.Background = Brushes.Transparent;

        RefreshView();
    }

    public void SelectTab(int tabIndex)
    {
        if (!Enum.IsDefined(typeof(SettingsTab), tabIndex)) return;
        int prevIdx = (int)_activeTab;
        _previousTabIndex = prevIdx;
        _activeTab = (SettingsTab)tabIndex;
        int dir = tabIndex >= prevIdx ? 1 : -1;
        if (!string.IsNullOrEmpty(_searchQuery))
        {
            ClearSearchInternal(rebuild: false);
        }
        ContentScroll.ScrollToTop();
        BuildNavRail();
        BuildActiveContent(animate: true, slideDirection: dir);
    }

    public void RefreshView()
    {
        double savedScroll = ContentScroll.VerticalOffset;
        _isDark = ResolveWindowDarkTheme();
        ResolveSystemAccentColors();

        FlowDirection = Loc.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
        string appTitle = Loc.T("settings.title");
        Title = appTitle;
        TitleText.Text = appTitle;
        SearchPlaceholder.Text = Loc.T("settings.search.placeholder");
        SearchClearBtn.ToolTip = Loc.T("settings.search.clear");
        SidebarFooterText.Text = $"Sertach UI {AppUpdateService.CurrentVersionText}";
        MinimizeBtn.ToolTip = Loc.T("common.minimize");
        CloseBtn.ToolTip = Loc.T("common.close");

        ApplyWindowThemeAndChrome();
        BuildNavRail();
        BuildActiveContent(animate: false);

        if (savedScroll > 0)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                ContentScroll.ScrollToVerticalOffset(Math.Min(savedScroll, ContentScroll.ScrollableHeight));
            }));
        }
    }

    private void OnUpdaterStateChanged()
    {
        if (_activeTab == SettingsTab.About && IsVisible && string.IsNullOrEmpty(_searchQuery))
        {
            RefreshView();
        }
    }

    private void TryLoadWindowIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/SertachUI.ico", UriKind.Absolute);
            var decoder = BitmapDecoder.Create(uri, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var best = decoder.Frames.OrderByDescending(f => f.PixelWidth).FirstOrDefault();
            if (best != null)
            {
                TitleIcon.Source = best;
                Icon = best;
            }
        }
        catch
        {
            TitleIcon.Visibility = Visibility.Collapsed;
        }
    }

    private bool ResolveWindowDarkTheme()
    {
        string theme = _controller.PinnedStore.Settings.Theme ?? "adaptive";
        if (theme.Equals("light", StringComparison.OrdinalIgnoreCase)) return false;
        if (theme.Equals("dark", StringComparison.OrdinalIgnoreCase)) return true;
        return !SystemStatusService.ReadSystemUsesLightTheme();
    }

    private void ResolveSystemAccentColors()
    {
        if (_controller.TryGetWallpaperAccent(_isDark, out var wpAcc))
        {
            var (h, s, _) = RgbToHsl(wpAcc);
            double clampedS = s < 0.08 ? s : Math.Clamp(s, 0.42, 0.90);
            if (_isDark)
            {
                _accentColor = HslToRgb(h, clampedS, 0.68);
                _accentHoverColor = HslToRgb(h, clampedS, 0.74);
                _accentInkColor = Color.FromRgb(17, 19, 24);
            }
            else
            {
                _accentColor = HslToRgb(h, clampedS, 0.39);
                _accentHoverColor = HslToRgb(h, clampedS, 0.33);
                _accentInkColor = Colors.White;
            }
            return;
        }

        if (_isDark)
        {
            _accentColor = Color.FromRgb(96, 205, 255);
            _accentHoverColor = Color.FromRgb(122, 214, 255);
            _accentInkColor = Color.FromRgb(17, 19, 24);
        }
        else
        {
            _accentColor = Color.FromRgb(0, 103, 192);
            _accentHoverColor = Color.FromRgb(22, 122, 214);
            _accentInkColor = Colors.White;
        }
    }

    private void ApplyWindowThemeAndChrome()
    {
        if (_hwnd != IntPtr.Zero)
        {
            int darkMode = _isDark ? 1 : 0;
            Win32Native.DwmSetWindowAttribute(_hwnd, Win32Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

            int corner = Win32Native.DWMWCP_ROUND;
            Win32Native.DwmSetWindowAttribute(_hwnd, Win32Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            // COLORREF is 0x00BBGGRR
            int borderColor = _isDark ? 0x003A3A3D : 0x00D2D5DC;
            Win32Native.DwmSetWindowAttribute(_hwnd, Win32Native.DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));

            _hasSystemBackdrop = TrySetBackdrop(Win32Native.DWMSBT_TABBEDWINDOW)
                || TrySetBackdrop(Win32Native.DWMSBT_MAINWINDOW)
                || TrySetBackdrop(Win32Native.DWMSBT_TRANSIENTWINDOW);
        }

        // Display two-tone wallpaper gradient when enabled; otherwise restore Sertach UI's original dark/light gradient
        if (_controller.TryGetWallpaperShellGradient(_isDark, out var wpGrad))
        {
            var wp = _controller.GetActiveWallpaperPalette()!;
            RootGrid.Background = wpGrad;
            ContentPane.Background = new SolidColorBrush(_isDark
                ? Color.FromArgb(132, wp.GlassDark.R, wp.GlassDark.G, wp.GlassDark.B)
                : Color.FromArgb(196, wp.GlassLight.R, wp.GlassLight.G, wp.GlassLight.B));
        }
        else
        {
            var defaultGrad = new LinearGradientBrush(
                _isDark
                    ? new GradientStopCollection
                    {
                        new(Color.FromArgb(0xFC, 0x18, 0x19, 0x1D), 0.00),
                        new(Color.FromArgb(0xFA, 0x1F, 0x20, 0x24), 0.55),
                        new(Color.FromArgb(0xF6, 0x29, 0x2A, 0x30), 1.00),
                    }
                    : new GradientStopCollection
                    {
                        new(Color.FromArgb(0xFC, 0xF4, 0xF5, 0xF8), 0.00),
                        new(Color.FromArgb(0xFA, 0xEC, 0xEE, 0xF2), 0.55),
                        new(Color.FromArgb(0xF7, 0xE3, 0xE6, 0xEC), 1.00),
                    },
                new System.Windows.Point(0, 0),
                new System.Windows.Point(0, 1));
            defaultGrad.Freeze();
            RootGrid.Background = defaultGrad;
            ContentPane.Background = new SolidColorBrush(_isDark
                ? Color.FromArgb(132, 28, 30, 36)
                : Color.FromArgb(196, 244, 245, 248));
        }
        ContentPane.BorderBrush = new SolidColorBrush(_isDark
            ? Color.FromArgb(22, 255, 255, 255)
            : Color.FromArgb(20, 0, 0, 0));

        // Dynamic resource brushes for ScrollBar and Caption buttons
        Resources["ScrollThumbIdle"] = new SolidColorBrush(_isDark ? Color.FromArgb(72, 255, 255, 255) : Color.FromArgb(64, 0, 0, 0));
        Resources["ScrollThumbHover"] = new SolidColorBrush(_isDark ? Color.FromArgb(124, 255, 255, 255) : Color.FromArgb(112, 0, 0, 0));
        Resources["ScrollThumbDrag"] = new SolidColorBrush(_isDark ? Color.FromArgb(164, 255, 255, 255) : Color.FromArgb(148, 0, 0, 0));
        Resources["CaptionHoverBg"] = new SolidColorBrush(_isDark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0));
        Resources["CaptionPressedBg"] = new SolidColorBrush(_isDark ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(28, 0, 0, 0));

        TitleText.Foreground = PrimaryBrush();
        MinimizeBtn.Foreground = PrimaryBrush();
        CloseBtn.Foreground = PrimaryBrush();
        SidebarFooterText.Foreground = TertiaryBrush();

        // Search box styling
        UpdateSearchBoxVisuals();

        // Floating toast styling
        ToastBanner.Background = new SolidColorBrush(_isDark ? Color.FromArgb(245, 44, 46, 54) : Color.FromArgb(248, 255, 255, 255));
        ToastBanner.BorderBrush = SurfaceBorderBrush();
        ToastGlyph.Foreground = AccentBrush();
        ToastText.Foreground = PrimaryBrush();
    }

    private bool TrySetBackdrop(int backdropType)
    {
        int value = backdropType;
        return Win32Native.DwmSetWindowAttribute(_hwnd, Win32Native.DWMWA_SYSTEMBACKDROP_TYPE, ref value, sizeof(int)) == 0;
    }

    private void UpdateSearchBoxVisuals()
    {
        bool focused = SearchInput.IsKeyboardFocused;
        SearchBoxBorder.Background = new SolidColorBrush(_isDark
            ? Color.FromArgb(focused ? (byte)36 : (byte)18, 255, 255, 255)
            : Color.FromArgb(focused ? (byte)255 : (byte)215, 255, 255, 255));
        SearchBoxBorder.BorderBrush = new SolidColorBrush(_isDark
            ? Color.FromArgb(focused ? (byte)52 : (byte)28, 255, 255, 255)
            : Color.FromArgb(focused ? (byte)42 : (byte)28, 0, 0, 0));
        SearchFocusLine.Background = AccentBrush();
        SearchFocusLine.Visibility = focused ? Visibility.Visible : Visibility.Collapsed;
        SearchInput.Foreground = PrimaryBrush();
        SearchInput.CaretBrush = PrimaryBrush();
        SearchPlaceholder.Foreground = TertiaryBrush();
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        SearchClearBtn.Visibility = string.IsNullOrEmpty(SearchInput.Text) ? Visibility.Collapsed : Visibility.Visible;
        SearchClearGlyph.Foreground = SecondaryBrush();
        SearchIconGlyph.Foreground = focused ? AccentBrush() : SecondaryBrush();
    }

    private void HandleWindowPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            SearchInput.Focus();
            SearchInput.SelectAll();
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (!string.IsNullOrEmpty(SearchInput.Text))
            {
                ClearSearchInternal(rebuild: true);
                Focus();
            }
            else
            {
                Close();
            }
        }
    }

    private void MinimizeBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void SearchInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateSearchBoxVisuals();
        if (_suppressSearchEvent) return;

        string next = SearchInput.Text ?? string.Empty;
        if (string.Equals(next, _searchQuery, StringComparison.Ordinal)) return;

        _searchQuery = next;
        ContentScroll.ScrollToTop();
        BuildNavRail();
        BuildActiveContent(animate: false);
    }

    private void SearchInput_FocusChanged(object sender, RoutedEventArgs e) => UpdateSearchBoxVisuals();

    private void SearchClearBtn_Click(object sender, RoutedEventArgs e)
    {
        ClearSearchInternal(rebuild: true);
        SearchInput.Focus();
    }

    private void ClearSearchInternal(bool rebuild)
    {
        _suppressSearchEvent = true;
        SearchInput.Text = string.Empty;
        _searchQuery = string.Empty;
        _suppressSearchEvent = false;
        UpdateSearchBoxVisuals();

        if (rebuild)
        {
            ContentScroll.ScrollToTop();
            BuildNavRail();
            BuildActiveContent(animate: true);
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // NAVIGATION RAIL
    // ─────────────────────────────────────────────────────────────────────────
    private void BuildNavRail()
    {
        NavRailHost.Children.Clear();
        bool inSearch = !string.IsNullOrWhiteSpace(_searchQuery);

        (SettingsTab Tab, string Glyph, string Label)[] items =
        {
            (SettingsTab.General, "\uE713", Loc.T("settings.tab.general")),
            (SettingsTab.Appearance, "\uE790", Loc.T("settings.tab.appearance")),
            (SettingsTab.DockDesktop, "\uE7F4", Loc.T("settings.tab.dockDesktop")),
            (SettingsTab.DynamicIsland, "\uE95E", Loc.T("settings.tab.dynamicIsland")),
            (SettingsTab.About, "\uE946", Loc.T("settings.tab.about")),
        };

        foreach (var item in items)
        {
            bool selected = !inSearch && item.Tab == _activeTab;
            var idleBg = selected
                ? new SolidColorBrush(_isDark ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0))
                : Brushes.Transparent;
            var hoverBg = new SolidColorBrush(_isDark ? Color.FromArgb(14, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0));
            var pressedBg = new SolidColorBrush(_isDark ? Color.FromArgb(10, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0));

            var row = new Grid { Height = 36 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var glyph = new TextBlock
            {
                Text = item.Glyph,
                FontFamily = FluentIconFont,
                FontSize = 15,
                Foreground = selected ? PrimaryBrush() : SecondaryBrush(),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0),
            };
            Grid.SetColumn(glyph, 0);
            row.Children.Add(glyph);

            var label = new TextBlock
            {
                Text = item.Label,
                FontFamily = UiFont,
                FontSize = 13,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = selected ? PrimaryBrush() : SecondaryBrush(),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 10, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetColumn(label, 1);
            row.Children.Add(label);

            var container = new Border
            {
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(0, 0, 0, 3),
                Background = idleBg,
                Child = row,
            };

            var btn = new Button
            {
                Content = container,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Style = _cleanButtonStyle,
            };
            btn.MouseEnter += (_, _) => { if (!selected) container.Background = hoverBg; };
            btn.MouseLeave += (_, _) => container.Background = idleBg;
            btn.PreviewMouseLeftButtonDown += (_, _) => container.Background = pressedBg;
            btn.PreviewMouseLeftButtonUp += (_, _) => container.Background = selected ? idleBg : hoverBg;
            btn.Click += (_, _) =>
            {
                if (!inSearch && _activeTab == item.Tab) return;
                int prevIdx = _previousTabIndex >= 0 ? _previousTabIndex : (int)_activeTab;
                int nextIdx = (int)item.Tab;
                int dir = nextIdx >= prevIdx ? 1 : -1;
                _previousTabIndex = (int)_activeTab;
                _activeTab = item.Tab;
                if (inSearch)
                {
                    ClearSearchInternal(rebuild: false);
                }
                ContentScroll.ScrollToTop();
                BuildNavRail();
                BuildActiveContent(animate: true, slideDirection: dir);
            };

            NavRailHost.Children.Add(btn);
        }

        // Gliding accent indicator pill
        NavActivePill.Background = AccentBrush();
        var opPreset = SpringPreset.Snappy with { Precision = 0.004 };
        if (inSearch)
        {
            SpringMotion.Animate(this, "nav.pill.op", NavActivePill.Opacity, 0.0, opPreset, v => NavActivePill.Opacity = Math.Clamp(v, 0.0, 1.0));
        }
        else
        {
            int idx = (int)_activeTab;
            double targetY = idx * 39.0 + 10.0;
            if (!_navPillInitialized)
            {
                NavPillTranslate.Y = targetY;
                NavPillScale.ScaleY = 1.0;
                NavActivePill.Opacity = 1.0;
                _navPillInitialized = true;
            }
            else
            {
                SpringMotion.Animate(this, "nav.pill.y", NavPillTranslate.Y, targetY, SpringPreset.Smooth, v => NavPillTranslate.Y = v);
                SpringMotion.Animate(this, "nav.pill.op", NavActivePill.Opacity, 1.0, opPreset, v => NavActivePill.Opacity = Math.Clamp(v, 0.0, 1.0));
                if (Math.Abs(NavPillTranslate.Y - targetY) > 1.0)
                {
                    SpringMotion.AnimateFrom(this, "nav.pill.sy", 1.25, 1.0, SpringPreset.Snappy with { Precision = 0.005 }, v => NavPillScale.ScaleY = v);
                }
            }
        }
    }

    private void BuildActiveContent(bool animate, int slideDirection = 0)
    {
        _telemetryTimer.Stop();
        _ramMetricText = null;
        _dockMetricText = null;
        _desktopMetricText = null;
        _uptimeMetricText = null;
        PageContentHost.Children.Clear();

        if (!string.IsNullOrWhiteSpace(_searchQuery))
        {
            BuildSearchResultsPage(_searchQuery.Trim());
        }
        else
        {
            switch (_activeTab)
            {
                case SettingsTab.General:
                    BuildGeneralPage();
                    break;
                case SettingsTab.Appearance:
                    BuildAppearancePage();
                    break;
                case SettingsTab.DockDesktop:
                    BuildDockDesktopPage();
                    break;
                case SettingsTab.DynamicIsland:
                    BuildDynamicIslandPage();
                    break;
                case SettingsTab.About:
                    BuildAboutPage();
                    UpdateTelemetryMetrics();
                    SyncTelemetryTimer();
                    break;
            }
        }

        if (animate)
        {
            AnimatePageEntrance(slideDirection);
        }
        else
        {
            SpringMotion.Cancel(this, "page.op");
            SpringMotion.Cancel(this, "page.y");
            SpringMotion.Cancel(this, "page.sc");
            PageContentHost.BeginAnimation(OpacityProperty, null);
            PageSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
            PageContentHost.Opacity = 1;
            PageScaleTransform.ScaleX = 1;
            PageScaleTransform.ScaleY = 1;
            PageSlideTransform.Y = 0;
        }
    }

    private void SyncTelemetryTimer()
    {
        bool shouldRun = IsVisible
            && _activeTab == SettingsTab.About
            && string.IsNullOrWhiteSpace(_searchQuery);
        if (shouldRun)
        {
            if (!_telemetryTimer.IsEnabled) _telemetryTimer.Start();
        }
        else
        {
            _telemetryTimer.Stop();
        }
    }

    private void AnimatePageEntrance(int slideDirection)
    {
        PageContentHost.BeginAnimation(OpacityProperty, null);
        PageSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);

        SpringMotion.Cancel(this, "page.sc");
        PageScaleTransform.ScaleX = 1.0;
        PageScaleTransform.ScaleY = 1.0;

        double fromY = slideDirection >= 0 ? 12.0 : -12.0;
        SpringMotion.AnimateFrom(this, "page.y", fromY, 0.0, SpringPreset.Smooth, v => PageSlideTransform.Y = v);
        SpringMotion.AnimateFrom(this, "page.op", 0.0, 1.0, SpringPreset.Snappy with { Precision = 0.005 }, v => PageContentHost.Opacity = Math.Clamp(v, 0.0, 1.0));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // FLOATING TOAST
    // ─────────────────────────────────────────────────────────────────────────
    private void ShowToast(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        ToastText.Text = message;
        ToastBanner.Visibility = Visibility.Visible;

        SpringMotion.Cancel(this, "toast.sc");
        ToastScaleTransform.ScaleX = 1.0;
        ToastScaleTransform.ScaleY = 1.0;

        SpringMotion.Animate(this, "toast.op", ToastBanner.Opacity, 1.0, SpringPreset.Snappy with { Precision = 0.005 }, v => ToastBanner.Opacity = Math.Clamp(v, 0.0, 1.0));
        SpringMotion.Animate(this, "toast.y", ToastSlideTransform.Y, 0.0, SpringPreset.Snappy, v => ToastSlideTransform.Y = v);

        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HideToast()
    {
        SpringMotion.Cancel(this, "toast.sc");
        ToastScaleTransform.ScaleX = 1.0;
        ToastScaleTransform.ScaleY = 1.0;

        SpringMotion.Animate(this, "toast.y", ToastSlideTransform.Y, 14.0, SpringPreset.QuickExit, v => ToastSlideTransform.Y = v, initialVelocity: 60.0);
        SpringMotion.Animate(this, "toast.op", ToastBanner.Opacity, 0.0, SpringPreset.QuickExit with { Precision = 0.035 }, v => ToastBanner.Opacity = Math.Clamp(v, 0.0, 1.0), () =>
        {
            if (!_toastTimer.IsEnabled)
            {
                ToastBanner.Visibility = Visibility.Collapsed;
            }
        }, initialVelocity: -3.0);
    }

    private static void OpenPathSafe(string path)
    {
        try
        {
            if (Directory.Exists(path) || File.Exists(path))
            {
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            }
        }
        catch
        {
            // Ignore shell launch errors
        }
    }

    private void UpdateTelemetryMetrics()
    {
        if (!IsVisible || _activeTab != SettingsTab.About || !string.IsNullOrWhiteSpace(_searchQuery)) return;
        try
        {
            using var proc = Process.GetCurrentProcess();
            double ramMb = proc.WorkingSet64 / (1024.0 * 1024.0);
            var uptime = DateTime.Now - proc.StartTime;
            string uptimeText = uptime.TotalHours >= 1
                ? Loc.T("settings.about.uptimeHM", (int)uptime.TotalHours, uptime.Minutes)
                : uptime.TotalMinutes >= 1
                    ? Loc.T("settings.about.uptimeMS", (int)uptime.TotalMinutes, uptime.Seconds)
                    : Loc.T("settings.about.uptimeS", Math.Max(0, (int)uptime.TotalSeconds));

            if (_ramMetricText != null) _ramMetricText.Text = $"{ramMb:0} MB";
            if (_dockMetricText != null) _dockMetricText.Text = _controller.WindowTracker.CurrentApps.Count.ToString();
            if (_desktopMetricText != null) _desktopMetricText.Text = _controller.DesktopItems.CurrentItems.Count.ToString();
            if (_uptimeMetricText != null) _uptimeMetricText.Text = uptimeText;
        }
        catch
        {
            // Ignore transient metric read error
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // HSL COLOR HELPERS (for contrast-clamped Windows accent)
    // ─────────────────────────────────────────────────────────────────────────
    private static (double H, double S, double L) RgbToHsl(Color c)
    {
        double r = c.R / 255.0;
        double g = c.G / 255.0;
        double b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        double l = (max + min) / 2.0;

        if (delta < 0.0001) return (0, 0, l);

        double s = l > 0.5 ? delta / (2.0 - max - min) : delta / (max + min);
        double h;
        if (Math.Abs(max - r) < 0.0001) h = ((g - b) / delta) + (g < b ? 6 : 0);
        else if (Math.Abs(max - g) < 0.0001) h = ((b - r) / delta) + 2;
        else h = ((r - g) / delta) + 4;
        h /= 6.0;
        return (h, s, l);
    }

    private static Color HslToRgb(double h, double s, double l)
    {
        if (s < 0.0001)
        {
            byte v = (byte)Math.Round(Math.Clamp(l, 0, 1) * 255);
            return Color.FromRgb(v, v, v);
        }

        double q = l < 0.5 ? l * (1 + s) : l + s - (l * s);
        double p = 2 * l - q;
        byte r = (byte)Math.Round(Math.Clamp(HueToChannel(p, q, h + 1.0 / 3.0), 0, 1) * 255);
        byte g = (byte)Math.Round(Math.Clamp(HueToChannel(p, q, h), 0, 1) * 255);
        byte b = (byte)Math.Round(Math.Clamp(HueToChannel(p, q, h - 1.0 / 3.0), 0, 1) * 255);
        return Color.FromRgb(r, g, b);
    }

    private static double HueToChannel(double p, double q, double t)
    {
        if (t < 0) t += 1;
        if (t > 1) t -= 1;
        if (t < 1.0 / 6.0) return p + (q - p) * 6 * t;
        if (t < 0.5) return q;
        if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6;
        return p;
    }
}
