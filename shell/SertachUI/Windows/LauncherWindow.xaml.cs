using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SertachUI.Native;
using SertachUI.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Clipboard = System.Windows.Clipboard;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using LinearGradientBrush = System.Windows.Media.LinearGradientBrush;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Windows;

/// <summary>
/// 1:1 Oriel 2-Column Spotlight / Raycast Launcher.
/// Uses genuine Windows 11 native icons (shell:AppsFolder + IShellItemImageFactory),
/// async STA icon loading with pre-frozen brushes for zero-freeze 120 FPS performance,
/// zero-shader ambient shadows, DPI-snapped width/height morph, and Turkish fuzzy search.
/// </summary>
public partial class LauncherWindow : Window
{
    private const double HomeWidth = 624;
    private const double HomeHeight = 480;
    private const double SearchWidth = 768;
    private const double SearchHeight = 504;
    private const double AllAppsWidth = 624;
    private const double AllAppsHeight = 488;
    private const double ResultRowHeight = 48;

    private static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private static readonly SpringPreset FluidEnter = SpringPreset.SmoothPanelOpen;
    private static readonly SpringPreset FluidOpacity = SpringPreset.SmoothFadeIn;
    private static readonly SpringPreset FluidDismiss = SpringPreset.SmoothPanelRetreat;

    private sealed class ThemePalette
    {
        public required Brush ShellBg { get; init; }
        public required SolidColorBrush ShellBorder { get; init; }
        public required SolidColorBrush Divider { get; init; }
        public required SolidColorBrush PillBg { get; init; }
        public required SolidColorBrush HoverBg { get; init; }
        public required SolidColorBrush HoverStrongBg { get; init; }
        public required SolidColorBrush SelPillBg { get; init; }
        public required SolidColorBrush SelPillBorder { get; init; }
        public required SolidColorBrush DetailBg { get; init; }
        public required SolidColorBrush DetailBorder { get; init; }
        public required SolidColorBrush PrimaryFg { get; init; }
        public required SolidColorBrush SecondaryFg { get; init; }
        public required SolidColorBrush MutedFg { get; init; }
        public required SolidColorBrush TertiaryFg { get; init; }
        public required SolidColorBrush KeycapBg { get; init; }
        public required SolidColorBrush PopoverBg { get; init; }
        public required SolidColorBrush PopoverBorder { get; init; }
    }

    private static readonly ThemePalette DarkPalette = CreateDarkPalette();
    private static readonly ThemePalette LightPalette = CreateLightPalette();

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static ThemePalette CreateDarkPalette()
    {
        var bg = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops = new GradientStopCollection
            {
                new(Color.FromArgb(0xFC, 0x18, 0x19, 0x1D), 0.0),
                new(Color.FromArgb(0xFA, 0x1F, 0x20, 0x24), 0.55),
                new(Color.FromArgb(0xF6, 0x29, 0x2A, 0x30), 1.0),
            },
        };
        bg.Freeze();
        return new ThemePalette
        {
            ShellBg = bg,
            ShellBorder = Freeze(Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF)),
            Divider = Freeze(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
            PillBg = Freeze(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)),
            HoverBg = Freeze(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
            HoverStrongBg = Freeze(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
            SelPillBg = Freeze(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)),
            SelPillBorder = Freeze(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
            DetailBg = Freeze(Color.FromArgb(0x0E, 0xFF, 0xFF, 0xFF)),
            DetailBorder = Freeze(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
            PrimaryFg = Freeze(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF)),
            SecondaryFg = Freeze(Color.FromArgb(0xB6, 0xFF, 0xFF, 0xFF)),
            MutedFg = Freeze(Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF)),
            TertiaryFg = Freeze(Color.FromArgb(0x6C, 0xFF, 0xFF, 0xFF)),
            KeycapBg = Freeze(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)),
            PopoverBg = Freeze(Color.FromArgb(0xFA, 0x22, 0x23, 0x28)),
            PopoverBorder = Freeze(Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF)),
        };
    }

    private static ThemePalette CreateLightPalette()
    {
        var bg = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops = new GradientStopCollection
            {
                new(Color.FromArgb(0xFC, 0xF4, 0xF5, 0xF8), 0.0),
                new(Color.FromArgb(0xFA, 0xEC, 0xEE, 0xF2), 0.55),
                new(Color.FromArgb(0xF7, 0xE3, 0xE6, 0xEC), 1.0),
            },
        };
        bg.Freeze();
        return new ThemePalette
        {
            ShellBg = bg,
            ShellBorder = Freeze(Color.FromArgb(0x22, 0x00, 0x00, 0x00)),
            Divider = Freeze(Color.FromArgb(0x16, 0x00, 0x00, 0x00)),
            PillBg = Freeze(Color.FromArgb(0x14, 0x00, 0x00, 0x00)),
            HoverBg = Freeze(Color.FromArgb(0x12, 0x00, 0x00, 0x00)),
            HoverStrongBg = Freeze(Color.FromArgb(0x1A, 0x00, 0x00, 0x00)),
            SelPillBg = Freeze(Color.FromArgb(0x16, 0x00, 0x00, 0x00)),
            SelPillBorder = Freeze(Color.FromArgb(0x1C, 0x00, 0x00, 0x00)),
            DetailBg = Freeze(Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF)),
            DetailBorder = Freeze(Color.FromArgb(0x1A, 0x00, 0x00, 0x00)),
            PrimaryFg = Freeze(Color.FromArgb(0xEE, 0x16, 0x18, 0x1C)),
            SecondaryFg = Freeze(Color.FromArgb(0xAC, 0x1E, 0x22, 0x2A)),
            MutedFg = Freeze(Color.FromArgb(0x80, 0x2A, 0x2E, 0x38)),
            TertiaryFg = Freeze(Color.FromArgb(0x64, 0x38, 0x3C, 0x48)),
            KeycapBg = Freeze(Color.FromArgb(0x14, 0x00, 0x00, 0x00)),
            PopoverBg = Freeze(Color.FromArgb(0xFA, 0xF4, 0xF6, 0xFA)),
            PopoverBorder = Freeze(Color.FromArgb(0x24, 0x00, 0x00, 0x00)),
        };
    }

    private enum LauncherMode
    {
        Home,
        AllApps,
        Search,
    }

    private sealed class ResultRowVisual
    {
        public UIElement? EnterBadge { get; init; }
    }

    private readonly ShellController _controller;
    private readonly List<LauncherEntry> _results = new();
    private readonly List<ResultRowVisual> _resultVisuals = new();

    private IntPtr _hwnd;
    private MonitorInfo? _activeMonitor;
    private LauncherMode _mode = LauncherMode.Home;
    private bool _isOpen;
    private bool _isClosing;
    private bool _openingGuard;
    private bool _openedFromStartMenu;
    private bool _hasRenderedOnce;
    private int _openSeq;
    private readonly DispatcherTimer _deferredDeactivateTimer;
    private DateTime _openedUtc = DateTime.MinValue;
    private DateTime _closedByDeactivateUtc = DateTime.MinValue;

    internal bool IsOpenOrVisible => _isOpen && !_isClosing && IsVisible;
    private bool _isDark = true;
    private Color _accentColor = Color.FromRgb(96, 205, 255);
    private int _selectedIndex;
    private bool _suppressSearchEvent;
    private int _searchGen;
    private int _fileSearchGen;
    private CancellationTokenSource? _fileSearchCts;
    private int _homeBuiltGen = -1;
    private bool _homeBuiltDark;
    private string _homeBuiltLang = string.Empty;
    private string _homePinnedSig = string.Empty;
    private bool _chromeDark;
    private string _chromeLang = string.Empty;
    private string? _displayedDetailId;
    private string? _displayedDetailTarget;
    private string? _displayedDetailSubtitle;

    private ThemePalette Palette => _isDark ? DarkPalette : LightPalette;

    internal LauncherWindow(ShellController controller)
    {
        _controller = controller;
        InitializeComponent();

        _deferredDeactivateTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(180),
        };
        _deferredDeactivateTimer.Tick += (_, _) =>
        {
            _deferredDeactivateTimer.Stop();
            if (_isOpen && !_isClosing && !IsActive)
            {
                CloseAnimated(fromDeactivate: true);
            }
        };

        // Wire static hover handlers once (never inside ApplyThemeAndLabels!)
        AllAppsBtn.MouseEnter += (_, _) => AllAppsPill.Background = Palette.HoverBg;
        AllAppsBtn.MouseLeave += (_, _) => AllAppsPill.Background = Brushes.Transparent;
        UserProfileBtn.MouseEnter += (_, _) => UserProfilePill.Background = Palette.HoverBg;
        UserProfileBtn.MouseLeave += (_, _) => UserProfilePill.Background = Brushes.Transparent;
        UserProfileBtn.Click += (_, _) =>
        {
            bool nextVis = ProfilePopoverBackdrop.Visibility != Visibility.Visible;
            ProfilePopoverBackdrop.Visibility = nextVis ? Visibility.Visible : Visibility.Collapsed;
        };

        _controller.LauncherIndex.IndexUpdated += OnIndexUpdated;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = Win32Native.GetWindowLongPtr(_hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
            Win32Native.SetWindowLongPtr(_hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(ex | Win32Native.WS_EX_TOOLWINDOW));
        };

        Closed += (_, _) =>
        {
            _deferredDeactivateTimer.Stop();
            _controller.LauncherIndex.IndexUpdated -= OnIndexUpdated;
            SpringMotion.CancelByOwner(this);
        };
    }

    private void OnIndexUpdated()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_isOpen && _mode == LauncherMode.Home)
            {
                EnsureHomePopulated();
            }
        });
    }

    public void Toggle(bool fromBarClick = false)
    {
        _deferredDeactivateTimer.Stop();
        if (_isOpen && !_isClosing)
        {
            CloseAnimated();
            return;
        }

        if (_isClosing)
        {
            return;
        }

        if (fromBarClick && (DateTime.UtcNow - _closedByDeactivateUtc).TotalMilliseconds < 350)
        {
            _closedByDeactivateUtc = DateTime.MinValue;
            return;
        }

        OpenFresh();
    }

    public void ForceHideImmediate()
    {
        _deferredDeactivateTimer.Stop();
        CancelPendingFileSearch();
        _openSeq++;
        _isOpen = false;
        _isClosing = false;
        _openingGuard = false;
        _openedFromStartMenu = false;
        _closedByDeactivateUtc = DateTime.MinValue;
        CloseProfilePopover();
        SpringMotion.CancelByOwner(this);
        if (IsVisible) Hide();
    }

    internal void OpenFromStartMenuHandoff(string initialQuery)
    {
        _deferredDeactivateTimer.Stop();
        _controller.LauncherIndex.EnsureFreshAsync(_controller.PinnedStore);
        SpringMotion.CancelByOwner(this);

        _isOpen = true;
        _isClosing = false;
        _openingGuard = true;
        _openedFromStartMenu = true;
        int openSeq = ++_openSeq;
        _openedUtc = DateTime.UtcNow;
        _closedByDeactivateUtc = DateTime.MinValue;
        _mode = LauncherMode.Search;
        _selectedIndex = 0;
        _displayedDetailId = null;
        _displayedDetailTarget = null;
        _displayedDetailSubtitle = null;
        CloseProfilePopover();

        double sx = 1.0, sy = 1.0;
        try
        {
            _isDark = ResolveDarkTheme();
            _accentColor = ResolveAccentColor(_isDark);
            ApplyThemeAndLabels();
            EnsureStaticChromeFresh();

            HomeLayer.Visibility = Visibility.Collapsed;
            HomeLayer.Opacity = 0;
            AllAppsLayer.Visibility = Visibility.Collapsed;
            AllAppsLayer.Opacity = 0;
            SearchLayer.Visibility = Visibility.Visible;
            SearchLayer.Opacity = 1.0;
            SearchLayerTranslate.Y = 0;
            DetailTranslate.X = 0;

            _suppressSearchEvent = true;
            SearchBox.Text = initialQuery;
            _suppressSearchEvent = false;
            SearchPlaceholder.Visibility = Visibility.Collapsed;

            RebuildSearchResults(initialQuery);

            var mon = _controller.Monitors.ResolvePopupMonitor(_controller.PinnedStore.Settings.PopupsFollowCursorMonitor);
            _activeMonitor = mon;
            sx = mon.DpiScaleX > 0 ? mon.DpiScaleX : 1.0;
            sy = mon.DpiScaleY > 0 ? mon.DpiScaleY : 1.0;
            Left = Math.Round((mon.DipLeft + (mon.DipWidth - Width) / 2.0) * sx) / sx;
            Top = Math.Round((mon.DipTop + Math.Max(28, (mon.DipHeight - Height) / 2.0 - 18)) * sy) / sy;

            LauncherFrame.RenderTransformOrigin = new Point(0.5, 0.14);
            LauncherFrame.Width = SearchWidth;
            LauncherFrame.Height = SearchHeight;
            LauncherFrame.Opacity = 0;
            double startY = _controller.PinnedStore.Settings.InvertedLayout ? -16.0 : 16.0;
            FrameTranslate.Y = startY;
            FrameScale.ScaleX = 0.96;
            FrameScale.ScaleY = 0.96;
            SearchLayer.Opacity = 0.0;

            if (!IsVisible) Show();
            EnsureForeground();

            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (_isOpen)
                {
                    SearchBox.Focus();
                    SearchBox.CaretIndex = SearchBox.Text.Length;
                }
            }));
        }
        finally
        {
            _openingGuard = false;
        }

        double enterY = _controller.PinnedStore.Settings.InvertedLayout ? -16.0 : 16.0;

        void StartEntranceSprings()
        {
            SpringMotion.AnimateFrom(this, "open-op", 0.0, 1.0, FluidOpacity, v =>
            {
                LauncherFrame.Opacity = Math.Clamp(v, 0.0, 1.0);
            });
            SpringMotion.AnimateFrom(this, "open-y", enterY, 0.0, FluidEnter, v => FrameTranslate.Y = v);
            SpringMotion.AnimateFrom(this, "open-sc", 0.96, 1.0, FluidEnter with { Precision = 0.0015 }, v =>
            {
                FrameScale.ScaleX = v;
                FrameScale.ScaleY = v;
            });
            SpringMotion.AnimateFrom(this, "layer-op", 0.0, 1.0, FluidOpacity, v =>
            {
                SearchLayer.Opacity = Math.Clamp(v, 0.0, 1.0);
            }, delaySeconds: 0.03);
        }

        if (!_hasRenderedOnce)
        {
            UpdateLayout();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!_isOpen || _isClosing || _openSeq != openSeq) return;
                _hasRenderedOnce = true;
                StartEntranceSprings();
            }));
        }
        else
        {
            StartEntranceSprings();
        }
    }

    internal void OpenFromStartMenuSwitch()
    {
        _deferredDeactivateTimer.Stop();
        _controller.LauncherIndex.EnsureFreshAsync(_controller.PinnedStore);
        SpringMotion.CancelByOwner(this);

        _isOpen = true;
        _isClosing = false;
        _openingGuard = true;
        _openedFromStartMenu = false;
        int openSeq = ++_openSeq;
        _openedUtc = DateTime.UtcNow;
        _closedByDeactivateUtc = DateTime.MinValue;
        _mode = LauncherMode.Home;
        _selectedIndex = 0;
        _displayedDetailId = null;
        _displayedDetailTarget = null;
        _displayedDetailSubtitle = null;
        CloseProfilePopover();

        double sx = 1.0, sy = 1.0;
        try
        {
            _isDark = ResolveDarkTheme();
            _accentColor = ResolveAccentColor(_isDark);
            ApplyThemeAndLabels();
            EnsureStaticChromeFresh();
            EnsureHomePopulated();

            _suppressSearchEvent = true;
            SearchBox.Text = string.Empty;
            _suppressSearchEvent = false;
            SearchPlaceholder.Visibility = Visibility.Visible;

            HomeLayer.Visibility = Visibility.Visible;
            HomeLayer.Opacity = 1.0;
            HomeTranslate.X = 0;
            HomeTranslate.Y = 0;
            AllAppsLayer.Visibility = Visibility.Collapsed;
            AllAppsLayer.Opacity = 0;
            SearchLayer.Visibility = Visibility.Collapsed;
            SearchLayer.Opacity = 0;

            var mon = _controller.Monitors.ResolvePopupMonitor(_controller.PinnedStore.Settings.PopupsFollowCursorMonitor);
            _activeMonitor = mon;
            sx = mon.DpiScaleX > 0 ? mon.DpiScaleX : 1.0;
            sy = mon.DpiScaleY > 0 ? mon.DpiScaleY : 1.0;
            Left = Math.Round((mon.DipLeft + (mon.DipWidth - Width) / 2.0) * sx) / sx;
            Top = Math.Round((mon.DipTop + Math.Max(28, (mon.DipHeight - Height) / 2.0 - 18)) * sy) / sy;

            LauncherFrame.RenderTransformOrigin = new Point(0.5, 0.14);
            LauncherFrame.Width = HomeWidth;
            LauncherFrame.Height = HomeHeight;
            LauncherFrame.Opacity = 0;
            double startY = _controller.PinnedStore.Settings.InvertedLayout ? -16.0 : 16.0;
            FrameTranslate.Y = startY;
            FrameScale.ScaleX = 0.96;
            FrameScale.ScaleY = 0.96;
            HomeLayer.Opacity = 0.0;

            if (!IsVisible) Show();
            EnsureForeground();

            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (_isOpen) SearchBox.Focus();
            }));
        }
        finally
        {
            _openingGuard = false;
        }

        double enterY = _controller.PinnedStore.Settings.InvertedLayout ? -16.0 : 16.0;

        void StartEntranceSprings()
        {
            SpringMotion.AnimateFrom(this, "open-op", 0.0, 1.0, FluidOpacity, v =>
            {
                LauncherFrame.Opacity = Math.Clamp(v, 0.0, 1.0);
            });
            SpringMotion.AnimateFrom(this, "open-y", enterY, 0.0, FluidEnter, v => FrameTranslate.Y = v);
            SpringMotion.AnimateFrom(this, "open-sc", 0.96, 1.0, FluidEnter with { Precision = 0.0015 }, v =>
            {
                FrameScale.ScaleX = v;
                FrameScale.ScaleY = v;
            });
            SpringMotion.AnimateFrom(this, "layer-op", 0.0, 1.0, FluidOpacity, v =>
            {
                HomeLayer.Opacity = Math.Clamp(v, 0.0, 1.0);
            }, delaySeconds: 0.03);
        }

        if (!_hasRenderedOnce)
        {
            UpdateLayout();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!_isOpen || _isClosing || _openSeq != openSeq) return;
                _hasRenderedOnce = true;
                StartEntranceSprings();
            }));
        }
        else
        {
            StartEntranceSprings();
        }
    }

    private void OpenFresh()
    {
        _deferredDeactivateTimer.Stop();
        _controller.LauncherIndex.EnsureFreshAsync(_controller.PinnedStore);
        SpringMotion.CancelByOwner(this);

        _isOpen = true;
        _isClosing = false;
        _openingGuard = true;
        _openedFromStartMenu = false;
        int openSeq = ++_openSeq;
        _openedUtc = DateTime.UtcNow;
        _closedByDeactivateUtc = DateTime.MinValue;
        _mode = LauncherMode.Home;
        _selectedIndex = 0;
        _displayedDetailId = null;
        _displayedDetailTarget = null;
        _displayedDetailSubtitle = null;
        CloseProfilePopover();

        try
        {
            _isDark = ResolveDarkTheme();
            _accentColor = ResolveAccentColor(_isDark);
            ApplyThemeAndLabels();
            EnsureStaticChromeFresh();
            EnsureHomePopulated();

            _suppressSearchEvent = true;
            SearchBox.Text = string.Empty;
            _suppressSearchEvent = false;
            SearchPlaceholder.Visibility = Visibility.Visible;

            LauncherFrame.Width = HomeWidth;
            LauncherFrame.Height = HomeHeight;
            HomeLayer.Visibility = Visibility.Visible;
            HomeLayer.Opacity = 1.0;
            HomeTranslate.X = 0;
            HomeTranslate.Y = 0;
            AllAppsLayer.Visibility = Visibility.Collapsed;
            AllAppsLayer.Opacity = 0;
            SearchLayer.Visibility = Visibility.Collapsed;
            SearchLayer.Opacity = 0;

            var mon = _controller.Monitors.ResolvePopupMonitor(_controller.PinnedStore.Settings.PopupsFollowCursorMonitor);
            _activeMonitor = mon;
            double sx = mon.DpiScaleX > 0 ? mon.DpiScaleX : 1.0;
            double sy = mon.DpiScaleY > 0 ? mon.DpiScaleY : 1.0;
            Left = Math.Round((mon.DipLeft + (mon.DipWidth - Width) / 2.0) * sx) / sx;
            Top = Math.Round((mon.DipTop + Math.Max(28, (mon.DipHeight - Height) / 2.0 - 18)) * sy) / sy;

            LauncherFrame.RenderTransformOrigin = new Point(0.5, 0.14);
            LauncherFrame.Opacity = 0;
            FrameTranslate.Y = 18;
            FrameScale.ScaleX = 0.935;
            FrameScale.ScaleY = 0.935;
            HomeTranslate.Y = 0;
            HomeLayer.Opacity = 0.0;

            if (!IsVisible) Show();
            EnsureForeground();

            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (_isOpen) SearchBox.Focus();
            }));
        }
        finally
        {
            _openingGuard = false;
        }

        void StartEntranceSprings()
        {
            SpringMotion.AnimateFrom(this, "open-op", 0.0, 1.0, FluidOpacity, v =>
            {
                LauncherFrame.Opacity = Math.Clamp(v, 0.0, 1.0);
            });
            SpringMotion.AnimateFrom(this, "open-y", 18.0, 0.0, FluidEnter, v => FrameTranslate.Y = v);
            SpringMotion.AnimateFrom(this, "open-sc", 0.935, 1.0, FluidEnter with { Precision = 0.0015 }, v =>
            {
                FrameScale.ScaleX = v;
                FrameScale.ScaleY = v;
            });
            SpringMotion.AnimateFrom(this, "layer-op", 0.0, 1.0, FluidOpacity, v =>
            {
                HomeLayer.Opacity = Math.Clamp(v, 0.0, 1.0);
            }, delaySeconds: 0.03);
        }

        if (!_hasRenderedOnce)
        {
            UpdateLayout();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!_isOpen || _isClosing || _openSeq != openSeq) return;
                _hasRenderedOnce = true;
                StartEntranceSprings();
            }));
        }
        else
        {
            StartEntranceSprings();
        }
    }

    internal void DismissForStartMenuHandoff()
    {
        _deferredDeactivateTimer.Stop();
        _openSeq++;
        if (!IsVisible) return;
        _isOpen = false;
        _isClosing = true;
        _activeMonitor = null;
        _openedFromStartMenu = false;
        _closedByDeactivateUtc = DateTime.MinValue;
        CloseProfilePopover();
        SpringMotion.CancelByOwner(this);

        double startOp = LauncherFrame.Opacity;
        double startY = FrameTranslate.Y;
        double endY = _controller.PinnedStore.Settings.InvertedLayout ? -10.0 : 10.0;

        SpringMotion.AnimateFrom(this, "close-op", startOp, 0.0, SpringPreset.QuickExit with { Precision = 0.015 }, v =>
        {
            LauncherFrame.Opacity = Math.Clamp(v, 0.0, 1.0);
        }, () =>
        {
            _isClosing = false;
            Hide();
        });
        SpringMotion.AnimateFrom(this, "close-y", startY, endY, SpringPreset.QuickExit, v => FrameTranslate.Y = v);
    }

    private void CloseAnimated(bool fromDeactivate = false)
    {
        _deferredDeactivateTimer.Stop();
        CancelPendingFileSearch();
        _openSeq++;
        if (!_isOpen || _isClosing) return;
        _isOpen = false;
        _isClosing = true;
        _activeMonitor = null;
        _openedFromStartMenu = false;
        _closedByDeactivateUtc = fromDeactivate ? DateTime.UtcNow : DateTime.MinValue;
        CloseProfilePopover();
        SpringMotion.Cancel(this, "layer-op");
        SpringMotion.Cancel(this, "frame-w");
        SpringMotion.Cancel(this, "frame-h");

        double startOp = LauncherFrame.Opacity;
        double startY = FrameTranslate.Y;
        double startSc = FrameScale.ScaleX;

        SpringMotion.Animate(this, "open-op", startOp, 0.0, SpringPreset.SmoothFadeOut, v =>
        {
            LauncherFrame.Opacity = Math.Clamp(v, 0.0, 1.0);
        }, () =>
        {
            _isClosing = false;
            if (fromDeactivate) _closedByDeactivateUtc = DateTime.UtcNow;
            Hide();
            AllAppsPanel.Children.Clear();
            ResultsPanel.Children.Clear();
            _displayedDetailId = null;
            _displayedDetailTarget = null;
            _displayedDetailSubtitle = null;
            _controller.ScheduleIdleMemoryTrim();
        });
        SpringMotion.Animate(this, "open-y", startY, 12.0, FluidDismiss, v => FrameTranslate.Y = v);
        SpringMotion.Animate(this, "open-sc", startSc, 0.96, FluidDismiss with { Precision = 0.002 }, v =>
        {
            FrameScale.ScaleX = v;
            FrameScale.ScaleY = v;
        });
    }

    private void LauncherFrame_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = Math.Max(0, ShellBorder.ActualWidth - 2);
        double h = Math.Max(0, ShellBorder.ActualHeight - 2);
        if (w <= 0 || h <= 0) return;
        var clip = new RectangleGeometry(new Rect(0, 0, w, h), 21, 21);
        clip.Freeze();
        ShellInner.Clip = clip;
    }

    private void EnsureForeground()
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
        if (_hwnd != IntPtr.Zero && !Win32Native.SetForegroundWindow(_hwnd))
        {
            IntPtr fg = Win32Native.GetForegroundWindow();
            uint curTid = Win32Native.GetCurrentThreadId();
            uint fgTid = fg != IntPtr.Zero ? Win32Native.GetWindowThreadProcessId(fg, out _) : 0;
            bool attached = false;
            try
            {
                if (fgTid != 0 && fgTid != curTid) attached = Win32Native.AttachThreadInput(curTid, fgTid, true);
                Win32Native.BringWindowToTop(_hwnd);
                Win32Native.SetForegroundWindow(_hwnd);
            }
            finally
            {
                if (attached) Win32Native.AttachThreadInput(curTid, fgTid, false);
            }
        }
    }

    public void RefreshTheme()
    {
        _isDark = ResolveDarkTheme();
        ApplyThemeAndLabels();
        if (IsVisible)
        {
            BuildSearchHints();
            string q = SearchBox.Text ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(q)) RebuildSearchResults(q);
            else PopulateAllApps();
        }
    }

    private void ApplyThemeAndLabels()
    {
        FlowDirection = Loc.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
        _displayedDetailId = null;
        _displayedDetailTarget = null;
        _displayedDetailSubtitle = null;

        var p = Palette;
        if (_controller.TryGetWallpaperAccent(_isDark, out var wpAcc))
        {
            _accentColor = wpAcc;
        }
        ShellBorder.Background = _controller.TryGetWallpaperShellGradient(_isDark, out var wpGrad)
            ? wpGrad
            : p.ShellBg;
        ShellBorder.BorderBrush = p.ShellBorder;
        Resources["LauncherScrollThumbBrush"] = Freeze(_isDark ? Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x38, 0x0F, 0x17, 0x2A));
        Resources["LauncherScrollThumbHoverBrush"] = Freeze(_isDark ? Color.FromArgb(0x68, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x66, 0x0F, 0x17, 0x2A));
        BackHomeGlyph.Foreground = p.PrimaryFg;
        SearchHeaderBorder.BorderBrush = p.Divider;
        HomeFooterBorder.BorderBrush = p.Divider;
        EscPill.Background = p.PillBg;
        BackHomePill.Background = p.PillBg;
        ResultSelectionPill.Background = p.SelPillBg;
        ResultSelectionPill.BorderBrush = p.SelPillBorder;
        DetailCard.Background = p.DetailBg;
        DetailCard.BorderBrush = p.DetailBorder;

        SearchIcon.Foreground = p.MutedFg;
        SearchPlaceholder.Foreground = p.TertiaryFg;
        SearchBox.Foreground = p.PrimaryFg;
        SearchBox.CaretBrush = p.PrimaryFg;
        EscText.Foreground = p.SecondaryFg;
        PinnedHeaderText.Foreground = p.MutedFg;
        RecentHeaderText.Foreground = p.MutedFg;
        AllAppsText.Foreground = p.SecondaryFg;
        AllAppsTitleText.Foreground = p.SecondaryFg;
        BackHomeText.Foreground = p.PrimaryFg;
        UserNameText.Foreground = p.PrimaryFg;
        DetailTitleText.Foreground = p.PrimaryFg;
        DetailSubtitleText.Foreground = p.MutedFg;

        UserAvatar.Background = Freeze(_accentColor);
        string user = Environment.UserName;
        UserNameText.Text = user;
        UserInitialText.Text = string.IsNullOrEmpty(user) ? "U" : user[..1].ToUpper(Loc.Culture);

        var avatarBmp = StartMenuWindow.TryGetCachedAccountPicture(out bool picLoaded);
        if (avatarBmp != null)
        {
            var imgBrush = new ImageBrush(avatarBmp) { Stretch = Stretch.UniformToFill };
            imgBrush.Freeze();
            UserAvatarImageEllipse.Fill = imgBrush;
            UserAvatarImageEllipse.Visibility = Visibility.Visible;
            UserAvatar.Visibility = Visibility.Collapsed;
        }
        else
        {
            UserAvatarImageEllipse.Visibility = Visibility.Collapsed;
            UserAvatar.Visibility = Visibility.Visible;
            if (!picLoaded)
            {
                _ = Task.Run(() =>
                {
                    var loaded = StartMenuWindow.LoadWindowsAccountPicture();
                    if (loaded == null) return;
                    Dispatcher.BeginInvoke(() =>
                    {
                        var imgBrush = new ImageBrush(loaded) { Stretch = Stretch.UniformToFill };
                        imgBrush.Freeze();
                        UserAvatarImageEllipse.Fill = imgBrush;
                        UserAvatarImageEllipse.Visibility = Visibility.Visible;
                        UserAvatar.Visibility = Visibility.Collapsed;
                    });
                });
            }
        }

        ProfilePopover.Background = p.PopoverBg;
        ProfilePopover.BorderBrush = p.PopoverBorder;
        ContextMenuPopover.Background = p.PopoverBg;
        ContextMenuPopover.BorderBrush = p.PopoverBorder;

        SearchPlaceholder.Text = Loc.T("launcher.searchPlaceholder");
        PinnedHeaderText.Text = Loc.T("launcher.pinned");
        AllAppsText.Text = Loc.T("launcher.allApps");
        AllAppsTitleText.Text = Loc.T("launcher.allApps");
        BackHomeText.Text = Loc.T("launcher.back");
        RecentHeaderText.Text = Loc.T("launcher.recent");
    }

    private void EnsureStaticChromeFresh()
    {
        string lang = Loc.CurrentCode ?? string.Empty;
        if (PowerButtonsPanel.Children.Count > 0 && _chromeDark == _isDark && string.Equals(_chromeLang, lang, StringComparison.Ordinal))
        {
            return;
        }
        _chromeDark = _isDark;
        _chromeLang = lang;
        BuildPowerButtons();
        BuildSearchHints();
        BuildProfilePopover();
    }

    private void BuildProfilePopover()
    {
        ProfilePopoverPanel.Children.Clear();
        AddProfilePopoverItem("\uE77B", Loc.T("start.accountSettings"), () => LaunchShellUri("ms-settings:yourinfo"));
        AddProfilePopoverItem("\uE72E", Loc.T("launcher.power.lock"), () => Win32Native.LockWorkStation());
        AddProfilePopoverItem("\uF3B1", Loc.T("start.signOut"), () => RunShellCommand("shutdown.exe", "/l"));
    }

    private void AddProfilePopoverItem(string glyph, string label, Action onClick)
    {
        var p = Palette;
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = IconFont,
            FontSize = 13.5,
            Foreground = p.SecondaryFg,
            Width = 22,
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = UiFont,
            FontSize = 12.5,
            Foreground = p.PrimaryFg,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var bd = new Border
        {
            Height = 34,
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 0, 12, 0),
            Background = Brushes.Transparent,
            Child = row,
        };
        var btn = new Button
        {
            Style = (Style)Resources["LauncherCleanBtn"],
            Content = bd,
        };
        btn.MouseEnter += (_, _) => bd.Background = p.HoverStrongBg;
        btn.MouseLeave += (_, _) => bd.Background = Brushes.Transparent;
        btn.Click += (_, _) =>
        {
            CloseProfilePopover();
            CloseAnimated();
            onClick();
        };
        ProfilePopoverPanel.Children.Add(btn);
    }

    private void CloseProfilePopover()
    {
        ProfilePopoverBackdrop.Visibility = Visibility.Collapsed;
        CloseContextMenu();
    }

    private void CloseContextMenu()
    {
        ContextMenuBackdrop.Visibility = Visibility.Collapsed;
    }

    private void ContextMenuBackdrop_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        CloseContextMenu();
    }

    private void AddContextMenuItem(string glyph, string label, Action onClick, bool closeLauncher = false)
    {
        var p = Palette;
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = IconFont,
            FontSize = 13.5,
            Foreground = p.SecondaryFg,
            Width = 22,
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = UiFont,
            FontSize = 12.5,
            Foreground = p.PrimaryFg,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var bd = new Border
        {
            Height = 34,
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 0, 12, 0),
            Background = Brushes.Transparent,
            Child = row,
        };
        var btn = new Button
        {
            Style = (Style)Resources["LauncherCleanBtn"],
            Content = bd,
        };
        btn.MouseEnter += (_, _) => bd.Background = p.HoverStrongBg;
        btn.MouseLeave += (_, _) => bd.Background = Brushes.Transparent;
        btn.Click += (_, _) =>
        {
            CloseContextMenu();
            if (closeLauncher) CloseAnimated();
            onClick();
        };
        ContextMenuPanel.Children.Add(btn);
    }

    private void ShowEntryContextMenu(LauncherEntry entry, System.Windows.Point posInFrame)
    {
        CloseProfilePopover();
        ContextMenuPanel.Children.Clear();

        if (entry.Kind == LauncherItemKind.App)
        {
            bool isPinned = _controller.LauncherIndex.IsPinnedToStart(
                entry,
                _controller.WindowTracker.CurrentApps,
                _controller.PinnedStore);

            AddContextMenuItem("\uE8A7", Loc.T("common.open"), () => ExecutePrimaryAction(entry));

            bool hasRealPath = !string.IsNullOrWhiteSpace(entry.TargetPath)
                && !entry.TargetPath.StartsWith("ms-", StringComparison.OrdinalIgnoreCase)
                && !entry.TargetPath.StartsWith("cmd:", StringComparison.OrdinalIgnoreCase);

            if (hasRealPath)
            {
                AddContextMenuItem("\uE7EF", Loc.T("launcher.action.runAdmin"), () => LaunchEntryProcess(entry, runAsAdmin: true));
            }

            AddContextMenuItem(
                isPinned ? "\uE77A" : "\uE718",
                Loc.T(isPinned ? "start.unpinFromStart" : "start.pinToStart"),
                () =>
                {
                    _controller.LauncherIndex.ToggleStartPin(
                        entry,
                        _controller.WindowTracker.CurrentApps,
                        _controller.PinnedStore);
                    _homePinnedSig = string.Empty;
                    EnsureHomePopulated();
                    if (string.Equals(_displayedDetailId, entry.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        _displayedDetailId = null;
                        PopulateDetailCard(entry, animate: false, _searchGen);
                    }
                });

            if (hasRealPath)
            {
                AddContextMenuItem("\uE8B7", Loc.T("launcher.action.openLocation"), () => AppActionHelper.RevealInExplorer(entry.TargetPath), closeLauncher: true);
            }

            AddContextMenuItem("\uE74D", Loc.T("launcher.action.uninstall"), () => AppActionHelper.TryUninstallApp(entry), closeLauncher: true);
        }
        else if (entry.Kind is LauncherItemKind.File or LauncherItemKind.Folder)
        {
            AddContextMenuItem("\uE8A7", Loc.T("common.open"), () => ExecutePrimaryAction(entry));
            AddContextMenuItem("\uE8B7", Loc.T("launcher.action.openLocation"), () => AppActionHelper.RevealInExplorer(entry.TargetPath), closeLauncher: true);
            AddContextMenuItem("\uE8C8", Loc.T("settings.about.copyPath"), () =>
            {
                try { Clipboard.SetText(entry.TargetPath); } catch { }
            }, closeLauncher: true);
        }
        else if (entry.Kind == LauncherItemKind.Calculator)
        {
            AddContextMenuItem("\uE8C8", Loc.T("launcher.action.copyResult"), () => CopyTextAndClose(entry.TargetPath));
        }
        else
        {
            AddContextMenuItem("\uE8A7", Loc.T("common.open"), () => ExecutePrimaryAction(entry));
        }

        ContextMenuBackdrop.Visibility = Visibility.Visible;
        ContextMenuPopover.Measure(new System.Windows.Size(320, 400));

        double menuW = Math.Max(210, ContextMenuPopover.DesiredSize.Width);
        double menuH = ContextMenuPopover.DesiredSize.Height;
        double frameW = LauncherFrame.ActualWidth > 0 ? LauncherFrame.ActualWidth : LauncherFrame.Width;
        double frameH = LauncherFrame.ActualHeight > 0 ? LauncherFrame.ActualHeight : LauncherFrame.Height;
        double x = Math.Clamp(posInFrame.X, 10, Math.Max(10, frameW - menuW - 10));
        double y = Math.Clamp(posInFrame.Y, 10, Math.Max(10, frameH - menuH - 12));
        Canvas.SetLeft(ContextMenuPopover, x);
        Canvas.SetTop(ContextMenuPopover, y);
    }

    private void ProfilePopoverBackdrop_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        CloseProfilePopover();
    }

    private void EnsureHomePopulated()
    {
        int gen = _controller.LauncherIndex.IndexGeneration;
        string lang = Loc.CurrentCode ?? string.Empty;
        string pinnedSig = string.Join('|', _controller.PinnedStore.PinnedApps.Select(p => p.Id));

        if (PinnedGrid.Children.Count > 0
            && _homeBuiltGen == gen
            && _homeBuiltDark == _isDark
            && string.Equals(_homeBuiltLang, lang, StringComparison.Ordinal)
            && string.Equals(_homePinnedSig, pinnedSig, StringComparison.Ordinal))
        {
            return;
        }

        _homeBuiltGen = gen;
        _homeBuiltDark = _isDark;
        _homeBuiltLang = lang;
        _homePinnedSig = pinnedSig;

        PinnedGrid.Children.Clear();
        var pinned = _controller.LauncherIndex.GetPinnedHomeApps(
            _controller.WindowTracker.CurrentApps,
            _controller.PinnedStore);

        foreach (var entry in pinned)
        {
            PinnedGrid.Children.Add(BuildPinnedTile(entry));
        }

        RecentGrid.Children.Clear();
        var recent = _controller.LauncherIndex.GetRecentItems();
        foreach (var entry in recent)
        {
            RecentGrid.Children.Add(BuildRecentTile(entry));
        }
    }

    private UIElement BuildPinnedTile(LauncherEntry entry)
    {
        var p = Palette;
        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var icon = BuildEntryIcon(entry, 34);
        if (icon != null)
        {
            stack.Children.Add(icon);
        }
        stack.Children.Add(new TextBlock
        {
            Text = entry.Name,
            FontFamily = UiFont,
            FontSize = 11.2,
            Foreground = p.PrimaryFg,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 82,
            Margin = new Thickness(0, icon != null ? 6 : 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        });

        var bd = new Border
        {
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(4, 8, 4, 6),
            Margin = new Thickness(2),
            Background = Brushes.Transparent,
            Child = stack,
        };
        var btn = new Button
        {
            Style = (Style)Resources["LauncherCleanBtn"],
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = bd,
            ToolTip = entry.Name,
        };
        btn.MouseEnter += (_, _) => bd.Background = p.HoverBg;
        btn.MouseLeave += (_, _) => bd.Background = Brushes.Transparent;
        btn.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowEntryContextMenu(entry, e.GetPosition(LauncherFrame));
        };
        btn.Click += (_, _) => ExecutePrimaryAction(entry);
        return btn;
    }

    private UIElement BuildRecentTile(LauncherEntry entry)
    {
        var p = Palette;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = BuildEntryIcon(entry, 26);
        if (icon != null)
        {
            icon.Margin = new Thickness(0, 0, 10, 0);
            Grid.SetColumn(icon, 0);
            grid.Children.Add(icon);
        }

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = entry.Name,
            FontFamily = UiFont,
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = p.PrimaryFg,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        text.Children.Add(new TextBlock
        {
            Text = entry.Subtitle,
            FontFamily = UiFont,
            FontSize = 10.5,
            Foreground = p.MutedFg,
            Margin = new Thickness(0, 1, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var bd = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 7, 9, 7),
            Margin = new Thickness(2),
            Background = Brushes.Transparent,
            Child = grid,
        };
        var btn = new Button
        {
            Style = (Style)Resources["LauncherCleanBtn"],
            Content = bd,
            ToolTip = entry.TargetPath,
        };
        btn.MouseEnter += (_, _) => bd.Background = p.HoverBg;
        btn.MouseLeave += (_, _) => bd.Background = Brushes.Transparent;
        btn.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowEntryContextMenu(entry, e.GetPosition(LauncherFrame));
        };
        btn.Click += (_, _) => ExecutePrimaryAction(entry);
        return btn;
    }

    private void BuildPowerButtons()
    {
        PowerButtonsPanel.Children.Clear();
        var p = Palette;

        void AddPower(string glyph, string tooltip, Action onClick)
        {
            var bd = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(3, 0, 0, 0),
                Background = Brushes.Transparent,
                Child = new TextBlock
                {
                    Text = glyph,
                    FontFamily = IconFont,
                    FontSize = 13,
                    Foreground = p.SecondaryFg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            var btn = new Button
            {
                Style = (Style)Resources["LauncherCleanBtn"],
                ToolTip = tooltip,
                Content = bd,
            };
            btn.MouseEnter += (_, _) => bd.Background = p.HoverStrongBg;
            btn.MouseLeave += (_, _) => bd.Background = Brushes.Transparent;
            btn.Click += (_, _) => { CloseAnimated(); onClick(); };
            PowerButtonsPanel.Children.Add(btn);
        }

        AddPower("\uE72E", Loc.T("launcher.power.lock"), () => Win32Native.LockWorkStation());
        AddPower("\uE708", Loc.T("launcher.power.sleep"), () => Win32Native.SetSuspendState(false, false, false));
        AddPower("\uE777", Loc.T("launcher.power.restart"), () => RunShellCommand("shutdown.exe", "/r /t 0"));
        AddPower("\uE7E8", Loc.T("launcher.power.shutdown"), () => RunShellCommand("shutdown.exe", "/s /t 0"));
    }

    private void BuildSearchHints()
    {
        SearchHintsPanel.Children.Clear();
        AddKeycap(SearchHintsPanel, "↑", 3);
        AddKeycap(SearchHintsPanel, "↓", 6);
        SearchHintsPanel.Children.Add(new TextBlock
        {
            Text = Loc.T("launcher.hintMove"),
            FontFamily = UiFont,
            FontSize = 11,
            Foreground = Palette.MutedFg,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 0),
        });
        AddKeycap(SearchHintsPanel, "↵", 6);
        SearchHintsPanel.Children.Add(new TextBlock
        {
            Text = Loc.T("launcher.hintChoose"),
            FontFamily = UiFont,
            FontSize = 11,
            Foreground = Palette.MutedFg,
            VerticalAlignment = VerticalAlignment.Center,
        });
    }

    private void AddKeycap(System.Windows.Controls.Panel host, string text, double rightMargin)
    {
        var p = Palette;
        host.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(0, 0, rightMargin, 0),
            Background = p.KeycapBg,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontFamily = UiFont,
                FontSize = 10.5,
                FontWeight = FontWeights.Medium,
                Foreground = p.SecondaryFg,
            },
        });
    }

    private void PopulateAllApps()
    {
        AllAppsPanel.Children.Clear();
        var p = Palette;

        foreach (var entry in _controller.LauncherIndex.GetAllApps())
        {
            var row = new Grid { Height = 40 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var icon = BuildEntryIcon(entry, 24);
            if (icon != null)
            {
                icon.Margin = new Thickness(0, 0, 12, 0);
                Grid.SetColumn(icon, 0);
                row.Children.Add(icon);
            }

            var name = new TextBlock
            {
                Text = entry.Name,
                FontFamily = UiFont,
                FontSize = 13,
                Foreground = p.PrimaryFg,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);

            var bd = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 0, 10, 0),
                Background = Brushes.Transparent,
                Child = row,
            };
            var btn = new Button
            {
                Style = (Style)Resources["LauncherCleanBtn"],
                Content = bd,
            };
            btn.MouseEnter += (_, _) => bd.Background = p.HoverBg;
            btn.MouseLeave += (_, _) => bd.Background = Brushes.Transparent;
            btn.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                ShowEntryContextMenu(entry, e.GetPosition(LauncherFrame));
            };
            btn.Click += (_, _) => ExecutePrimaryAction(entry);
            AllAppsPanel.Children.Add(btn);
        }
    }

    private void SwitchMode(LauncherMode next)
    {
        if (_mode == next) return;
        LauncherMode prev = _mode;
        _mode = next;
        CloseProfilePopover();
        SpringMotion.Cancel(this, "layer-op");

        var mon = _activeMonitor ?? _controller.Monitors.ResolvePopupMonitor(_controller.PinnedStore.Settings.PopupsFollowCursorMonitor);
        double sx = mon.DpiScaleX > 0 ? mon.DpiScaleX : 1.0;
        double sy = mon.DpiScaleY > 0 ? mon.DpiScaleY : 1.0;

        double targetW = next switch { LauncherMode.Search => SearchWidth, LauncherMode.AllApps => AllAppsWidth, _ => HomeWidth };
        double targetH = next switch { LauncherMode.Search => SearchHeight, LauncherMode.AllApps => AllAppsHeight, _ => HomeHeight };

        double stepX = 2.0 / sx;
        double stepY = 2.0 / sy;

        SpringMotion.Animate(this, "frame-w", LauncherFrame.Width, targetW, SpringPreset.SmoothFollow with { Precision = 0.12 }, v =>
        {
            double snapped = Math.Round(v / stepX) * stepX;
            if (Math.Abs(LauncherFrame.Width - snapped) > 0.001) LauncherFrame.Width = snapped;
        });
        SpringMotion.Animate(this, "frame-h", LauncherFrame.Height, targetH, SpringPreset.SmoothFollow with { Precision = 0.12 }, v =>
        {
            double snapped = Math.Round(v / stepY) * stepY;
            if (Math.Abs(LauncherFrame.Height - snapped) > 0.001) LauncherFrame.Height = snapped;
        });

        if (prev == LauncherMode.Home)
        {
            double dy = next == LauncherMode.Search ? -10 : 0;
            double dx = next == LauncherMode.AllApps ? -18 : 0;
            SpringMotion.Animate(this, "home-op", HomeLayer.Opacity, 0.0, SpringPreset.QuickExit with { Precision = 0.02 }, v =>
            {
                HomeLayer.Opacity = Math.Clamp(v, 0.0, 1.0);
            }, () => { if (_mode != LauncherMode.Home) HomeLayer.Visibility = Visibility.Collapsed; });
            SpringMotion.Animate(this, "home-tx", HomeTranslate.X, dx, SpringPreset.Snappy, v => HomeTranslate.X = v);
            SpringMotion.Animate(this, "home-ty", HomeTranslate.Y, dy, SpringPreset.Snappy, v => HomeTranslate.Y = v);
        }
        else if (prev == LauncherMode.AllApps)
        {
            SpringMotion.Animate(this, "all-op", AllAppsLayer.Opacity, 0.0, SpringPreset.QuickExit with { Precision = 0.02 }, v =>
            {
                AllAppsLayer.Opacity = Math.Clamp(v, 0.0, 1.0);
            }, () => { if (_mode != LauncherMode.AllApps) AllAppsLayer.Visibility = Visibility.Collapsed; });
            SpringMotion.Animate(this, "all-tx", AllAppsTranslate.X, 18.0, SpringPreset.Snappy, v => AllAppsTranslate.X = v);
        }
        else if (prev == LauncherMode.Search)
        {
            SpringMotion.Animate(this, "srch-op", SearchLayer.Opacity, 0.0, SpringPreset.QuickExit with { Precision = 0.02 }, v =>
            {
                SearchLayer.Opacity = Math.Clamp(v, 0.0, 1.0);
            }, () => { if (_mode != LauncherMode.Search) SearchLayer.Visibility = Visibility.Collapsed; });
            SpringMotion.Animate(this, "srch-ty", SearchLayerTranslate.Y, 10.0, SpringPreset.Snappy, v => SearchLayerTranslate.Y = v);
        }

        if (next == LauncherMode.Home)
        {
            HomeLayer.Visibility = Visibility.Visible;
            SpringMotion.AnimateFrom(this, "home-op", HomeLayer.Opacity, 1.0, SpringPreset.Snappy with { Precision = 0.01 }, v => HomeLayer.Opacity = Math.Clamp(v, 0.0, 1.0));
            SpringMotion.AnimateFrom(this, "home-tx", prev == LauncherMode.AllApps ? -18.0 : 0.0, 0.0, SpringPreset.Snappy, v => HomeTranslate.X = v);
            SpringMotion.AnimateFrom(this, "home-ty", prev == LauncherMode.Search ? -10.0 : 0.0, 0.0, SpringPreset.Snappy, v => HomeTranslate.Y = v);
        }
        else if (next == LauncherMode.AllApps)
        {
            PopulateAllApps();
            AllAppsLayer.Visibility = Visibility.Visible;
            SpringMotion.AnimateFrom(this, "all-op", 0.0, 1.0, SpringPreset.Snappy with { Precision = 0.01 }, v => AllAppsLayer.Opacity = Math.Clamp(v, 0.0, 1.0));
            SpringMotion.AnimateFrom(this, "all-tx", 22.0, 0.0, SpringPreset.Snappy, v => AllAppsTranslate.X = v);
        }
        else if (next == LauncherMode.Search)
        {
            SearchLayer.Visibility = Visibility.Visible;
            SpringMotion.Cancel(this, "detail-tx");
            DetailTranslate.X = 0;
            SpringMotion.AnimateFrom(this, "srch-op", 0.0, 1.0, SpringPreset.Snappy with { Precision = 0.01 }, v => SearchLayer.Opacity = Math.Clamp(v, 0.0, 1.0));
            SpringMotion.AnimateFrom(this, "srch-ty", 12.0, 0.0, SpringPreset.Snappy, v => SearchLayerTranslate.Y = v);
        }
    }

    private void CancelPendingFileSearch()
    {
        _fileSearchGen++;
        var cts = _fileSearchCts;
        _fileSearchCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
    }

    private void RebuildSearchResults(string query)
    {
        CancelPendingFileSearch();
        int gen = ++_searchGen;
        if (query.Trim().Length >= 3)
        {
            _ = _controller.Currency.EnsureFreshAsync(_controller.WidgetData.Data.CurrencyTarget);
        }
        var items = _controller.LauncherIndex.Search(query, 16, _controller.Currency.Current);
        _results.Clear();
        _results.AddRange(items);
        _resultVisuals.Clear();
        ResultsPanel.Children.Clear();

        _selectedIndex = 0;

        if (_results.Count == 0)
        {
            _displayedDetailId = null;
            _displayedDetailTarget = null;
            _displayedDetailSubtitle = null;
            ResultSelectionPill.Visibility = Visibility.Collapsed;
            return;
        }

        ResultSelectionPill.Visibility = Visibility.Visible;
        for (int i = 0; i < _results.Count; i++)
        {
            var entry = _results[i];
            int idx = i;
            var (el, visual) = BuildResultRow(entry, idx, gen);
            _resultVisuals.Add(visual);
            ResultsPanel.Children.Add(el);
        }

        ResultPillTranslate.Y = 0;
        ResultsScroll.ScrollToTop();
        UpdateResultSelectionVisuals(animate: false);
        PopulateDetailCard(_results[0], animate: true, gen);

        string trimmed = query.Trim();
        if (trimmed.Length >= 2)
        {
            var cts = new CancellationTokenSource();
            _fileSearchCts = cts;
            int fileGen = ++_fileSearchGen;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(90, cts.Token).ConfigureAwait(false);
                    var found = _controller.LauncherIndex.SearchLocalFiles(trimmed, 6, cts.Token);
                    if (cts.Token.IsCancellationRequested || found.Count == 0) return;
                    await Dispatcher.BeginInvoke(() =>
                    {
                        if (fileGen != _fileSearchGen || gen != _searchGen || !_isOpen || _isClosing || !IsVisible) return;
                        AppendLocalFileResults(found, gen);
                    });
                }
                catch (OperationCanceledException) { }
                catch { }
            });
        }
    }

    private void AppendLocalFileResults(List<LauncherEntry> found, int gen)
    {
        var existingPaths = new HashSet<string>(
            _results.Where(r => !string.IsNullOrEmpty(r.TargetPath)).Select(r => r.TargetPath),
            StringComparer.OrdinalIgnoreCase);

        int insertAt = _results.FindIndex(r => r.Id == "web:search");
        if (insertAt < 0) insertAt = _results.Count;

        bool insertedAny = false;
        foreach (var entry in found)
        {
            if (existingPaths.Contains(entry.TargetPath)) continue;
            existingPaths.Add(entry.TargetPath);
            int idx = insertAt;
            _results.Insert(idx, entry);
            var (el, visual) = BuildResultRow(entry, idx, gen);
            _resultVisuals.Insert(idx, visual);
            ResultsPanel.Children.Insert(idx, el);
            insertAt++;
            insertedAny = true;
            if (_results.Count >= 22) break;
        }

        if (insertedAny)
        {
            UpdateResultSelectionVisuals(animate: false);
        }
    }

    private (UIElement Element, ResultRowVisual Visual) BuildResultRow(LauncherEntry entry, int index, int gen)
    {
        var p = Palette;
        var grid = new Grid { Height = ResultRowHeight, Margin = new Thickness(10, 0, 10, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = BuildEntryIcon(entry, 24, gen);
        if (icon != null)
        {
            icon.Margin = new Thickness(0, 0, 11, 0);
            Grid.SetColumn(icon, 0);
            grid.Children.Add(icon);
        }

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = entry.Name,
            FontFamily = UiFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = p.PrimaryFg,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        text.Children.Add(new TextBlock
        {
            Text = entry.Subtitle,
            FontFamily = UiFont,
            FontSize = 10.8,
            Foreground = p.MutedFg,
            Margin = new Thickness(0, 1, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var enterBadge = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
            Visibility = index == _selectedIndex ? Visibility.Visible : Visibility.Collapsed,
        };
        enterBadge.Children.Add(new TextBlock
        {
            Text = entry.Kind == LauncherItemKind.Calculator ? Loc.T("common.copy") : Loc.T("common.open"),
            FontFamily = UiFont,
            FontSize = 11,
            Foreground = p.MutedFg,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        });
        AddKeycap(enterBadge, "↵", 0);
        Grid.SetColumn(enterBadge, 2);
        grid.Children.Add(enterBadge);

        var btn = new Button
        {
            Style = (Style)Resources["LauncherCleanBtn"],
            Height = ResultRowHeight,
            Background = Brushes.Transparent,
            Content = grid,
        };
        btn.MouseEnter += (_, _) =>
        {
            int curIdx = _results.IndexOf(entry);
            if (curIdx >= 0 && _selectedIndex != curIdx)
            {
                _selectedIndex = curIdx;
                UpdateResultSelectionVisuals(animate: true);
                PopulateDetailCard(entry, animate: true, _searchGen);
            }
        };
        btn.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            int curIdx = _results.IndexOf(entry);
            if (curIdx >= 0 && _selectedIndex != curIdx)
            {
                _selectedIndex = curIdx;
                UpdateResultSelectionVisuals(animate: true);
                PopulateDetailCard(entry, animate: true, _searchGen);
            }
            ShowEntryContextMenu(entry, e.GetPosition(LauncherFrame));
        };
        btn.Click += (_, _) => ExecutePrimaryAction(entry);

        return (btn, new ResultRowVisual { EnterBadge = enterBadge });
    }

    private void UpdateResultSelectionVisuals(bool animate)
    {
        double targetY = _selectedIndex * ResultRowHeight;
        if (animate)
        {
            SpringMotion.Animate(this, "res-pill-y", ResultPillTranslate.Y, targetY, SpringPreset.Snappy, v => ResultPillTranslate.Y = v);
        }
        else
        {
            SpringMotion.Cancel(this, "res-pill-y");
            ResultPillTranslate.Y = targetY;
        }

        for (int i = 0; i < _resultVisuals.Count; i++)
        {
            if (_resultVisuals[i].EnterBadge is { } badge)
            {
                badge.Visibility = i == _selectedIndex ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        double viewH = ResultsScroll.ActualHeight > 0 ? ResultsScroll.ActualHeight : 360;
        double top = targetY;
        double bottom = targetY + ResultRowHeight;
        double off = ResultsScroll.VerticalOffset;
        if (top < off) ResultsScroll.ScrollToVerticalOffset(top);
        else if (bottom > off + viewH) ResultsScroll.ScrollToVerticalOffset(bottom - viewH);
    }

    private void PopulateDetailCard(LauncherEntry entry, bool animate, int gen)
    {
        if (string.Equals(_displayedDetailId, entry.Id, StringComparison.OrdinalIgnoreCase)
            && string.Equals(_displayedDetailTarget, entry.TargetPath, StringComparison.Ordinal)
            && string.Equals(_displayedDetailSubtitle, entry.Subtitle, StringComparison.Ordinal))
        {
            return;
        }
        _displayedDetailId = entry.Id;
        _displayedDetailTarget = entry.TargetPath;
        _displayedDetailSubtitle = entry.Subtitle;

        DetailIconHost.Children.Clear();
        var detailIcon = BuildEntryIcon(entry, 52, gen);
        if (detailIcon != null)
        {
            DetailIconHost.Visibility = Visibility.Visible;
            DetailIconHost.Children.Add(detailIcon);
        }
        else
        {
            DetailIconHost.Visibility = Visibility.Collapsed;
        }
        DetailTitleText.Text = entry.Name;
        DetailSubtitleText.Text = entry.Subtitle;

        DetailActionsPanel.Children.Clear();
        bool hasFilePath = !string.IsNullOrWhiteSpace(entry.TargetPath)
            && !entry.TargetPath.StartsWith("ms-", StringComparison.OrdinalIgnoreCase)
            && !entry.TargetPath.StartsWith("cmd:", StringComparison.OrdinalIgnoreCase);

        switch (entry.Kind)
        {
            case LauncherItemKind.App:
                bool isPinned = _controller.LauncherIndex.IsPinnedToStart(
                    entry,
                    _controller.WindowTracker.CurrentApps,
                    _controller.PinnedStore);
                AddDetailAction("\uE8A7", Loc.T("common.open"), new[] { "↵" }, () => ExecutePrimaryAction(entry));
                AddDetailAction("\uE8A9", Loc.T("launcher.action.newWindow"), null, () => LaunchEntryProcess(entry, runAsAdmin: false));
                if (hasFilePath)
                {
                    AddDetailAction("\uE7EF", Loc.T("launcher.action.runAdmin"), new[] { "Ctrl", "Shift" }, () => LaunchEntryProcess(entry, runAsAdmin: true));
                }
                AddDetailAction(
                    isPinned ? "\uE77A" : "\uE718",
                    Loc.T(isPinned ? "start.unpinFromStart" : "start.pinToStart"),
                    null,
                    () =>
                    {
                        _controller.LauncherIndex.ToggleStartPin(
                            entry,
                            _controller.WindowTracker.CurrentApps,
                            _controller.PinnedStore);
                        _homePinnedSig = string.Empty;
                        EnsureHomePopulated();
                        _displayedDetailId = null;
                        PopulateDetailCard(entry, animate: false, _searchGen);
                    });
                if (hasFilePath)
                {
                    AddDetailAction("\uE8B7", Loc.T("launcher.action.openLocation"), null, () => { CloseAnimated(); AppActionHelper.RevealInExplorer(entry.TargetPath); });
                }
                AddDetailAction("\uE74D", Loc.T("launcher.action.uninstall"), null, () => { CloseAnimated(); AppActionHelper.TryUninstallApp(entry); });
                break;

            case LauncherItemKind.File:
            case LauncherItemKind.Folder:
                AddDetailAction("\uE8A7", Loc.T("common.open"), new[] { "↵" }, () => ExecutePrimaryAction(entry));
                AddDetailAction("\uE8B7", Loc.T("launcher.action.openLocation"), null, () => { CloseAnimated(); AppActionHelper.RevealInExplorer(entry.TargetPath); });
                AddDetailAction("\uE8C8", Loc.T("settings.about.copyPath"), null, () => CopyTextAndClose(entry.TargetPath));
                break;

            case LauncherItemKind.Calculator:
                AddDetailAction("\uE8C8", Loc.T("launcher.action.copyResult"), new[] { "↵" }, () => CopyTextAndClose(entry.TargetPath));
                break;

            case LauncherItemKind.Web:
                AddDetailAction("\uE774", Loc.T("launcher.action.searchBrowser"), new[] { "↵" }, () => ExecutePrimaryAction(entry));
                break;

            default:
                AddDetailAction("\uE8A7", Loc.T("common.open"), new[] { "↵" }, () => ExecutePrimaryAction(entry));
                break;
        }

        if (animate)
        {
            SpringMotion.AnimateFrom(this, "detail-op", 0.72, 1.0, SpringPreset.Snappy with { Precision = 0.01 }, v =>
            {
                DetailContent.Opacity = Math.Clamp(v, 0.0, 1.0);
            });
        }
        else
        {
            DetailContent.Opacity = 1.0;
        }
    }

    private void AddDetailAction(string glyph, string label, string[]? keycaps, Action onClick)
    {
        var p = Palette;
        var dock = new DockPanel();

        if (keycaps is { Length: > 0 })
        {
            var caps = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < keycaps.Length; i++)
            {
                AddKeycap(caps, keycaps[i], i < keycaps.Length - 1 ? 3 : 0);
            }
            DockPanel.SetDock(caps, Dock.Right);
            dock.Children.Add(caps);
        }

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = IconFont,
            FontSize = 13,
            Foreground = p.SecondaryFg,
            Width = 20,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        left.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = UiFont,
            FontSize = 12.2,
            Foreground = p.PrimaryFg,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        dock.Children.Add(left);

        var bd = new Border
        {
            Height = 36,
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(0, 1, 0, 1),
            Background = Brushes.Transparent,
            Child = dock,
        };
        var btn = new Button
        {
            Style = (Style)Resources["LauncherCleanBtn"],
            Content = bd,
        };
        btn.MouseEnter += (_, _) => bd.Background = p.HoverBg;
        btn.MouseLeave += (_, _) => bd.Background = Brushes.Transparent;
        btn.Click += (_, _) => onClick();
        DetailActionsPanel.Children.Add(btn);
    }

    private FrameworkElement? BuildEntryIcon(LauncherEntry entry, double size, int expectedSearchGen = -1)
    {
        var cached = _controller.LauncherIndex.TryGetCachedIcon(entry);
        if (cached != null)
        {
            var img = new Image
            {
                Source = cached,
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }

        if (_controller.LauncherIndex.IsKnownMissingIcon(entry))
        {
            return null;
        }

        // Only abstract non-app entries (Calculator math result, Web search, Commands, deep Settings) use glyphs.
        bool glyphOnly = entry.Kind is LauncherItemKind.Calculator or LauncherItemKind.Web or LauncherItemKind.Command
            || (entry.Kind == LauncherItemKind.Setting && string.IsNullOrEmpty(entry.AppsFolderId));

        if (glyphOnly)
        {
            var badgeBg = entry.Kind switch
            {
                LauncherItemKind.Calculator => Color.FromRgb(0xF5, 0x9E, 0x0B),
                LauncherItemKind.Web => Color.FromRgb(0x0E, 0xA5, 0xE9),
                LauncherItemKind.Setting => _accentColor,
                LauncherItemKind.Command => Color.FromRgb(0x63, 0x66, 0xF1),
                _ => Color.FromRgb(0x47, 0x55, 0x69),
            };

            return new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(Math.Round(size * 0.24)),
                Background = Freeze(Color.FromArgb(0x38, badgeBg.R, badgeBg.G, badgeBg.B)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = entry.FallbackGlyph ?? "\uE71D",
                    FontFamily = IconFont,
                    FontSize = Math.Round(size * 0.48),
                    Foreground = Freeze(badgeBg),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
        }

        // No grey placeholder: collapse cleanly until/unless the real OS icon resolves on the STA queue.
        var asyncImg = new Image
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        RenderOptions.SetBitmapScalingMode(asyncImg, BitmapScalingMode.HighQuality);

        _ = _controller.LauncherIndex.GetIconAsync(entry).ContinueWith(t =>
        {
            var bmp = t.Result;
            if (bmp == null) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (expectedSearchGen >= 0 && expectedSearchGen != _searchGen) return;
                asyncImg.Source = bmp;
                asyncImg.Visibility = Visibility.Visible;
            }, DispatcherPriority.Render);
        }, TaskScheduler.Default);

        return asyncImg;
    }

    private void ExecutePrimaryAction(LauncherEntry entry, bool runAsAdmin = false)
    {
        switch (entry.Kind)
        {
            case LauncherItemKind.Calculator:
                CopyTextAndClose(entry.TargetPath);
                break;

            case LauncherItemKind.Command:
                CloseAnimated();
                ExecuteCommand(entry.CommandKey);
                break;

            case LauncherItemKind.Web:
            case LauncherItemKind.Setting:
                CloseAnimated();
                LaunchShellUri(entry.TargetPath);
                break;

            default:
                LaunchEntryProcess(entry, runAsAdmin);
                break;
        }
    }

    private void ExecuteCommand(string? key)
    {
        switch (key)
        {
            case "settings":
                _controller.OpenSettingsWindow(0);
                break;
            case "widgets":
                _controller.OpenWidgetGallery();
                break;
            case "toggleTheme":
                string next = string.Equals(_controller.PinnedStore.Settings.Theme, "light", StringComparison.OrdinalIgnoreCase)
                    ? "dark"
                    : "light";
                _controller.SetThemeMode(next);
                break;
            case "lock":
                Win32Native.LockWorkStation();
                break;
            case "sleep":
                Win32Native.SetSuspendState(false, false, false);
                break;
        }
    }

    private void LaunchEntryProcess(LauncherEntry entry, bool runAsAdmin)
    {
        CloseAnimated();
        try
        {
            _controller.FocusHandoff.ExpectLaunch(entry.TargetPath, entry.Name, entry.AppsFolderId);

            if (runAsAdmin && !string.IsNullOrWhiteSpace(entry.TargetPath))
            {
                string resolved = LauncherIndexService.ResolveExecutablePath(entry.TargetPath);
                Process.Start(new ProcessStartInfo
                {
                    FileName = resolved,
                    Arguments = entry.Arguments ?? string.Empty,
                    UseShellExecute = true,
                    Verb = "runas",
                });
                return;
            }

            if (!string.IsNullOrEmpty(entry.AppsFolderId))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = $"shell:AppsFolder\\{entry.AppsFolderId}",
                    UseShellExecute = true,
                });
                return;
            }

            if (!string.IsNullOrWhiteSpace(entry.TargetPath))
            {
                string resolved = LauncherIndexService.ResolveExecutablePath(entry.TargetPath);
                Process.Start(new ProcessStartInfo
                {
                    FileName = resolved,
                    Arguments = entry.Arguments ?? string.Empty,
                    UseShellExecute = true,
                });
            }
        }
        catch { }
    }

    private void RevealInExplorer(string target)
    {
        CloseAnimated();
        try
        {
            string resolved = LauncherIndexService.ResolveExecutablePath(target);
            if (File.Exists(resolved) || Directory.Exists(resolved))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{resolved}\"",
                    UseShellExecute = true,
                });
            }
        }
        catch { }
    }

    private void CopyTextAndClose(string text)
    {
        try { Clipboard.SetText(text); } catch { }
        CloseAnimated();
    }

    private static void LaunchShellUri(string uri)
    {
        try { Process.Start(new ProcessStartInfo { FileName = uri, UseShellExecute = true }); } catch { }
    }

    private static void RunShellCommand(string file, string args)
    {
        try { Process.Start(new ProcessStartInfo { FileName = file, Arguments = args, UseShellExecute = true }); } catch { }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool empty = string.IsNullOrEmpty(SearchBox.Text);
        SearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (_suppressSearchEvent || !_isOpen) return;

        if (empty)
        {
            if (_openedFromStartMenu && _controller.PinnedStore.Settings.CustomStartMenuEnabled)
            {
                _controller.HandoffLauncherBackToStartMenu();
                return;
            }
            SwitchMode(LauncherMode.Home);
        }
        else
        {
            SwitchMode(LauncherMode.Search);
            RebuildSearchResults(SearchBox.Text);
        }
    }

    private void AllAppsBtn_Click(object sender, RoutedEventArgs e) => SwitchMode(LauncherMode.AllApps);
    private void BackHomeBtn_Click(object sender, RoutedEventArgs e) => SwitchMode(LauncherMode.Home);

    private void EscBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Text = string.Empty;
        }
        else if (_mode == LauncherMode.AllApps)
        {
            SwitchMode(LauncherMode.Home);
        }
        else
        {
            CloseAnimated();
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_isOpen) return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (ContextMenuBackdrop.Visibility == Visibility.Visible)
            {
                CloseContextMenu();
                return;
            }
            if (ProfilePopoverBackdrop.Visibility == Visibility.Visible)
            {
                CloseProfilePopover();
                return;
            }
            EscBtn_Click(sender, e);
            return;
        }

        if (_mode == LauncherMode.Search && _results.Count > 0)
        {
            if (e.Key == Key.Down)
            {
                e.Handled = true;
                _selectedIndex = (_selectedIndex + 1) % _results.Count;
                UpdateResultSelectionVisuals(animate: true);
                PopulateDetailCard(_results[_selectedIndex], animate: true, _searchGen);
                return;
            }
            if (e.Key == Key.Up)
            {
                e.Handled = true;
                _selectedIndex = (_selectedIndex - 1 + _results.Count) % _results.Count;
                UpdateResultSelectionVisuals(animate: true);
                PopulateDetailCard(_results[_selectedIndex], animate: true, _searchGen);
                return;
            }
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                bool admin = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift);
                ExecutePrimaryAction(_results[_selectedIndex], runAsAdmin: admin);
            }
        }
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (!_isOpen || _isClosing || _openingGuard) return;
        if ((DateTime.UtcNow - _openedUtc).TotalMilliseconds < 200) return;

        if (Win32Native.GetCursorPos(out var pt) && _controller.IsPointInsideShellBar(pt))
        {
            _deferredDeactivateTimer.Stop();
            _deferredDeactivateTimer.Start();
            return;
        }

        CloseAnimated(fromDeactivate: true);
    }

    private bool ResolveDarkTheme() => _controller.ResolveEffectiveDarkTheme();

    private static Color ResolveAccentColor(bool isDark) =>
        isDark ? Color.FromRgb(96, 205, 255) : Color.FromRgb(0, 103, 192);
}
