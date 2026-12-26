using System.Diagnostics;
using System.IO;
using System.Text.Json;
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
using Size = System.Windows.Size;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Windows;

/// <summary>
/// Pure native WPF Windows 11 Start Menu preserving the exact Windows 11 layout, muscle memory,
/// and workflows (6×3 Pinned with pagination dots, 2×3 Recommended + More, A–Z All Apps + Letter
/// Jump Grid, embedded search, real Windows account picture, inline Profile/Power/Context popovers)
/// styled in Sertach UI's neutral Liquid Glass theme.
/// </summary>
public partial class StartMenuWindow : Window
{
    private const double FrameWidthDip = 640;
    private const double FrameHeightDip = 688;
    private const double PhoneWidthDip = 264;
    private const double CompanionGapDip = 12;
    private const int PinnedPerPage = 18;
    private const double SearchRowHeight = 48;

    private static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private static readonly SpringPreset FluidEnter = SpringPreset.SmoothPanelOpen;
    private static readonly SpringPreset FluidOpacity = SpringPreset.SmoothFadeIn;
    private static readonly SpringPreset FluidCompanion = SpringPreset.SmoothPanelOpen;
    private static readonly SpringPreset FluidDismiss = SpringPreset.SmoothPanelRetreat;

    private static readonly object AccountPicLock = new();
    private static bool _accountPictureLoaded;
    private static BitmapImage? _accountPicture;
    private static readonly object PhoneCacheLock = new();
    private static PhoneCompanionSnapshot? _cachedPhoneSnapshot;

    private sealed class ThemePalette
    {
        public required Brush ShellBg { get; init; }
        public required SolidColorBrush ShellBorder { get; init; }
        public required SolidColorBrush FooterBg { get; init; }
        public required SolidColorBrush Divider { get; init; }
        public required SolidColorBrush SearchBg { get; init; }
        public required SolidColorBrush SearchFocusBg { get; init; }
        public required SolidColorBrush PillBg { get; init; }
        public required SolidColorBrush PillBorder { get; init; }
        public required SolidColorBrush HoverBg { get; init; }
        public required SolidColorBrush HoverStrongBg { get; init; }
        public required SolidColorBrush SelPillBg { get; init; }
        public required SolidColorBrush SelPillBorder { get; init; }
        public required SolidColorBrush PopoverBg { get; init; }
        public required SolidColorBrush PopoverBorder { get; init; }
        public required SolidColorBrush PrimaryFg { get; init; }
        public required SolidColorBrush SecondaryFg { get; init; }
        public required SolidColorBrush MutedFg { get; init; }
        public required SolidColorBrush DimFg { get; init; }
    }

    private static readonly ThemePalette DarkPalette = BuildDarkPalette();
    private static readonly ThemePalette LightPalette = BuildLightPalette();

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static LinearGradientBrush FreezeGrad(Color c0, Color c1, Color c2, Point p0, Point p1)
    {
        var g = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(c0, 0.00),
                new(c1, 0.55),
                new(c2, 1.00),
            },
            p0,
            p1);
        g.Freeze();
        return g;
    }

    private static ThemePalette BuildDarkPalette() => new()
    {
        ShellBg = FreezeGrad(
            Color.FromArgb(0xFC, 0x18, 0x19, 0x1D),
            Color.FromArgb(0xFA, 0x1F, 0x20, 0x24),
            Color.FromArgb(0xF6, 0x29, 0x2A, 0x30),
            new Point(0, 0),
            new Point(0, 1)),
        ShellBorder = Freeze(Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF)),
        FooterBg = Freeze(Color.FromArgb(0x26, 0x00, 0x00, 0x00)),
        Divider = Freeze(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
        SearchBg = Freeze(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
        SearchFocusBg = Freeze(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
        PillBg = Freeze(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
        PillBorder = Freeze(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)),
        HoverBg = Freeze(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
        HoverStrongBg = Freeze(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)),
        SelPillBg = Freeze(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
        SelPillBorder = Freeze(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
        PopoverBg = Freeze(Color.FromArgb(0xFA, 0x22, 0x23, 0x28)),
        PopoverBorder = Freeze(Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF)),
        PrimaryFg = Freeze(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF)),
        SecondaryFg = Freeze(Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF)),
        MutedFg = Freeze(Color.FromArgb(0x8E, 0xFF, 0xFF, 0xFF)),
        DimFg = Freeze(Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF)),
    };

    private static ThemePalette BuildLightPalette() => new()
    {
        ShellBg = FreezeGrad(
            Color.FromArgb(0xFC, 0xF4, 0xF5, 0xF8),
            Color.FromArgb(0xFA, 0xEC, 0xEE, 0xF2),
            Color.FromArgb(0xF7, 0xE3, 0xE6, 0xEC),
            new Point(0, 0),
            new Point(0, 1)),
        ShellBorder = Freeze(Color.FromArgb(0x22, 0x00, 0x00, 0x00)),
        FooterBg = Freeze(Color.FromArgb(0x0E, 0x00, 0x00, 0x00)),
        Divider = Freeze(Color.FromArgb(0x16, 0x00, 0x00, 0x00)),
        SearchBg = Freeze(Color.FromArgb(0x10, 0x00, 0x00, 0x00)),
        SearchFocusBg = Freeze(Color.FromArgb(0x18, 0x00, 0x00, 0x00)),
        PillBg = Freeze(Color.FromArgb(0x14, 0x00, 0x00, 0x00)),
        PillBorder = Freeze(Color.FromArgb(0x18, 0x00, 0x00, 0x00)),
        HoverBg = Freeze(Color.FromArgb(0x10, 0x00, 0x00, 0x00)),
        HoverStrongBg = Freeze(Color.FromArgb(0x1A, 0x00, 0x00, 0x00)),
        SelPillBg = Freeze(Color.FromArgb(0x14, 0x00, 0x00, 0x00)),
        SelPillBorder = Freeze(Color.FromArgb(0x1C, 0x00, 0x00, 0x00)),
        PopoverBg = Freeze(Color.FromArgb(0xFA, 0xF4, 0xF6, 0xFA)),
        PopoverBorder = Freeze(Color.FromArgb(0x24, 0x00, 0x00, 0x00)),
        PrimaryFg = Freeze(Color.FromArgb(0xEE, 0x16, 0x18, 0x1C)),
        SecondaryFg = Freeze(Color.FromArgb(0xB4, 0x1E, 0x22, 0x2A)),
        MutedFg = Freeze(Color.FromArgb(0x80, 0x2A, 0x2E, 0x38)),
        DimFg = Freeze(Color.FromArgb(0x42, 0x2A, 0x2E, 0x38)),
    };

    private enum StartMode
    {
        Home,
        AllApps,
        MoreRecent,
        Search,
    }

    private readonly ShellController _controller;
    private readonly List<LauncherEntry> _pinnedAll = new();
    private readonly List<Border> _pinnedTileBorders = new();
    private readonly List<LauncherEntry> _searchResults = new();
    private readonly Dictionary<string, FrameworkElement> _letterAnchors = new(StringComparer.OrdinalIgnoreCase);

    private int _dragFromGlobalIdx = -1;
    private int _dragTargetGlobalIdx = -1;
    private bool _dragActive;
    private bool _suppressNextPinnedClick;
    private Point _dragStartInGrid;
    private TranslateTransform? _dragTranslate;

    private sealed record PhoneStatusIcon(ImageSource? Icon, string Tooltip, double WidthDip);
    private sealed record PhoneFeatureItem(ImageSource? Icon, string Label, string Tooltip, string Url);
    private sealed record PhoneRecentPreview(string Heading, string Body, string TimeText, string CountText);
    private sealed record PhoneRecentItem(ImageSource? Icon, string Title, string Subtitle, string Tooltip, string Url, PhoneRecentPreview? Preview);
    private sealed record PhoneCompanionAction(string Title, string Url, string Category, string Glyph);

    private sealed class PhoneCompanionSnapshot
    {
        public DateTime MtimeUtc { get; init; }
        public bool IsDark { get; init; }
        public bool IsOnboarding { get; set; } = true;
        public string AndroidUrl { get; set; } = "ms-phone:fre?reason=StartMenuStub&devicetype=Android";
        public string IosUrl { get; set; } = "ms-phone:fre?reason=StartMenuStub&devicetype=iOS";
        public string DeviceName { get; set; } = string.Empty;
        public string MockupUrl { get; set; } = "ms-phone:";
        public string MockupTooltip { get; set; } = string.Empty;
        public string OpenAppUrl { get; set; } = "ms-phone:";
        public string BatteryText { get; set; } = string.Empty;
        public string BatteryTooltip { get; set; } = string.Empty;
        public string RecentHeading { get; set; } = string.Empty;
        public BitmapImage? HeroImage { get; set; }
        public List<ImageSource> MockupLayers { get; } = new();
        public List<PhoneStatusIcon> StatusIcons { get; } = new();
        public List<PhoneFeatureItem> Features { get; } = new();
        public List<PhoneRecentItem> RecentItems { get; } = new();
        public List<PhoneCompanionAction> PrimaryActions { get; } = new();
        public List<PhoneCompanionAction> SettingsActions { get; } = new();
    }

    private PhoneCompanionSnapshot? _appliedPhoneSnapshot;
    private int _phoneRefreshSeq;
    private bool _hasRenderedOnce;
    private int _openSeq;
    private bool _phoneIsOnboarding = true;
    private string _phoneAndroidUrl = "ms-phone:fre?reason=StartMenuStub&devicetype=Android";
    private string _phoneIosUrl = "ms-phone:fre?reason=StartMenuStub&devicetype=iOS";
    private string _phoneDeviceName = string.Empty;
    private string _phoneMockupUrl = "ms-phone:";
    private string _phoneMockupTooltip = string.Empty;
    private string _phoneOpenAppUrl = "ms-phone:";
    private string _phoneBatteryText = string.Empty;
    private string _phoneBatteryTooltip = string.Empty;
    private string _phoneRecentHeading = string.Empty;
    private BitmapImage? _phoneHeroImage;
    private readonly List<ImageSource> _phoneMockupLayers = new();
    private readonly List<PhoneStatusIcon> _phoneStatusIcons = new();
    private readonly List<PhoneFeatureItem> _phoneFeatures = new();
    private readonly List<PhoneRecentItem> _phoneRecentItems = new();
    private readonly List<PhoneCompanionAction> _phonePrimaryActions = new();
    private readonly List<PhoneCompanionAction> _phoneSettingsActions = new();

    private IntPtr _hwnd;
    private StartMode _mode = StartMode.Home;
    private bool _isOpen;
    private bool _isClosing;
    private bool _openingGuard;
    private bool _inverted;
    private bool _isDark = true;
    private bool _searchFocused;
    private bool _suppressSearchEvent;
    private bool _letterJumpOpen;
    private int _pinnedPage;
    private int _searchSelectedIndex;
    private int _searchGen;
    private Color _accentColor = Color.FromRgb(96, 205, 255);
    private readonly DispatcherTimer _deferredDeactivateTimer;
    private DateTime _openedUtc = DateTime.MinValue;
    private DateTime _closedByDeactivateUtc = DateTime.MinValue;

    internal bool IsOpenOrVisible => _isOpen && !_isClosing && IsVisible;

    private ThemePalette Palette => _isDark ? DarkPalette : LightPalette;

    internal StartMenuWindow(ShellController controller)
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

        WireHover(AllAppsBtn, AllAppsPill, strong: true);
        WireHover(MoreRecentBtn, MoreRecentPill, strong: true);
        WireHover(AllAppsBackBtn, AllAppsBackPill, strong: true);
        WireHover(MoreRecentBackBtn, MoreRecentBackPill, strong: true);
        WireHover(ClearSearchBtn, ClearSearchPill, strong: true);
        WireHover(ExplorerBtn, ExplorerPill);
        WireHover(SettingsBtn, SettingsPill);
        WireHover(PowerBtn, PowerPill);
        WireHover(UserProfileBtn, UserProfilePill);
        WireHover(PhoneOpenAppBtn, PhoneOpenAppPill);
        WireHover(PhoneSettingsBtn, PhoneSettingsPill);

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

    private void WireHover(Button btn, Border target, bool strong = false)
    {
        Brush? idle = null;
        btn.MouseEnter += (_, _) =>
        {
            idle ??= target.Background;
            target.Background = strong ? Palette.HoverStrongBg : Palette.HoverBg;
        };
        btn.MouseLeave += (_, _) =>
        {
            if (strong && (ReferenceEquals(target, AllAppsPill) || ReferenceEquals(target, MoreRecentPill)
                || ReferenceEquals(target, AllAppsBackPill) || ReferenceEquals(target, MoreRecentBackPill)))
            {
                target.Background = Palette.PillBg;
            }
            else
            {
                target.Background = Brushes.Transparent;
            }
        };
    }

    private void OnIndexUpdated()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isOpen) return;
            if (_mode == StartMode.Home) PopulateHome();
            else if (_mode == StartMode.AllApps) PopulateAllApps();
            else if (_mode == StartMode.MoreRecent) PopulateMoreRecent();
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
        _openSeq++;
        _phoneRefreshSeq++;
        _isOpen = false;
        _isClosing = false;
        _openingGuard = false;
        _closedByDeactivateUtc = DateTime.MinValue;
        ClosePopovers();
        SpringMotion.CancelByOwner(this);
        if (IsVisible) Hide();
    }

    private void OpenFresh() => OpenInternal(fromLauncherHandoff: false);

    internal void OpenFromLauncherHandoff() => OpenInternal(fromLauncherHandoff: true);

    private void OpenInternal(bool fromLauncherHandoff)
    {
        _deferredDeactivateTimer.Stop();
        _controller.LauncherIndex.EnsureFreshAsync(_controller.PinnedStore);
        SpringMotion.CancelByOwner(this);

        _isOpen = true;
        _isClosing = false;
        _openingGuard = true;
        int openSeq = ++_openSeq;
        _openedUtc = DateTime.UtcNow;
        _closedByDeactivateUtc = DateTime.MinValue;
        _mode = StartMode.Home;
        _pinnedPage = 0;
        _letterJumpOpen = false;
        _searchSelectedIndex = 0;
        ClosePopovers();

        double enterY;
        double startScale;
        try
        {
            _inverted = _controller.PinnedStore.Settings.InvertedLayout;
            _isDark = ResolveDarkTheme();
            _accentColor = ResolveAccentColor(_isDark);
            ApplyThemeAndLabels();
            PopulateHome();
            StartFrame.Height = FrameHeightDip;
            PhoneCompanionFrame.Height = FrameHeightDip;

            bool showPhone = _controller.PinnedStore.Settings.ShowPhoneCompanion;
            PhoneCompanionFrame.Visibility = showPhone ? Visibility.Visible : Visibility.Collapsed;
            if (showPhone)
            {
                PopulatePhoneCompanion();
            }

            _suppressSearchEvent = true;
            SearchBox.Text = string.Empty;
            _suppressSearchEvent = false;
            SearchPlaceholder.Visibility = Visibility.Visible;
            ClearSearchBtn.Visibility = Visibility.Collapsed;

            HomeLayer.Visibility = Visibility.Visible;
            HomeLayer.Opacity = fromLauncherHandoff ? 1.0 : 0.0;
            HomeTranslate.X = 0;
            HomeTranslate.Y = 0;
            AllAppsLayer.Visibility = Visibility.Collapsed;
            AllAppsLayer.Opacity = 0;
            MoreRecentLayer.Visibility = Visibility.Collapsed;
            MoreRecentLayer.Opacity = 0;
            SearchLayer.Visibility = Visibility.Collapsed;
            SearchLayer.Opacity = 0;
            LetterJumpOverlay.Visibility = Visibility.Collapsed;
            LetterJumpOverlay.Opacity = 0;

            PositionAnchoredToDock();

            enterY = fromLauncherHandoff
                ? (_inverted ? 16.0 : -16.0)
                : (_inverted ? -22.0 : 22.0);
            startScale = fromLauncherHandoff ? 0.965 : 0.935;

            StartFrame.RenderTransformOrigin = _inverted ? new Point(0.5, 0.0) : new Point(0.5, 1.0);
            StartFrame.Opacity = 0;
            FrameTranslate.Y = enterY;
            FrameScale.ScaleX = startScale;
            FrameScale.ScaleY = startScale;
            HomeTranslate.Y = 0;

            if (showPhone)
            {
                PhoneCompanionFrame.RenderTransformOrigin = _inverted ? new Point(0.0, 0.0) : new Point(0.0, 1.0);
                PhoneCompanionFrame.Opacity = 0;
                PhoneTranslate.X = -14.0;
                PhoneTranslate.Y = fromLauncherHandoff ? enterY : (_inverted ? -18.0 : 18.0);
                PhoneScale.ScaleX = 0.94;
                PhoneScale.ScaleY = 0.94;
            }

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
            SpringMotion.AnimateFrom(this, "start-op", 0.0, 1.0, FluidOpacity, v =>
            {
                StartFrame.Opacity = Math.Clamp(v, 0.0, 1.0);
            });
            SpringMotion.AnimateFrom(this, "start-y", enterY, 0.0, FluidEnter, v => FrameTranslate.Y = v);
            SpringMotion.AnimateFrom(this, "start-sc", startScale, 1.0, FluidEnter with { Precision = 0.0015 }, v =>
            {
                FrameScale.ScaleX = v;
                FrameScale.ScaleY = v;
            });

            if (!fromLauncherHandoff)
            {
                SpringMotion.AnimateFrom(this, "sh-op", 0.0, 1.0, FluidOpacity, v =>
                {
                    HomeLayer.Opacity = Math.Clamp(v, 0.0, 1.0);
                }, delaySeconds: 0.035);
            }

            if (_controller.PinnedStore.Settings.ShowPhoneCompanion)
            {
                double pEnterY = fromLauncherHandoff ? enterY : (_inverted ? -18.0 : 18.0);
                SpringMotion.AnimateFrom(this, "phone-op", 0.0, 1.0, FluidOpacity, v =>
                {
                    PhoneCompanionFrame.Opacity = Math.Clamp(v, 0.0, 1.0);
                }, delaySeconds: 0.045);
                SpringMotion.AnimateFrom(this, "phone-x", -14.0, 0.0, FluidCompanion, v => PhoneTranslate.X = v, delaySeconds: 0.045);
                SpringMotion.AnimateFrom(this, "phone-y", pEnterY, 0.0, FluidCompanion, v => PhoneTranslate.Y = v, delaySeconds: 0.045);
                SpringMotion.AnimateFrom(this, "phone-sc", 0.94, 1.0, FluidCompanion with { Precision = 0.0015 }, v =>
                {
                    PhoneScale.ScaleX = v;
                    PhoneScale.ScaleY = v;
                }, delaySeconds: 0.045);
            }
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

    internal void DismissForHandoff()
    {
        _deferredDeactivateTimer.Stop();
        _openSeq++;
        _phoneRefreshSeq++;
        if (!IsVisible) return;
        _isOpen = false;
        _isClosing = true;
        _closedByDeactivateUtc = DateTime.MinValue;
        ClosePopovers();
        SpringMotion.CancelByOwner(this);

        bool phoneVis = PhoneCompanionFrame.Visibility == Visibility.Visible;
        double startOp = StartFrame.Opacity;
        double startY = FrameTranslate.Y;
        double endY = _inverted ? 10.0 : -10.0;

        SpringMotion.AnimateFrom(this, "start-op", startOp, 0.0, SpringPreset.QuickExit with { Precision = 0.015 }, v =>
        {
            StartFrame.Opacity = Math.Clamp(v, 0.0, 1.0);
        }, () =>
        {
            _isClosing = false;
            Hide();
        });
        SpringMotion.AnimateFrom(this, "start-y", startY, endY, SpringPreset.QuickExit, v => FrameTranslate.Y = v);

        if (phoneVis)
        {
            double pStartOp = PhoneCompanionFrame.Opacity;
            SpringMotion.AnimateFrom(this, "phone-op", pStartOp, 0.0, SpringPreset.QuickExit with { Precision = 0.018 }, v =>
            {
                PhoneCompanionFrame.Opacity = Math.Clamp(v, 0.0, 1.0);
            });
        }
    }

    private void CloseAnimated(bool fromDeactivate = false)
    {
        _deferredDeactivateTimer.Stop();
        _openSeq++;
        _phoneRefreshSeq++;
        if (!_isOpen || _isClosing) return;
        _isOpen = false;
        _isClosing = true;
        _closedByDeactivateUtc = fromDeactivate ? DateTime.UtcNow : DateTime.MinValue;
        ClosePopovers();

        // Preserve live frame/phone velocities when interrupted mid-open; cancel only sub-layer tracks
        SpringMotion.Cancel(this, "sh-op");
        SpringMotion.Cancel(this, "sh-tx");
        SpringMotion.Cancel(this, "sa-op");
        SpringMotion.Cancel(this, "sa-tx");
        SpringMotion.Cancel(this, "sm-op");
        SpringMotion.Cancel(this, "sm-tx");
        SpringMotion.Cancel(this, "ss-op");
        SpringMotion.Cancel(this, "ss-ty");

        bool phoneVis = PhoneCompanionFrame.Visibility == Visibility.Visible;
        double startOp = StartFrame.Opacity;
        double startY = FrameTranslate.Y;
        double startSc = FrameScale.ScaleX;
        double endY = _inverted ? -14.0 : 14.0;

        SpringMotion.Animate(this, "start-op", startOp, 0.0, SpringPreset.SmoothFadeOut, v =>
        {
            StartFrame.Opacity = Math.Clamp(v, 0.0, 1.0);
        }, () =>
        {
            _isClosing = false;
            if (fromDeactivate) _closedByDeactivateUtc = DateTime.UtcNow;
            Hide();
            AllAppsPanel.Children.Clear();
            MoreRecentPanel.Children.Clear();
            SearchResultsPanel.Children.Clear();
            _letterAnchors.Clear();
            PhoneConnectedBody.Children.Clear();
            PhoneConnectedHeaderHost.Children.Clear();
            PhoneOnboardingPanel.Children.Clear();
            _controller.ScheduleIdleMemoryTrim();
        });
        SpringMotion.Animate(this, "start-y", startY, endY, FluidDismiss, v => FrameTranslate.Y = v);
        SpringMotion.Animate(this, "start-sc", startSc, 0.96, FluidDismiss with { Precision = 0.002 }, v =>
        {
            FrameScale.ScaleX = v;
            FrameScale.ScaleY = v;
        });

        if (phoneVis)
        {
            double pStartOp = PhoneCompanionFrame.Opacity;
            double pStartX = PhoneTranslate.X;
            double pStartY = PhoneTranslate.Y;
            double pStartSc = PhoneScale.ScaleX;
            SpringMotion.Animate(this, "phone-op", pStartOp, 0.0, SpringPreset.SmoothFadeOut, v =>
            {
                PhoneCompanionFrame.Opacity = Math.Clamp(v, 0.0, 1.0);
            });
            SpringMotion.Animate(this, "phone-x", pStartX, -10.0, FluidDismiss, v => PhoneTranslate.X = v);
            SpringMotion.Animate(this, "phone-y", pStartY, endY, FluidDismiss, v => PhoneTranslate.Y = v);
            SpringMotion.Animate(this, "phone-sc", pStartSc, 0.96, FluidDismiss with { Precision = 0.002 }, v =>
            {
                PhoneScale.ScaleX = v;
                PhoneScale.ScaleY = v;
            });
        }
    }

    private void PositionAnchoredToDock()
    {
        var mon = _controller.Monitors.ResolvePopupMonitor(_controller.PinnedStore.Settings.PopupsFollowCursorMonitor);
        double sx = mon.DpiScaleX > 0 ? mon.DpiScaleX : 1.0;
        double sy = mon.DpiScaleY > 0 ? mon.DpiScaleY : 1.0;

        double padX = 16.0;
        double effectiveFrameH = Math.Min(FrameHeightDip, Math.Max(480.0, mon.DipHeight - 64.0));
        StartFrame.Height = effectiveFrameH;
        double padY = (Height - effectiveFrameH) / 2.0;

        // Center the combined Start + Phone Link block horizontally above the Dock
        bool showPhone = PhoneCompanionFrame.Visibility == Visibility.Visible;
        double totalVisualW = showPhone ? (FrameWidthDip + CompanionGapDip + PhoneWidthDip) : FrameWidthDip;
        double targetBlockLeft = mon.DipLeft + (mon.DipWidth - totalVisualW) / 2.0;
        double minLeft = mon.DipLeft + 8.0;
        double maxLeft = Math.Max(minLeft, mon.DipRight - totalVisualW - 8.0);
        targetBlockLeft = Math.Clamp(targetBlockLeft, minLeft, maxLeft);
        double winLeft = targetBlockLeft - padX;

        bool onDockMonitor = string.Equals(mon.DeviceName, _controller.Monitors.ResolveTargetMonitor().DeviceName, StringComparison.OrdinalIgnoreCase);
        double targetFrameTop;
        if (!_inverted)
        {
            double dockTop = onDockMonitor ? _controller.GetBottomBarTopDip() : (mon.DipBottom - 6.0);
            targetFrameTop = dockTop - effectiveFrameH - 10;
        }
        else
        {
            double dockBottom = onDockMonitor ? _controller.GetBottomBarBottomDip() : (mon.DipTop + 6.0);
            targetFrameTop = dockBottom + 10;
        }

        double minTop = mon.DipTop + 8;
        double maxTop = Math.Max(minTop, mon.DipBottom - effectiveFrameH - 8);
        targetFrameTop = Math.Clamp(targetFrameTop, minTop, maxTop);

        Left = Math.Round(winLeft * sx) / sx;
        Top = Math.Round((targetFrameTop - padY) * sy) / sy;
    }

    private void StartFrame_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = Math.Max(0, ShellBorder.ActualWidth - 2);
        double h = Math.Max(0, ShellBorder.ActualHeight - 2);
        if (w <= 0 || h <= 0) return;
        var clip = new RectangleGeometry(new Rect(0, 0, w, h), 19, 19);
        clip.Freeze();
        ShellInner.Clip = clip;
    }

    private void PhoneCompanionFrame_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = Math.Max(0, PhoneShellBorder.ActualWidth - 2);
        double h = Math.Max(0, PhoneShellBorder.ActualHeight - 2);
        if (w <= 0 || h <= 0) return;
        var clip = new RectangleGeometry(new Rect(0, 0, w, h), 19, 19);
        clip.Freeze();
        PhoneShellInner.Clip = clip;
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
            string q = SearchBox.Text ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(q)) RebuildSearchResults(q);
            else PopulateHome();
            if (PhoneCompanionFrame.Visibility == Visibility.Visible) PopulatePhoneCompanion();
        }
    }

    private void ApplyThemeAndLabels()
    {
        FlowDirection = Loc.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
        var p = Palette;
        if (_controller.TryGetWallpaperAccent(_isDark, out var wpAcc))
        {
            _accentColor = wpAcc;
        }
        Resources["StartScrollThumbBrush"] = Freeze(_isDark ? Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x38, 0x0F, 0x17, 0x2A));
        Resources["StartScrollThumbHoverBrush"] = Freeze(_isDark ? Color.FromArgb(0x68, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x66, 0x0F, 0x17, 0x2A));
        System.Windows.Media.Brush shellBg = _controller.TryGetWallpaperShellGradient(_isDark, out var wpGrad)
            ? wpGrad
            : p.ShellBg;

        ShellBorder.Background = shellBg;
        ShellBorder.BorderBrush = p.ShellBorder;
        PhoneShellBorder.Background = shellBg;
        PhoneShellBorder.BorderBrush = p.ShellBorder;
        PhoneFooterBorder.Background = p.FooterBg;
        PhoneFooterBorder.BorderBrush = p.Divider;
        PhoneOpenAppGlyph.Foreground = p.SecondaryFg;
        PhoneOpenAppText.Foreground = p.PrimaryFg;
        PhoneSettingsGlyph.Foreground = p.SecondaryFg;
        PhoneSettingsPopover.Background = p.PopoverBg;
        PhoneSettingsPopover.BorderBrush = p.PopoverBorder;
        HidePhonePaneText.Text = Loc.T("phone.hidePane");
        HidePhonePaneText.Foreground = Freeze(_accentColor);
        FooterBorder.Background = p.FooterBg;
        FooterBorder.BorderBrush = p.Divider;

        SearchPillBorder.Background = _searchFocused ? p.SearchFocusBg : p.SearchBg;
        SearchGlyph.Foreground = p.SecondaryFg;
        SearchPlaceholder.Foreground = p.MutedFg;
        SearchPlaceholder.Text = Loc.T("start.searchPlaceholder");
        SearchBox.Foreground = p.PrimaryFg;
        SearchBox.CaretBrush = p.PrimaryFg;
        ClearSearchGlyph.Foreground = p.SecondaryFg;

        PinnedHeaderText.Text = Loc.T("launcher.pinned");
        PinnedHeaderText.Foreground = p.PrimaryFg;
        RecommendedHeaderText.Text = Loc.T("start.recommended");
        RecommendedHeaderText.Foreground = p.PrimaryFg;
        NoRecentText.Text = Loc.T("start.noRecent");
        NoRecentText.Foreground = p.MutedFg;

        StyleHeaderPill(AllAppsPill, AllAppsBtnText, AllAppsChevron, Loc.T("start.all"));
        StyleHeaderPill(MoreRecentPill, MoreRecentBtnText, MoreRecentChevron, Loc.T("start.more"));
        StyleHeaderPill(AllAppsBackPill, AllAppsBackText, AllAppsBackChevron, Loc.T("launcher.back"));
        StyleHeaderPill(MoreRecentBackPill, MoreRecentBackText, MoreRecentBackChevron, Loc.T("launcher.back"));

        AllAppsTitleText.Text = Loc.T("launcher.allApps");
        AllAppsTitleText.Foreground = p.PrimaryFg;
        AllAppsCountText.Foreground = p.MutedFg;
        MoreRecentTitleText.Text = Loc.T("start.recommended");
        MoreRecentTitleText.Foreground = p.PrimaryFg;

        SearchSelectionPill.Background = p.SelPillBg;
        SearchSelectionPill.BorderBrush = p.SelPillBorder;

        LetterJumpCard.Background = p.PopoverBg;

        ExplorerGlyph.Foreground = p.SecondaryFg;
        SettingsGlyph.Foreground = p.SecondaryFg;
        PowerGlyph.Foreground = p.SecondaryFg;
        ExplorerBtn.ToolTip = Loc.T("system.fileExplorer");
        SettingsBtn.ToolTip = Loc.T("launcher.kind.setting");
        PowerBtn.ToolTip = Loc.T("launcher.power.shutdown");

        string userName = Environment.UserName;
        UserNameText.Text = userName;
        UserNameText.Foreground = p.PrimaryFg;
        UserInitialText.Text = string.IsNullOrEmpty(userName) ? "U" : userName[..1].ToUpperInvariant();
        UserAvatarFallback.Background = Freeze(_accentColor);

        BitmapImage? avatar = TryGetCachedAccountPicture(out bool avatarReady);
        if (avatar != null)
        {
            ApplyAvatarImage(avatar);
        }
        else
        {
            UserAvatarImageEllipse.Visibility = Visibility.Collapsed;
            UserAvatarFallback.Visibility = Visibility.Visible;
            if (!avatarReady)
            {
                _ = Task.Run(LoadWindowsAccountPicture).ContinueWith(t =>
                {
                    if (!t.IsCompletedSuccessfully || t.Result == null) return;
                    var loaded = t.Result;
                    Dispatcher.BeginInvoke(() => ApplyAvatarImage(loaded));
                }, TaskScheduler.Default);
            }
        }

        ProfilePopover.Background = p.PopoverBg;
        ProfilePopover.BorderBrush = p.PopoverBorder;
        PowerPopover.Background = p.PopoverBg;
        PowerPopover.BorderBrush = p.PopoverBorder;
        ContextMenuPopover.Background = p.PopoverBg;
        ContextMenuPopover.BorderBrush = p.PopoverBorder;

        BuildProfilePopover();
        BuildPowerPopover();
    }

    private void StyleHeaderPill(Border pill, TextBlock text, TextBlock chevron, string label)
    {
        var p = Palette;
        pill.Background = p.PillBg;
        pill.BorderBrush = p.PillBorder;
        text.Text = label;
        text.Foreground = p.PrimaryFg;
        chevron.Foreground = p.SecondaryFg;
    }

    private void PopulateHome()
    {
        _pinnedAll.Clear();
        _pinnedAll.AddRange(_controller.LauncherIndex.GetStartPinnedApps(
            _controller.WindowTracker.CurrentApps,
            _controller.PinnedStore));

        int totalPages = Math.Max(1, (int)Math.Ceiling(_pinnedAll.Count / (double)PinnedPerPage));
        _pinnedPage = Math.Clamp(_pinnedPage, 0, totalPages - 1);

        RenderPinnedPage(totalPages);
        RenderRecommendedHome();
    }

    private void RenderPinnedPage(int totalPages)
    {
        PinnedGrid.Children.Clear();
        _pinnedTileBorders.Clear();
        _dragFromGlobalIdx = -1;
        _dragTargetGlobalIdx = -1;
        _dragActive = false;
        _dragTranslate = null;

        int pageOffset = _pinnedPage * PinnedPerPage;
        var slice = _pinnedAll.Skip(pageOffset).Take(PinnedPerPage).ToList();
        for (int i = 0; i < slice.Count; i++)
        {
            PinnedGrid.Children.Add(BuildPinnedTile(slice[i], pageOffset + i));
        }

        PaginationDotsPanel.Children.Clear();
        if (totalPages <= 1)
        {
            PaginationDotsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        PaginationDotsPanel.Visibility = Visibility.Visible;
        var p = Palette;
        for (int i = 0; i < totalPages; i++)
        {
            int pageIdx = i;
            bool active = i == _pinnedPage;
            var dot = new Border
            {
                Width = 6,
                Height = active ? 12 : 6,
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(0, 3, 0, 3),
                Background = active ? Freeze(_accentColor) : p.DimFg,
                Cursor = Cursors.Hand,
            };
            dot.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (_pinnedPage == pageIdx) return;
                _pinnedPage = pageIdx;
                RenderPinnedPage(totalPages);
            };
            PaginationDotsPanel.Children.Add(dot);
        }
    }

    private UIElement BuildPinnedTile(LauncherEntry entry, int globalIndex)
    {
        var p = Palette;
        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var icon = BuildEntryIcon(entry, 32);
        if (icon != null)
        {
            stack.Children.Add(icon);
        }

        stack.Children.Add(new TextBlock
        {
            Text = entry.Name,
            FontFamily = UiFont,
            FontSize = 11.3,
            Foreground = p.PrimaryFg,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 32,
            MaxWidth = 84,
            LineHeight = 14.5,
            Margin = new Thickness(0, icon != null ? 6 : 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        });

        var scale = new ScaleTransform(1.0, 1.0);
        var dragTx = new TranslateTransform(0.0, 0.0);
        var tg = new TransformGroup();
        tg.Children.Add(scale);
        tg.Children.Add(dragTx);

        var bd = new Border
        {
            Height = 80,
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(4, 9, 4, 5),
            Margin = new Thickness(2, 1, 2, 1),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Transparent,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = tg,
            Child = stack,
        };
        _pinnedTileBorders.Add(bd);

        var btn = new Button
        {
            Style = (Style)Resources["StartCleanBtn"],
            Content = bd,
            ToolTip = entry.Name,
        };
        btn.MouseEnter += (_, _) =>
        {
            if (!_dragActive) bd.Background = p.HoverBg;
        };
        btn.MouseLeave += (_, _) =>
        {
            if (!_dragActive)
            {
                bd.Background = Brushes.Transparent;
                AnimateScale(scale, 1.0, 120);
            }
        };
        btn.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _dragFromGlobalIdx = globalIndex;
            _dragTargetGlobalIdx = globalIndex;
            _dragStartInGrid = e.GetPosition(PinnedGrid);
            _dragTranslate = dragTx;
            _dragActive = false;
            AnimateScale(scale, 0.94, 70);
        };
        btn.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragFromGlobalIdx != globalIndex) return;
            Point pos = e.GetPosition(PinnedGrid);
            double dx = pos.X - _dragStartInGrid.X;
            double dy = pos.Y - _dragStartInGrid.Y;

            if (!_dragActive)
            {
                if (Math.Abs(dx) <= 6 && Math.Abs(dy) <= 6) return;
                _dragActive = true;
                btn.CaptureMouse();
                System.Windows.Controls.Panel.SetZIndex(btn, 30);
                bd.Opacity = 0.90;
                bd.Background = p.HoverStrongBg;
                AnimateScale(scale, 1.07, 90);
            }

            if (_dragTranslate != null)
            {
                _dragTranslate.X = dx;
                _dragTranslate.Y = dy;
            }

            double cellW = Math.Max(1.0, PinnedGrid.ActualWidth / 6.0);
            double cellH = 82.0;
            int col = Math.Clamp((int)(pos.X / cellW), 0, 5);
            int row = Math.Clamp((int)(pos.Y / cellH), 0, 2);
            int localTarget = Math.Clamp(row * 6 + col, 0, Math.Max(0, _pinnedTileBorders.Count - 1));
            _dragTargetGlobalIdx = _pinnedPage * PinnedPerPage + localTarget;

            var accentBorder = Freeze(Color.FromArgb(0x90, _accentColor.R, _accentColor.G, _accentColor.B));
            var accentTint = Freeze(Color.FromArgb(0x22, _accentColor.R, _accentColor.G, _accentColor.B));
            for (int i = 0; i < _pinnedTileBorders.Count; i++)
            {
                var tb = _pinnedTileBorders[i];
                if (ReferenceEquals(tb, bd)) continue;
                bool isTarget = i == localTarget && (_pinnedPage * PinnedPerPage + i) != globalIndex;
                tb.BorderBrush = isTarget ? accentBorder : Brushes.Transparent;
                tb.Background = isTarget ? accentTint : Brushes.Transparent;
            }
        };
        btn.PreviewMouseLeftButtonUp += (_, _) =>
        {
            if (_dragActive)
            {
                int from = _dragFromGlobalIdx;
                int to = _dragTargetGlobalIdx;
                _dragActive = false;
                _dragFromGlobalIdx = -1;
                _dragTargetGlobalIdx = -1;
                _suppressNextPinnedClick = true;
                if (btn.IsMouseCaptured) btn.ReleaseMouseCapture();
                System.Windows.Controls.Panel.SetZIndex(btn, 0);
                bd.Opacity = 1.0;
                dragTx.X = 0;
                dragTx.Y = 0;
                AnimateScale(scale, 1.0, 90);
                foreach (var tb in _pinnedTileBorders)
                {
                    tb.BorderBrush = Brushes.Transparent;
                    tb.Background = Brushes.Transparent;
                }

                if (from >= 0 && to >= 0 && from != to)
                {
                    _controller.LauncherIndex.ReorderStartPinned(
                        from,
                        to,
                        _controller.WindowTracker.CurrentApps,
                        _controller.PinnedStore);
                    PopulateHome();
                }
                return;
            }

            _dragFromGlobalIdx = -1;
            AnimateScale(scale, 1.0, 110);
        };
        btn.LostMouseCapture += (_, _) =>
        {
            if (!_dragActive) return;
            _dragActive = false;
            _dragFromGlobalIdx = -1;
            _dragTargetGlobalIdx = -1;
            System.Windows.Controls.Panel.SetZIndex(btn, 0);
            PopulateHome();
        };
        btn.Click += (_, _) =>
        {
            if (_suppressNextPinnedClick)
            {
                _suppressNextPinnedClick = false;
                return;
            }
            ExecutePrimaryAction(entry);
        };
        btn.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowEntryContextMenu(entry, e.GetPosition(StartFrame));
        };
        return btn;
    }

    private void RenderRecommendedHome()
    {
        RecentGrid.Children.Clear();
        var recent = _controller.LauncherIndex.GetRecentItems(6);
        if (recent.Count == 0)
        {
            NoRecentText.Visibility = Visibility.Visible;
            return;
        }

        NoRecentText.Visibility = Visibility.Collapsed;
        foreach (var entry in recent)
        {
            RecentGrid.Children.Add(BuildRecentTile(entry));
        }
    }

    private UIElement BuildRecentTile(LauncherEntry entry)
    {
        var p = Palette;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = BuildEntryIcon(entry, 28);
        if (icon != null)
        {
            icon.Margin = new Thickness(0, 0, 12, 0);
            Grid.SetColumn(icon, 0);
            grid.Children.Add(icon);
        }

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = entry.Name,
            FontFamily = UiFont,
            FontSize = 12.2,
            FontWeight = FontWeights.Medium,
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

        var bd = new Border
        {
            Height = 52,
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(2, 2, 2, 2),
            Background = Brushes.Transparent,
            Child = grid,
        };

        var btn = new Button
        {
            Style = (Style)Resources["StartCleanBtn"],
            Content = bd,
            ToolTip = entry.TargetPath,
        };
        btn.MouseEnter += (_, _) => bd.Background = p.HoverBg;
        btn.MouseLeave += (_, _) => bd.Background = Brushes.Transparent;
        btn.Click += (_, _) => ExecutePrimaryAction(entry);
        btn.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowEntryContextMenu(entry, e.GetPosition(StartFrame));
        };
        return btn;
    }

    private void PopulateAllApps()
    {
        AllAppsPanel.Children.Clear();
        _letterAnchors.Clear();
        var p = Palette;

        var apps = _controller.LauncherIndex.GetAllApps();
        AllAppsCountText.Text = Loc.T("start.allAppsCount", apps.Count);

        var grouped = apps
            .GroupBy(a => GetGroupLetter(a.Name))
            .OrderBy(g => g.Key == "#" ? 1 : 0)
            .ThenBy(g => g.Key, StringComparer.Create(Loc.Culture, ignoreCase: true))
            .ToList();

        var activeLetters = new HashSet<string>(grouped.Select(g => g.Key), StringComparer.OrdinalIgnoreCase);

        foreach (var group in grouped)
        {
            var headerBd = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 5),
                Margin = new Thickness(0, 6, 0, 2),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = group.Key,
                    FontFamily = UiFont,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = p.PrimaryFg,
                },
            };
            headerBd.MouseEnter += (_, _) => headerBd.Background = p.HoverBg;
            headerBd.MouseLeave += (_, _) => headerBd.Background = Brushes.Transparent;
            headerBd.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                ShowLetterJumpOverlay(activeLetters);
            };
            _letterAnchors[group.Key] = headerBd;
            AllAppsPanel.Children.Add(headerBd);

            foreach (var entry in group)
            {
                AllAppsPanel.Children.Add(BuildListRow(entry, 24, 40));
            }
        }
    }

    private void ShowLetterJumpOverlay(HashSet<string> activeLetters)
    {
        _letterJumpOpen = true;
        LetterJumpGrid.Children.Clear();
        var p = Palette;

        string[] letters =
        {
            "#", "A", "B", "C", "Ç", "D",
            "E", "F", "G", "H", "I", "İ",
            "J", "K", "L", "M", "N", "O",
            "Ö", "P", "Q", "R", "S", "Ş",
            "T", "U", "Ü", "V", "W", "Y",
            "Z", "X",
        };

        foreach (string letter in letters)
        {
            bool has = activeLetters.Contains(letter);
            var cell = new Border
            {
                Width = 52,
                Height = 44,
                Margin = new Thickness(4),
                CornerRadius = new CornerRadius(9),
                Background = Brushes.Transparent,
                Cursor = has ? Cursors.Hand : Cursors.Arrow,
                Child = new TextBlock
                {
                    Text = letter,
                    FontFamily = UiFont,
                    FontSize = 15,
                    FontWeight = has ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = has ? p.PrimaryFg : p.DimFg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            if (has)
            {
                string key = letter;
                cell.MouseEnter += (_, _) => cell.Background = p.HoverStrongBg;
                cell.MouseLeave += (_, _) => cell.Background = Brushes.Transparent;
                cell.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    HideLetterJumpOverlay();
                    if (_letterAnchors.TryGetValue(key, out var anchor))
                    {
                        anchor.BringIntoView();
                    }
                };
            }
            LetterJumpGrid.Children.Add(cell);
        }

        LetterJumpOverlay.Visibility = Visibility.Visible;
        SpringMotion.AnimateFrom(this, "jump-op", 0.0, 1.0, SpringPreset.Snappy with { Precision = 0.01 }, v =>
        {
            LetterJumpOverlay.Opacity = Math.Clamp(v, 0.0, 1.0);
        });
    }

    private void HideLetterJumpOverlay()
    {
        if (!_letterJumpOpen) return;
        _letterJumpOpen = false;
        SpringMotion.Animate(this, "jump-op", LetterJumpOverlay.Opacity, 0.0, SpringPreset.QuickExit with { Precision = 0.02 }, v =>
        {
            LetterJumpOverlay.Opacity = Math.Clamp(v, 0.0, 1.0);
        }, () =>
        {
            if (!_letterJumpOpen) LetterJumpOverlay.Visibility = Visibility.Collapsed;
        });
    }

    private void PopulateMoreRecent()
    {
        MoreRecentPanel.Children.Clear();
        var recent = _controller.LauncherIndex.GetRecentItems(18);
        if (recent.Count == 0)
        {
            MoreRecentPanel.Children.Add(new TextBlock
            {
                Text = Loc.T("start.noRecent"),
                FontFamily = UiFont,
                FontSize = 12.5,
                Foreground = Palette.MutedFg,
                Margin = new Thickness(12, 24, 12, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            return;
        }

        foreach (var entry in recent)
        {
            MoreRecentPanel.Children.Add(BuildListRow(entry, 26, 48, showSubtitle: true));
        }
    }

    private UIElement BuildListRow(LauncherEntry entry, double iconSize, double rowHeight, bool showSubtitle = false, int expectedSearchGen = -1)
    {
        var p = Palette;
        var row = new Grid { Height = rowHeight };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = BuildEntryIcon(entry, iconSize, expectedSearchGen);
        if (icon != null)
        {
            icon.Margin = new Thickness(0, 0, 12, 0);
            Grid.SetColumn(icon, 0);
            row.Children.Add(icon);
        }

        if (showSubtitle)
        {
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(new TextBlock
            {
                Text = entry.Name,
                FontFamily = UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Foreground = p.PrimaryFg,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            stack.Children.Add(new TextBlock
            {
                Text = entry.Subtitle,
                FontFamily = UiFont,
                FontSize = 10.8,
                Foreground = p.MutedFg,
                Margin = new Thickness(0, 1, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(stack, 1);
            row.Children.Add(stack);
        }
        else
        {
            var name = new TextBlock
            {
                Text = entry.Name,
                FontFamily = UiFont,
                FontSize = 12.8,
                Foreground = p.PrimaryFg,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
        }

        var bd = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 0, 10, 0),
            Background = Brushes.Transparent,
            Child = row,
        };
        var btn = new Button
        {
            Style = (Style)Resources["StartCleanBtn"],
            Content = bd,
            ToolTip = entry.TargetPath,
        };
        btn.MouseEnter += (_, _) => bd.Background = p.HoverBg;
        btn.MouseLeave += (_, _) => bd.Background = Brushes.Transparent;
        btn.Click += (_, _) => ExecutePrimaryAction(entry);
        btn.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowEntryContextMenu(entry, e.GetPosition(StartFrame));
        };
        return btn;
    }

    private void RebuildSearchResults(string query)
    {
        int gen = ++_searchGen;
        _searchResults.Clear();
        _searchResults.AddRange(_controller.LauncherIndex.Search(query, 18));
        SearchResultsPanel.Children.Clear();
        _searchSelectedIndex = 0;

        if (_searchResults.Count == 0)
        {
            SearchSelectionPill.Visibility = Visibility.Collapsed;
            return;
        }

        SearchSelectionPill.Visibility = Visibility.Visible;
        var p = Palette;
        for (int i = 0; i < _searchResults.Count; i++)
        {
            var entry = _searchResults[i];
            int idx = i;

            var row = new Grid { Height = SearchRowHeight, Margin = new Thickness(12, 0, 12, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var icon = BuildEntryIcon(entry, 24, gen);
            if (icon != null)
            {
                icon.Margin = new Thickness(0, 0, 12, 0);
                Grid.SetColumn(icon, 0);
                row.Children.Add(icon);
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
            row.Children.Add(text);

            var btn = new Button
            {
                Style = (Style)Resources["StartCleanBtn"],
                Height = SearchRowHeight,
                Content = row,
            };
            btn.MouseEnter += (_, _) =>
            {
                if (_searchSelectedIndex != idx)
                {
                    _searchSelectedIndex = idx;
                    UpdateSearchSelection(animate: true);
                }
            };
            btn.Click += (_, _) => ExecutePrimaryAction(entry);
            btn.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                ShowEntryContextMenu(entry, e.GetPosition(StartFrame));
            };
            SearchResultsPanel.Children.Add(btn);
        }

        SearchPillTranslate.Y = 0;
        SearchScroll.ScrollToTop();
        UpdateSearchSelection(animate: false);
    }

    private void UpdateSearchSelection(bool animate)
    {
        double targetY = _searchSelectedIndex * SearchRowHeight;
        if (animate)
        {
            SpringMotion.Animate(this, "s-pill-y", SearchPillTranslate.Y, targetY, SpringPreset.Snappy, v => SearchPillTranslate.Y = v);
        }
        else
        {
            SpringMotion.Cancel(this, "s-pill-y");
            SearchPillTranslate.Y = targetY;
        }

        double viewH = SearchScroll.ActualHeight > 0 ? SearchScroll.ActualHeight : 420;
        double off = SearchScroll.VerticalOffset;
        if (targetY < off) SearchScroll.ScrollToVerticalOffset(targetY);
        else if (targetY + SearchRowHeight > off + viewH) SearchScroll.ScrollToVerticalOffset(targetY + SearchRowHeight - viewH);
    }

    private void SwitchMode(StartMode next)
    {
        if (_mode == next) return;
        StartMode prev = _mode;
        _mode = next;
        ClosePopovers();
        if (next != StartMode.AllApps) HideLetterJumpOverlay();

        // Fade out previous layer
        if (prev == StartMode.Home)
        {
            double dx = next is StartMode.AllApps or StartMode.MoreRecent ? -18 : 0;
            SpringMotion.Animate(this, "sh-op", HomeLayer.Opacity, 0.0, SpringPreset.SmoothFadeOut, v => HomeLayer.Opacity = Math.Clamp(v, 0.0, 1.0),
                () => { if (_mode != StartMode.Home) HomeLayer.Visibility = Visibility.Collapsed; });
            SpringMotion.Animate(this, "sh-tx", HomeTranslate.X, dx, SpringPreset.SmoothFollow, v => HomeTranslate.X = v);
        }
        else if (prev == StartMode.AllApps)
        {
            SpringMotion.Animate(this, "sa-op", AllAppsLayer.Opacity, 0.0, SpringPreset.SmoothFadeOut, v => AllAppsLayer.Opacity = Math.Clamp(v, 0.0, 1.0),
                () => { if (_mode != StartMode.AllApps) AllAppsLayer.Visibility = Visibility.Collapsed; });
            SpringMotion.Animate(this, "sa-tx", AllAppsTranslate.X, 18.0, SpringPreset.SmoothFollow, v => AllAppsTranslate.X = v);
        }
        else if (prev == StartMode.MoreRecent)
        {
            SpringMotion.Animate(this, "sm-op", MoreRecentLayer.Opacity, 0.0, SpringPreset.SmoothFadeOut, v => MoreRecentLayer.Opacity = Math.Clamp(v, 0.0, 1.0),
                () => { if (_mode != StartMode.MoreRecent) MoreRecentLayer.Visibility = Visibility.Collapsed; });
            SpringMotion.Animate(this, "sm-tx", MoreRecentTranslate.X, 18.0, SpringPreset.SmoothFollow, v => MoreRecentTranslate.X = v);
        }
        else if (prev == StartMode.Search)
        {
            SpringMotion.Animate(this, "ss-op", SearchLayer.Opacity, 0.0, SpringPreset.SmoothFadeOut, v => SearchLayer.Opacity = Math.Clamp(v, 0.0, 1.0),
                () => { if (_mode != StartMode.Search) SearchLayer.Visibility = Visibility.Collapsed; });
        }

        // Reveal next layer (Smooth staggered content entrance: 30ms delay)
        if (next == StartMode.Home)
        {
            PopulateHome();
            HomeLayer.Visibility = Visibility.Visible;
            SpringMotion.AnimateFrom(this, "sh-op", HomeLayer.Opacity, 1.0, SpringPreset.SmoothFadeIn, v => HomeLayer.Opacity = Math.Clamp(v, 0.0, 1.0), delaySeconds: 0.03);
            SpringMotion.AnimateFrom(this, "sh-tx", prev is StartMode.AllApps or StartMode.MoreRecent ? -18.0 : 0.0, 0.0, SpringPreset.SmoothFollow, v => HomeTranslate.X = v, delaySeconds: 0.03);
        }
        else if (next == StartMode.AllApps)
        {
            PopulateAllApps();
            AllAppsLayer.Visibility = Visibility.Visible;
            AllAppsScroll.ScrollToTop();
            SpringMotion.AnimateFrom(this, "sa-op", 0.0, 1.0, SpringPreset.SmoothFadeIn, v => AllAppsLayer.Opacity = Math.Clamp(v, 0.0, 1.0), delaySeconds: 0.03);
            SpringMotion.AnimateFrom(this, "sa-tx", 18.0, 0.0, SpringPreset.SmoothFollow, v => AllAppsTranslate.X = v, delaySeconds: 0.03);
        }
        else if (next == StartMode.MoreRecent)
        {
            PopulateMoreRecent();
            MoreRecentLayer.Visibility = Visibility.Visible;
            SpringMotion.AnimateFrom(this, "sm-op", 0.0, 1.0, SpringPreset.SmoothFadeIn, v => MoreRecentLayer.Opacity = Math.Clamp(v, 0.0, 1.0), delaySeconds: 0.03);
            SpringMotion.AnimateFrom(this, "sm-tx", 18.0, 0.0, SpringPreset.SmoothFollow, v => MoreRecentTranslate.X = v, delaySeconds: 0.03);
        }
        else if (next == StartMode.Search)
        {
            SearchLayer.Visibility = Visibility.Visible;
            SpringMotion.AnimateFrom(this, "ss-op", 0.0, 1.0, SpringPreset.SmoothFadeIn, v => SearchLayer.Opacity = Math.Clamp(v, 0.0, 1.0), delaySeconds: 0.02);
            SpringMotion.AnimateFrom(this, "ss-ty", 8.0, 0.0, SpringPreset.SmoothFollow, v => SearchLayerTranslate.Y = v, delaySeconds: 0.02);
        }
    }

    private void BuildProfilePopover()
    {
        ProfilePopoverPanel.Children.Clear();
        AddPopoverItem(ProfilePopoverPanel, "\uE77B", Loc.T("start.accountSettings"), () => LaunchShellUri("ms-settings:yourinfo"));
        AddPopoverItem(ProfilePopoverPanel, "\uE72E", Loc.T("launcher.power.lock"), () => Win32Native.LockWorkStation());
        AddPopoverItem(ProfilePopoverPanel, "\uF3B1", Loc.T("start.signOut"), () => RunShellCommand("shutdown.exe", "/l"));
    }

    private void BuildPowerPopover()
    {
        PowerPopoverPanel.Children.Clear();
        AddPopoverItem(PowerPopoverPanel, "\uE708", Loc.T("launcher.power.sleep"), () => Win32Native.SetSuspendState(false, false, false));
        AddPopoverItem(PowerPopoverPanel, "\uE72E", Loc.T("launcher.power.lock"), () => Win32Native.LockWorkStation());
        AddPopoverItem(PowerPopoverPanel, "\uE777", Loc.T("launcher.power.restart"), () => RunShellCommand("shutdown.exe", "/r /t 0"));
        AddPopoverItem(PowerPopoverPanel, "\uE7E8", Loc.T("launcher.power.shutdown"), () => RunShellCommand("shutdown.exe", "/s /t 0"));
    }

    private void AddPopoverItem(System.Windows.Controls.Panel host, string glyph, string label, Action onClick, bool closeStart = true)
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
            Style = (Style)Resources["StartCleanBtn"],
            Content = bd,
        };
        btn.MouseEnter += (_, _) => bd.Background = p.HoverStrongBg;
        btn.MouseLeave += (_, _) => bd.Background = Brushes.Transparent;
        btn.Click += (_, _) =>
        {
            ClosePopovers();
            if (closeStart) CloseAnimated();
            onClick();
        };
        host.Children.Add(btn);
    }

    private void ShowEntryContextMenu(LauncherEntry entry, Point posInFrame)
    {
        ClosePopovers();
        ContextMenuPanel.Children.Clear();

        if (entry.Kind == LauncherItemKind.App)
        {
            bool isPinned = _controller.LauncherIndex.IsPinnedToStart(
                entry,
                _controller.WindowTracker.CurrentApps,
                _controller.PinnedStore);

            AddPopoverItem(ContextMenuPanel, "\uE8A7", Loc.T("common.open"), () => ExecutePrimaryAction(entry), closeStart: false);

            bool hasRealPath = !string.IsNullOrWhiteSpace(entry.TargetPath)
                && !entry.TargetPath.StartsWith("ms-", StringComparison.OrdinalIgnoreCase)
                && !entry.TargetPath.StartsWith("cmd:", StringComparison.OrdinalIgnoreCase);

            if (hasRealPath)
            {
                AddPopoverItem(ContextMenuPanel, "\uE7EF", Loc.T("launcher.action.runAdmin"), () =>
                {
                    CloseAnimated();
                    LaunchEntryProcess(entry, runAsAdmin: true);
                }, closeStart: false);
            }

            AddPopoverItem(
                ContextMenuPanel,
                isPinned ? "\uE77A" : "\uE718",
                Loc.T(isPinned ? "start.unpinFromStart" : "start.pinToStart"),
                () =>
                {
                    _controller.LauncherIndex.ToggleStartPin(
                        entry,
                        _controller.WindowTracker.CurrentApps,
                        _controller.PinnedStore);
                    PopulateHome();
                },
                closeStart: false);

            if (hasRealPath)
            {
                AddPopoverItem(ContextMenuPanel, "\uE8B7", Loc.T("launcher.action.openLocation"), () => AppActionHelper.RevealInExplorer(entry.TargetPath), closeStart: true);
            }

            AddPopoverItem(ContextMenuPanel, "\uE74D", Loc.T("launcher.action.uninstall"), () => AppActionHelper.TryUninstallApp(entry), closeStart: true);
        }
        else if (entry.Kind is LauncherItemKind.File or LauncherItemKind.Folder)
        {
            AddPopoverItem(ContextMenuPanel, "\uE8A7", Loc.T("common.open"), () => ExecutePrimaryAction(entry), closeStart: false);
            AddPopoverItem(ContextMenuPanel, "\uE8B7", Loc.T("launcher.action.openLocation"), () => AppActionHelper.RevealInExplorer(entry.TargetPath), closeStart: true);
            AddPopoverItem(ContextMenuPanel, "\uE8C8", Loc.T("settings.about.copyPath"), () =>
            {
                try { Clipboard.SetText(entry.TargetPath); } catch { }
            }, closeStart: true);
        }
        else
        {
            AddPopoverItem(ContextMenuPanel, "\uE8A7", Loc.T("common.open"), () => ExecutePrimaryAction(entry), closeStart: false);
        }

        PopoverBackdrop.Visibility = Visibility.Visible;
        ContextMenuCanvas.Visibility = Visibility.Visible;
        ContextMenuPopover.Measure(new Size(320, 400));

        double menuW = Math.Max(208, ContextMenuPopover.DesiredSize.Width);
        double menuH = ContextMenuPopover.DesiredSize.Height;
        double x = Math.Clamp(posInFrame.X, 10, Math.Max(10, FrameWidthDip - menuW - 10));
        double y = Math.Clamp(posInFrame.Y, 10, Math.Max(10, FrameHeightDip - menuH - 68));
        Canvas.SetLeft(ContextMenuPopover, x);
        Canvas.SetTop(ContextMenuPopover, y);
    }

    private void ClosePopovers()
    {
        ProfilePopover.Visibility = Visibility.Collapsed;
        PowerPopover.Visibility = Visibility.Collapsed;
        ContextMenuCanvas.Visibility = Visibility.Collapsed;
        PopoverBackdrop.Visibility = Visibility.Collapsed;
        PhoneSettingsPopover.Visibility = Visibility.Collapsed;
        PhonePopoverBackdrop.Visibility = Visibility.Collapsed;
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
            }, DispatcherPriority.Background);
        }, TaskScheduler.Default);

        return asyncImg;
    }

    private void ExecutePrimaryAction(LauncherEntry entry)
    {
        if (entry.Kind == LauncherItemKind.Calculator)
        {
            try { Clipboard.SetText(entry.TargetPath); } catch { }
            CloseAnimated();
            return;
        }

        if (entry.Kind == LauncherItemKind.Command)
        {
            CloseAnimated();
            switch (entry.CommandKey)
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
                case "lock": Win32Native.LockWorkStation(); break;
                case "sleep": Win32Native.SetSuspendState(false, false, false); break;
                case "restart": RunShellCommand("shutdown.exe", "/r /t 0"); break;
                case "shutdown": RunShellCommand("shutdown.exe", "/s /t 0"); break;
            }
            return;
        }

        CloseAnimated();
        LaunchEntryProcess(entry, runAsAdmin: false);
    }

    private void LaunchEntryProcess(LauncherEntry entry, bool runAsAdmin)
    {
        try
        {
            _controller.FocusHandoff.ExpectLaunch(entry.TargetPath, entry.Name, entry.AppsFolderId);

            if (entry.TargetPath.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                || entry.TargetPath.StartsWith("ms-", StringComparison.OrdinalIgnoreCase)
                || entry.TargetPath.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                Process.Start(new ProcessStartInfo { FileName = entry.TargetPath, UseShellExecute = true });
                return;
            }

            if (!string.IsNullOrEmpty(entry.AppsFolderId) && !runAsAdmin)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = $"shell:AppsFolder\\{entry.AppsFolderId}",
                    UseShellExecute = true,
                });
                return;
            }

            var psi = new ProcessStartInfo
            {
                FileName = entry.TargetPath,
                Arguments = entry.Arguments ?? string.Empty,
                UseShellExecute = true,
            };
            if (runAsAdmin) psi.Verb = "runas";
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            ShellLogger.Error($"StartMenu failed to launch '{entry.TargetPath}'.", ex);
        }
    }

    private static void RevealInExplorer(string path)
    {
        try
        {
            if (File.Exists(path))
                Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"/select,\"{path}\"", UseShellExecute = true });
            else if (Directory.Exists(path))
                Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{path}\"", UseShellExecute = true });
        }
        catch { }
    }

    private static void LaunchShellUri(string uri)
    {
        try { Process.Start(new ProcessStartInfo { FileName = uri, UseShellExecute = true }); }
        catch { }
    }

    private static void RunShellCommand(string fileName, string args)
    {
        try { Process.Start(new ProcessStartInfo { FileName = fileName, Arguments = args, UseShellExecute = false, CreateNoWindow = true }); }
        catch { }
    }

    private static void AnimateScale(ScaleTransform target, double toValue, int durationMs)
    {
        var anim = new DoubleAnimation(toValue, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        target.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        target.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    private static string GetGroupLetter(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "#";
        char first = name.TrimStart()[0];
        if (!char.IsLetter(first)) return "#";
        return char.ToUpper(first, Loc.Culture).ToString();
    }

    private void ApplyAvatarImage(BitmapImage avatar)
    {
        var imgBrush = new ImageBrush(avatar) { Stretch = Stretch.UniformToFill };
        imgBrush.Freeze();
        UserAvatarImageEllipse.Fill = imgBrush;
        UserAvatarImageEllipse.Visibility = Visibility.Visible;
        UserAvatarFallback.Visibility = Visibility.Collapsed;
    }

    internal static void PrewarmDataAsync(bool isDark, bool prewarmPhone)
    {
        _ = Task.Run(() =>
        {
            try { LoadWindowsAccountPicture(); } catch { }
            if (prewarmPhone)
            {
                try { ParsePhoneCompanionSnapshot(isDark); } catch { }
            }
        });
    }

    internal static BitmapImage? TryGetCachedAccountPicture(out bool alreadyLoaded)
    {
        lock (AccountPicLock)
        {
            alreadyLoaded = _accountPictureLoaded;
            return _accountPicture;
        }
    }

    internal static BitmapImage? LoadWindowsAccountPicture()
    {
        lock (AccountPicLock)
        {
            if (_accountPictureLoaded) return _accountPicture;
            _accountPictureLoaded = true;
        }
        BitmapImage? loaded = null;
        try
        {
            string? sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
            if (string.IsNullOrEmpty(sid)) return null;

            using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\{sid}");
            if (key == null) return null;

            foreach (string valueName in new[] { "Image96", "Image192", "Image64", "Image48", "Image40" })
            {
                if (key.GetValue(valueName) is string imgPath && File.Exists(imgPath))
                {
                    byte[] bytes = File.ReadAllBytes(imgPath);
                    using var ms = new MemoryStream(bytes);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.StreamSource = ms;
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 64;
                    bmp.EndInit();
                    bmp.Freeze();
                    loaded = bmp;
                    break;
                }
            }
        }
        catch { }

        lock (AccountPicLock)
        {
            _accountPicture = loaded;
        }
        return loaded;
    }

    private bool ResolveDarkTheme() => _controller.ResolveEffectiveDarkTheme();

    private static Color ResolveAccentColor(bool isDark) =>
        isDark ? Color.FromRgb(96, 205, 255) : Color.FromRgb(0, 103, 192);

    // ─── Event Handlers ──────────────────────────────────────────────────────────

    private void SearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        _searchFocused = true;
        SearchPillBorder.Background = Palette.SearchFocusBg;
    }

    private void SearchBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _searchFocused = false;
        SearchPillBorder.Background = Palette.SearchBg;
    }

    private void PopulatePhoneCompanion()
    {
        PhoneCompanionSnapshot? cached;
        lock (PhoneCacheLock)
        {
            cached = _cachedPhoneSnapshot;
        }

        if (cached != null)
        {
            ApplyPhoneSnapshot(cached);
            RenderPhoneCompanionUi();
        }
        else
        {
            RenderPhoneCompanionUi();
        }

        int seq = ++_phoneRefreshSeq;
        bool dark = _isDark;
        _ = Task.Run(() => ParsePhoneCompanionSnapshot(dark)).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully) return;
            var fresh = t.Result;
            Dispatcher.BeginInvoke(() =>
            {
                if (!_isOpen || _isClosing || seq != _phoneRefreshSeq || _isDark != dark) return;
                if (PhoneCompanionFrame.Visibility != Visibility.Visible) return;
                if (ReferenceEquals(_appliedPhoneSnapshot, fresh)) return;
                ApplyPhoneSnapshot(fresh);
                RenderPhoneCompanionUi();
            });
        }, TaskScheduler.Default);
    }

    private void ApplyPhoneSnapshot(PhoneCompanionSnapshot snap)
    {
        _appliedPhoneSnapshot = snap;
        _phoneIsOnboarding = snap.IsOnboarding;
        _phoneAndroidUrl = snap.AndroidUrl;
        _phoneIosUrl = snap.IosUrl;
        _phoneDeviceName = snap.DeviceName;
        _phoneMockupUrl = snap.MockupUrl;
        _phoneMockupTooltip = snap.MockupTooltip;
        _phoneOpenAppUrl = snap.OpenAppUrl;
        _phoneBatteryText = snap.BatteryText;
        _phoneBatteryTooltip = snap.BatteryTooltip;
        _phoneRecentHeading = snap.RecentHeading;
        _phoneHeroImage = snap.HeroImage;
        _phoneMockupLayers.Clear();
        _phoneMockupLayers.AddRange(snap.MockupLayers);
        _phoneStatusIcons.Clear();
        _phoneStatusIcons.AddRange(snap.StatusIcons);
        _phoneFeatures.Clear();
        _phoneFeatures.AddRange(snap.Features);
        _phoneRecentItems.Clear();
        _phoneRecentItems.AddRange(snap.RecentItems);
        _phonePrimaryActions.Clear();
        _phonePrimaryActions.AddRange(snap.PrimaryActions);
        _phoneSettingsActions.Clear();
        _phoneSettingsActions.AddRange(snap.SettingsActions);
    }

    private void RenderPhoneCompanionUi()
    {
        PhoneOnboardingPanel.Children.Clear();
        PhoneConnectedHeaderHost.Children.Clear();
        PhoneConnectedBody.Children.Clear();
        PhoneSettingsPopoverPanel.Children.Clear();
        PhoneScroll.ScrollToTop();

        if (_phoneIsOnboarding)
        {
            PhoneConnectedHeaderHost.Visibility = Visibility.Collapsed;
            PhoneConnectedBody.Visibility = Visibility.Collapsed;
            PhoneFooterBorder.Visibility = Visibility.Collapsed;
            PhoneOnboardingHost.Visibility = Visibility.Visible;
            HidePhonePaneBtn.Visibility = Visibility.Visible;
            BuildPhoneOnboarding();
        }
        else
        {
            PhoneOnboardingHost.Visibility = Visibility.Collapsed;
            HidePhonePaneBtn.Visibility = Visibility.Collapsed;
            PhoneConnectedHeaderHost.Visibility = Visibility.Visible;
            PhoneConnectedBody.Visibility = Visibility.Visible;
            PhoneFooterBorder.Visibility = Visibility.Visible;
            BuildPhoneConnected();
        }
    }

    private void BuildPhoneOnboarding()
    {
        var p = Palette;

        if (_phoneHeroImage != null)
        {
            var hero = new Image
            {
                Source = _phoneHeroImage,
                Width = 176,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 8, 0, 14),
            };
            RenderOptions.SetBitmapScalingMode(hero, BitmapScalingMode.HighQuality);
            PhoneOnboardingPanel.Children.Add(hero);
        }
        else
        {
            var badge = new Border
            {
                Width = 64,
                Height = 64,
                CornerRadius = new CornerRadius(18),
                Background = Freeze(Color.FromArgb(0x22, _accentColor.R, _accentColor.G, _accentColor.B)),
                BorderThickness = new Thickness(1),
                BorderBrush = Freeze(Color.FromArgb(0x36, _accentColor.R, _accentColor.G, _accentColor.B)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 12, 0, 18),
                Child = new TextBlock
                {
                    Text = "\uE8EA",
                    FontFamily = IconFont,
                    FontSize = 28,
                    Foreground = Freeze(_accentColor),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            PhoneOnboardingPanel.Children.Add(badge);
        }

        PhoneOnboardingPanel.Children.Add(new TextBlock
        {
            Text = Loc.T("phone.title"),
            FontFamily = UiFont,
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = p.PrimaryFg,
            MaxWidth = 192,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        });

        PhoneOnboardingPanel.Children.Add(new TextBlock
        {
            Text = Loc.T("phone.subtitle"),
            FontFamily = UiFont,
            FontSize = 11.8,
            Foreground = p.MutedFg,
            MaxWidth = 196,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            LineHeight = 17,
            Margin = new Thickness(0, 0, 0, 22),
        });

        PhoneOnboardingPanel.Children.Add(new TextBlock
        {
            Text = Loc.T("phone.chooseDevice"),
            FontFamily = UiFont,
            FontSize = 11.5,
            Foreground = p.SecondaryFg,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10),
        });

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        btnRow.Children.Add(BuildCompactDeviceButton(Loc.T("phone.android"), _phoneAndroidUrl, rightMargin: 8));
        btnRow.Children.Add(BuildCompactDeviceButton(Loc.T("phone.iphone"), _phoneIosUrl, rightMargin: 0));
        PhoneOnboardingPanel.Children.Add(btnRow);
    }

    private UIElement BuildCompactDeviceButton(string label, string launchUri, double rightMargin)
    {
        var p = Palette;
        var bd = new Border
        {
            Width = 94,
            Height = 34,
            CornerRadius = new CornerRadius(6),
            Background = p.PillBg,
            BorderThickness = new Thickness(1),
            BorderBrush = p.PillBorder,
            Margin = new Thickness(0, 0, rightMargin, 0),
            Child = new TextBlock
            {
                Text = label,
                FontFamily = UiFont,
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = p.PrimaryFg,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        var btn = new Button
        {
            Style = (Style)Resources["StartCleanBtn"],
            Content = bd,
        };
        btn.MouseEnter += (_, _) => bd.Background = p.HoverStrongBg;
        btn.MouseLeave += (_, _) => bd.Background = p.PillBg;
        btn.Click += (_, _) =>
        {
            CloseAnimated();
            LaunchShellUri(launchUri);
        };
        return btn;
    }

    private void BuildPhoneConnected()
    {
        var p = Palette;

        // 1. Pinned Top Device Header (clickable phone mockup + device name + status icons & battery)
        var mockupHost = new Grid
        {
            Width = 36,
            Height = 68,
            HorizontalAlignment = HorizontalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1.0, 1.0),
        };
        if (_phoneMockupLayers.Count >= 2)
        {
            var wallpaperBrush = new ImageBrush(_phoneMockupLayers[0]) { Stretch = Stretch.UniformToFill };
            wallpaperBrush.Freeze();
            mockupHost.Children.Add(new Border
            {
                Width = 32,
                Height = 62,
                CornerRadius = new CornerRadius(5),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = wallpaperBrush,
            });
            for (int i = 1; i < _phoneMockupLayers.Count; i++)
            {
                var bezelImg = new Image
                {
                    Source = _phoneMockupLayers[i],
                    Width = 36,
                    Height = 68,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                RenderOptions.SetBitmapScalingMode(bezelImg, BitmapScalingMode.HighQuality);
                mockupHost.Children.Add(bezelImg);
            }
        }
        else if (_phoneMockupLayers.Count == 1)
        {
            var singleImg = new Image
            {
                Source = _phoneMockupLayers[0],
                Width = 36,
                Height = 68,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapScalingMode(singleImg, BitmapScalingMode.HighQuality);
            mockupHost.Children.Add(singleImg);
        }
        else
        {
            mockupHost.Width = 48;
            mockupHost.Height = 64;
            mockupHost.Children.Add(new Border
            {
                Width = 40,
                Height = 64,
                CornerRadius = new CornerRadius(9),
                Background = Freeze(Color.FromArgb(0x26, _accentColor.R, _accentColor.G, _accentColor.B)),
                BorderThickness = new Thickness(1.5),
                BorderBrush = Freeze(Color.FromArgb(0x55, _accentColor.R, _accentColor.G, _accentColor.B)),
                Child = new TextBlock
                {
                    Text = "\uE8EA",
                    FontFamily = IconFont,
                    FontSize = 22,
                    Foreground = Freeze(_accentColor),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            });
        }

        var mockupScale = (ScaleTransform)mockupHost.RenderTransform;
        var mockupBtn = new Button
        {
            Style = (Style)Resources["StartCleanBtn"],
            HorizontalAlignment = HorizontalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Content = mockupHost,
            ToolTip = string.IsNullOrWhiteSpace(_phoneMockupTooltip) ? Loc.T("phone.openApp") : _phoneMockupTooltip,
        };
        mockupBtn.MouseEnter += (_, _) => AnimateScale(mockupScale, 1.045, 130);
        mockupBtn.MouseLeave += (_, _) => AnimateScale(mockupScale, 1.0, 140);
        string mockupUrl = string.IsNullOrWhiteSpace(_phoneMockupUrl) ? "ms-phone:" : _phoneMockupUrl;
        mockupBtn.Click += (_, _) => { CloseAnimated(); LaunchShellUri(mockupUrl); };
        PhoneConnectedHeaderHost.Children.Add(mockupBtn);

        PhoneConnectedHeaderHost.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(_phoneDeviceName) ? Loc.T("phone.openApp") : _phoneDeviceName,
            FontFamily = UiFont,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = p.PrimaryFg,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(8, 10, 8, 4),
        });

        if (_phoneStatusIcons.Count > 0 || !string.IsNullOrWhiteSpace(_phoneBatteryText))
        {
            var statusRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(4, 2, 4, 2),
            };
            foreach (var st in _phoneStatusIcons)
            {
                if (st.Icon == null) continue;
                var img = new Image
                {
                    Source = st.Icon,
                    Width = st.WidthDip,
                    Height = st.WidthDip,
                    Stretch = Stretch.Uniform,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(5, 0, 5, 0),
                    ToolTip = string.IsNullOrWhiteSpace(st.Tooltip) ? null : st.Tooltip,
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                statusRow.Children.Add(img);
            }
            if (!string.IsNullOrWhiteSpace(_phoneBatteryText))
            {
                statusRow.Children.Add(new TextBlock
                {
                    Text = _phoneBatteryText,
                    FontFamily = UiFont,
                    FontSize = 12,
                    Foreground = p.SecondaryFg,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 4, 0),
                    ToolTip = string.IsNullOrWhiteSpace(_phoneBatteryTooltip) ? null : _phoneBatteryTooltip,
                });
            }
            PhoneConnectedHeaderHost.Children.Add(statusRow);
        }

        // 2. Quick Feature Action Rows (exact Windows 11 full-width Fluent list cards)
        if (_phoneFeatures.Count > 0)
        {
            foreach (var feat in _phoneFeatures)
            {
                PhoneConnectedBody.Children.Add(BuildPhoneFeatureCard(feat));
            }
        }
        else
        {
            PhoneConnectedBody.Children.Add(BuildPhoneFallbackFeatureCard("\uE8BD", Loc.T("phone.messages"), "ms-phone:messages"));
            PhoneConnectedBody.Children.Add(BuildPhoneFallbackFeatureCard("\uE717", Loc.T("phone.calls"), "ms-phone:calling"));
            PhoneConnectedBody.Children.Add(BuildPhoneFallbackFeatureCard("\uE91B", Loc.T("phone.photos"), "ms-phone:photos"));
            PhoneConnectedBody.Children.Add(BuildPhoneFallbackFeatureCard("\uE898", Loc.T("phone.sendFiles"), "ms-phone:"));
        }

        // 3. Recent Activity Section
        PhoneConnectedBody.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(_phoneRecentHeading) ? Loc.T("phone.recentActivity") : _phoneRecentHeading,
            FontFamily = UiFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = p.PrimaryFg,
            Margin = new Thickness(6, 10, 6, 8),
        });

        if (_phoneRecentItems.Count > 0)
        {
            foreach (var item in _phoneRecentItems)
            {
                PhoneConnectedBody.Children.Add(BuildPhoneRecentCard(item));
            }
        }
        else
        {
            PhoneConnectedBody.Children.Add(new TextBlock
            {
                Text = Loc.T("phone.noRecent"),
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = p.MutedFg,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(8, 24, 8, 16),
            });
        }

        // 4. Connected Footer Bar & Inline Settings Popover
        var primary = _phonePrimaryActions.FirstOrDefault();
        PhoneOpenAppGlyph.Text = !string.IsNullOrWhiteSpace(primary?.Glyph) ? primary.Glyph : "\uE619";
        PhoneOpenAppText.Text = !string.IsNullOrWhiteSpace(primary?.Title) ? primary.Title : Loc.T("phone.openApp");
        _phoneOpenAppUrl = !string.IsNullOrWhiteSpace(primary?.Url) ? primary.Url : "ms-phone:";

        foreach (var act in _phoneSettingsActions)
        {
            string glyph = !string.IsNullOrWhiteSpace(act.Glyph) ? act.Glyph : "\uE713";
            string url = act.Url;
            AddPopoverItem(PhoneSettingsPopoverPanel, glyph, act.Title, () => LaunchShellUri(url));
        }

        if (_phoneSettingsActions.Count > 0)
        {
            PhoneSettingsPopoverPanel.Children.Add(new Border
            {
                Height = 1,
                Background = p.Divider,
                Margin = new Thickness(8, 4, 8, 4),
            });
        }

        AddPopoverItem(PhoneSettingsPopoverPanel, "\uED1A", Loc.T("phone.hidePane"), HidePhonePaneAction, closeStart: false);
    }

    private UIElement BuildPhoneFeatureCard(PhoneFeatureItem feat)
    {
        var p = Palette;
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (feat.Icon != null)
        {
            var img = new Image
            {
                Source = feat.Icon,
                Width = 16,
                Height = 16,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 13, 0),
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            row.Children.Add(img);
        }
        row.Children.Add(new TextBlock
        {
            Text = feat.Label,
            FontFamily = UiFont,
            FontSize = 12.8,
            Foreground = p.PrimaryFg,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var bd = new Border
        {
            Height = 42,
            CornerRadius = new CornerRadius(8),
            Background = p.PillBg,
            BorderThickness = new Thickness(1),
            BorderBrush = p.PillBorder,
            Margin = new Thickness(0, 0, 0, 7),
            Padding = new Thickness(14, 0, 14, 0),
            Child = row,
        };
        var btn = new Button
        {
            Style = (Style)Resources["StartCleanBtn"],
            Content = bd,
            ToolTip = string.IsNullOrWhiteSpace(feat.Tooltip) ? null : feat.Tooltip,
        };
        btn.MouseEnter += (_, _) => bd.Background = p.HoverStrongBg;
        btn.MouseLeave += (_, _) => bd.Background = p.PillBg;
        string target = string.IsNullOrWhiteSpace(feat.Url) ? "ms-phone:" : feat.Url;
        btn.Click += (_, _) => { CloseAnimated(); LaunchShellUri(target); };
        return btn;
    }

    private UIElement BuildPhoneFallbackFeatureCard(string glyph, string label, string url)
    {
        var p = Palette;
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = IconFont,
            FontSize = 15,
            Foreground = p.SecondaryFg,
            Width = 16,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 13, 0),
        });
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = UiFont,
            FontSize = 12.8,
            Foreground = p.PrimaryFg,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var bd = new Border
        {
            Height = 42,
            CornerRadius = new CornerRadius(8),
            Background = p.PillBg,
            BorderThickness = new Thickness(1),
            BorderBrush = p.PillBorder,
            Margin = new Thickness(0, 0, 0, 7),
            Padding = new Thickness(14, 0, 14, 0),
            Child = row,
        };
        var btn = new Button
        {
            Style = (Style)Resources["StartCleanBtn"],
            Content = bd,
        };
        btn.MouseEnter += (_, _) => bd.Background = p.HoverStrongBg;
        btn.MouseLeave += (_, _) => bd.Background = p.PillBg;
        btn.Click += (_, _) => { CloseAnimated(); LaunchShellUri(url); };
        return btn;
    }

    private UIElement BuildPhoneRecentCard(PhoneRecentItem item)
    {
        var p = Palette;
        var row = new DockPanel { LastChildFill = true };

        var iconBorder = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0, 0, 11, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (item.Icon != null)
        {
            var imgBrush = new ImageBrush(item.Icon) { Stretch = Stretch.UniformToFill };
            imgBrush.Freeze();
            iconBorder.Background = imgBrush;
        }
        else
        {
            iconBorder.Background = Freeze(Color.FromArgb(0x24, _accentColor.R, _accentColor.G, _accentColor.B));
            iconBorder.Child = new TextBlock
            {
                Text = "\uEA8F",
                FontFamily = IconFont,
                FontSize = 14,
                Foreground = Freeze(_accentColor),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        DockPanel.SetDock(iconBorder, Dock.Left);
        row.Children.Add(iconBorder);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock
        {
            Text = item.Title,
            FontFamily = UiFont,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = p.PrimaryFg,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (!string.IsNullOrWhiteSpace(item.Subtitle))
        {
            textStack.Children.Add(new TextBlock
            {
                Text = item.Subtitle,
                FontFamily = UiFont,
                FontSize = 11.5,
                Foreground = p.MutedFg,
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }
        row.Children.Add(textStack);

        var bd = new Border
        {
            MinHeight = 56,
            CornerRadius = new CornerRadius(8),
            Background = p.PillBg,
            BorderThickness = new Thickness(1),
            BorderBrush = p.PillBorder,
            Margin = new Thickness(0, 0, 0, 7),
            Padding = new Thickness(11, 9, 11, 9),
            Child = row,
        };

        var btn = new Button
        {
            Style = (Style)Resources["StartCleanBtn"],
            Content = bd,
        };
        if (item.Preview != null)
        {
            btn.ToolTip = BuildPhonePreviewTooltip(item.Preview);
            ToolTipService.SetInitialShowDelay(btn, 260);
            ToolTipService.SetShowDuration(btn, 15000);
        }
        else if (!string.IsNullOrWhiteSpace(item.Tooltip))
        {
            btn.ToolTip = item.Tooltip;
        }

        btn.MouseEnter += (_, _) => bd.Background = p.HoverStrongBg;
        btn.MouseLeave += (_, _) => bd.Background = p.PillBg;
        string target = string.IsNullOrWhiteSpace(item.Url) ? "ms-phone:" : item.Url;
        btn.Click += (_, _) => { CloseAnimated(); LaunchShellUri(target); };
        return btn;
    }

    private System.Windows.Controls.ToolTip BuildPhonePreviewTooltip(PhoneRecentPreview preview)
    {
        var p = Palette;
        var cardStack = new StackPanel();
        if (!string.IsNullOrWhiteSpace(preview.Heading))
        {
            cardStack.Children.Add(new TextBlock
            {
                Text = preview.Heading,
                FontFamily = UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = p.PrimaryFg,
                TextWrapping = TextWrapping.Wrap,
            });
        }
        if (!string.IsNullOrWhiteSpace(preview.Body))
        {
            string body = preview.Body.Length > 220 ? preview.Body[..219].TrimEnd() + "…" : preview.Body;
            cardStack.Children.Add(new TextBlock
            {
                Text = body,
                FontFamily = UiFont,
                FontSize = 11.8,
                Foreground = p.SecondaryFg,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 5, 0, 10),
            });
        }
        if (!string.IsNullOrWhiteSpace(preview.TimeText) || !string.IsNullOrWhiteSpace(preview.CountText))
        {
            cardStack.Children.Add(new Border
            {
                Height = 1,
                Background = p.Divider,
                Margin = new Thickness(0, 0, 0, 8),
            });
            var metaRow = new DockPanel();
            if (!string.IsNullOrWhiteSpace(preview.CountText))
            {
                var countTb = new TextBlock
                {
                    Text = preview.CountText,
                    FontFamily = UiFont,
                    FontSize = 11,
                    Foreground = p.MutedFg,
                };
                DockPanel.SetDock(countTb, Dock.Right);
                metaRow.Children.Add(countTb);
            }
            if (!string.IsNullOrWhiteSpace(preview.TimeText))
            {
                metaRow.Children.Add(new TextBlock
                {
                    Text = preview.TimeText,
                    FontFamily = UiFont,
                    FontSize = 11,
                    Foreground = p.MutedFg,
                });
            }
            cardStack.Children.Add(metaRow);
        }

        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = p.PopoverBg,
            BorderBrush = p.PopoverBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12, 14, 12),
            MaxWidth = 268,
            Child = cardStack,
        };

        return new System.Windows.Controls.ToolTip
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HasDropShadow = false,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Right,
            HorizontalOffset = 8,
            Content = card,
        };
    }

    private static PhoneCompanionSnapshot ParsePhoneCompanionSnapshot(bool isDark)
    {
        try
        {
            string jsonPath = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Packages",
                "Microsoft.YourPhone_8wekyb3d8bbwe",
                "LocalState",
                "StartMenu",
                "StartMenuCompanion.json");

            if (!File.Exists(jsonPath))
            {
                var empty = new PhoneCompanionSnapshot { MtimeUtc = DateTime.MinValue, IsDark = isDark, IsOnboarding = true };
                lock (PhoneCacheLock) { _cachedPhoneSnapshot = empty; }
                return empty;
            }

            DateTime mtime = File.GetLastWriteTimeUtc(jsonPath);
            lock (PhoneCacheLock)
            {
                if (_cachedPhoneSnapshot != null && _cachedPhoneSnapshot.MtimeUtc == mtime && _cachedPhoneSnapshot.IsDark == isDark)
                {
                    return _cachedPhoneSnapshot;
                }
            }

            var snap = new PhoneCompanionSnapshot { MtimeUtc = mtime, IsDark = isDark };

            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            var root = doc.RootElement;

            string? tag = null;
            if (root.TryGetProperty("companionProperties", out var cp)
                && cp.TryGetProperty("tag", out var tagEl)
                && tagEl.ValueKind == JsonValueKind.String)
            {
                tag = tagEl.GetString();
            }

            snap.IsOnboarding = string.Equals(tag, "stub-onboarding", StringComparison.OrdinalIgnoreCase);

            if (snap.IsOnboarding)
            {
                string? heroDataUrl = null;
                WalkOnboardingJson(root, snap, ref heroDataUrl);
                if (!string.IsNullOrEmpty(heroDataUrl))
                {
                    snap.HeroImage = DecodeDataUriBitmap(heroDataUrl);
                }
                lock (PhoneCacheLock) { _cachedPhoneSnapshot = snap; }
                return snap;
            }

            // Parse companionActions (connected footer + settings menu)
            if (root.TryGetProperty("companionActions", out var actionsEl) && actionsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var act in actionsEl.EnumerateArray())
                {
                    if (act.ValueKind != JsonValueKind.Object) continue;
                    string title = GetJsonString(act, "title");
                    string url = GetJsonString(act, "url");
                    string category = GetJsonString(act, "category");
                    string glyph = GetJsonString(act, "glyph");
                    if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(url)) continue;

                    var entry = new PhoneCompanionAction(title, url, category, glyph);
                    if (category.Equals("actions", StringComparison.OrdinalIgnoreCase))
                        snap.PrimaryActions.Add(entry);
                    else if (category.Equals("settings", StringComparison.OrdinalIgnoreCase))
                        snap.SettingsActions.Add(entry);
                }
            }

            if (root.TryGetProperty("body", out var bodyEl) && bodyEl.ValueKind == JsonValueKind.Array)
            {
                ParseConnectedBody(bodyEl, snap, isDark);
            }

            lock (PhoneCacheLock) { _cachedPhoneSnapshot = snap; }
            return snap;
        }
        catch
        {
            var fallback = new PhoneCompanionSnapshot { MtimeUtc = DateTime.MinValue, IsDark = isDark, IsOnboarding = true };
            lock (PhoneCacheLock) { _cachedPhoneSnapshot ??= fallback; return _cachedPhoneSnapshot; }
        }
    }

    private static void WalkOnboardingJson(JsonElement el, PhoneCompanionSnapshot snap, ref string? heroDataUrl)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                string type = GetJsonString(el, "type");
                if (type == "Image" && heroDataUrl == null)
                {
                    string imgUrl = GetJsonString(el, "url");
                    if (imgUrl.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    {
                        heroDataUrl = imgUrl;
                    }
                }
                else if (type == "Action.OpenUrl")
                {
                    string url = GetJsonString(el, "url");
                    if (url.Contains("devicetype=Android", StringComparison.OrdinalIgnoreCase)) snap.AndroidUrl = url;
                    else if (url.Contains("devicetype=iOS", StringComparison.OrdinalIgnoreCase)) snap.IosUrl = url;
                }
                foreach (var prop in el.EnumerateObject())
                {
                    if (prop.Name == "url" && prop.Value.ValueKind == JsonValueKind.String && prop.Value.GetString()!.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                        continue;
                    WalkOnboardingJson(prop.Value, snap, ref heroDataUrl);
                }
                break;

            case JsonValueKind.Array:
                foreach (var item in el.EnumerateArray())
                {
                    WalkOnboardingJson(item, snap, ref heroDataUrl);
                }
                break;
        }
    }

    private static void ParseConnectedBody(JsonElement bodyArray, PhoneCompanionSnapshot snap, bool isDark)
    {
        bool statusFound = false;

        foreach (var node in bodyArray.EnumerateArray())
        {
            if (node.ValueKind != JsonValueKind.Object) continue;
            string customStyle = GetJsonString(node, "customStyle");
            if (customStyle.Equals("scroll", StringComparison.OrdinalIgnoreCase))
            {
                WalkConnectedScroll(node, snap, isDark);
                continue;
            }

            if (snap.MockupLayers.Count == 0 && TryParseMockupImageSet(node, snap, isDark))
                continue;

            string type = GetJsonString(node, "type");
            if (string.IsNullOrEmpty(snap.DeviceName) && type == "TextBlock")
            {
                string txt = GetJsonString(node, "text").Trim();
                if (!string.IsNullOrEmpty(txt))
                {
                    snap.DeviceName = txt;
                    continue;
                }
            }

            if (!statusFound && type == "ColumnSet" && TryParseStatusRow(node, snap, isDark))
            {
                statusFound = true;
                continue;
            }

            // Fallback in case schema nests scroll/lists inside an outer container
            WalkConnectedScroll(node, snap, isDark);
        }
    }

    private static bool TryParseMockupImageSet(JsonElement node, PhoneCompanionSnapshot snap, bool isDark)
    {
        bool found = false;
        string parentTooltip = GetJsonString(node, "tooltip");
        string parentUrl = string.Empty;
        if (node.TryGetProperty("selectAction", out var sa) && sa.ValueKind == JsonValueKind.Object)
        {
            parentUrl = GetJsonString(sa, "url");
            if (string.IsNullOrWhiteSpace(parentTooltip)) parentTooltip = GetJsonString(sa, "title");
        }

        void Scan(JsonElement el, string curUrl, string curTooltip)
        {
            if (found) return;
            if (el.ValueKind == JsonValueKind.Object)
            {
                string nextUrl = curUrl;
                string nextTip = GetJsonString(el, "tooltip");
                if (string.IsNullOrWhiteSpace(nextTip)) nextTip = curTooltip;
                if (el.TryGetProperty("selectAction", out var sa2) && sa2.ValueKind == JsonValueKind.Object)
                {
                    string u = GetJsonString(sa2, "url");
                    if (!string.IsNullOrWhiteSpace(u)) nextUrl = u;
                    if (string.IsNullOrWhiteSpace(nextTip)) nextTip = GetJsonString(sa2, "title");
                }

                if (GetJsonString(el, "type") == "ImageSet"
                    && el.TryGetProperty("images", out var imgs)
                    && imgs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var imgEl in imgs.EnumerateArray())
                    {
                        string dataUri = GetJsonString(imgEl, "url");
                        if (!dataUri.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
                        var src = DecodeDataUriImage(dataUri, adaptMonochrome: false, isDark: isDark);
                        if (src != null) snap.MockupLayers.Add(src);
                    }
                    if (snap.MockupLayers.Count > 0)
                    {
                        if (!string.IsNullOrWhiteSpace(nextUrl)) snap.MockupUrl = nextUrl;
                        if (!string.IsNullOrWhiteSpace(nextTip)) snap.MockupTooltip = nextTip;
                        found = true;
                        return;
                    }
                }

                foreach (var prop in el.EnumerateObject())
                {
                    if (prop.Name == "url" && prop.Value.ValueKind == JsonValueKind.String && prop.Value.GetString()!.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (prop.Name == "preview") continue;
                    Scan(prop.Value, nextUrl, nextTip);
                }
            }
            else if (el.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in el.EnumerateArray()) Scan(item, curUrl, curTooltip);
            }
        }

        Scan(node, parentUrl, parentTooltip);
        return found;
    }

    private static bool TryParseStatusRow(JsonElement colSet, PhoneCompanionSnapshot snap, bool isDark)
    {
        if (!colSet.TryGetProperty("columns", out var cols) || cols.ValueKind != JsonValueKind.Array)
            return false;

        var tempIcons = new List<PhoneStatusIcon>();
        string tempText = string.Empty;
        string tempTextTip = string.Empty;

        foreach (var col in cols.EnumerateArray())
        {
            if (col.ValueKind != JsonValueKind.Object) continue;
            string colTip = GetJsonString(col, "tooltip");
            FindStatusColumnContent(col, colTip, tempIcons, ref tempText, ref tempTextTip, isDark);
        }

        if (tempIcons.Count == 0 && string.IsNullOrWhiteSpace(tempText))
            return false;

        snap.StatusIcons.AddRange(tempIcons);
        snap.BatteryText = tempText;
        snap.BatteryTooltip = tempTextTip;
        return true;
    }

    private static void FindStatusColumnContent(JsonElement el, string inheritedTip, List<PhoneStatusIcon> icons, ref string text, ref string textTip, bool isDark)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            string tip = GetJsonString(el, "tooltip");
            if (string.IsNullOrWhiteSpace(tip)) tip = inheritedTip;
            string type = GetJsonString(el, "type");

            if (type == "Image")
            {
                string dataUri = GetJsonString(el, "url");
                double w = ParsePx(GetJsonString(el, "width"), 16);
                if (dataUri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && w is >= 12 and <= 28)
                {
                    string alt = GetJsonString(el, "altText");
                    var img = DecodeDataUriImage(dataUri, adaptMonochrome: true, isDark: isDark);
                    if (img != null)
                    {
                        icons.Add(new PhoneStatusIcon(img, string.IsNullOrWhiteSpace(tip) ? alt : tip, w));
                    }
                }
                return;
            }
            if (type == "TextBlock")
            {
                string t = GetJsonString(el, "text").Trim();
                if (!string.IsNullOrEmpty(t) && string.IsNullOrEmpty(text))
                {
                    text = t;
                    textTip = tip;
                }
                return;
            }

            foreach (var prop in el.EnumerateObject())
            {
                if (prop.Name == "preview") continue;
                FindStatusColumnContent(prop.Value, tip, icons, ref text, ref textTip, isDark);
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                FindStatusColumnContent(item, inheritedTip, icons, ref text, ref textTip, isDark);
            }
        }
    }

    private static void WalkConnectedScroll(JsonElement el, PhoneCompanionSnapshot snap, bool isDark)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            string type = GetJsonString(el, "type");
            if (type == "TextBlock" && GetJsonString(el, "style").Equals("heading", StringComparison.OrdinalIgnoreCase))
            {
                string heading = GetJsonString(el, "text").Trim();
                if (!string.IsNullOrEmpty(heading) && string.IsNullOrEmpty(snap.RecentHeading))
                {
                    snap.RecentHeading = heading;
                }
                return;
            }

            if (type == "Container" && GetJsonString(el, "customStyle").Equals("list", StringComparison.OrdinalIgnoreCase))
            {
                if (el.TryGetProperty("items", out var itemsEl) && itemsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var rowEl in itemsEl.EnumerateArray())
                    {
                        if (rowEl.ValueKind == JsonValueKind.Object && GetJsonString(rowEl, "type") == "ColumnSet")
                        {
                            ParseConnectedListRow(rowEl, snap, isDark);
                        }
                    }
                }
                return;
            }

            foreach (var prop in el.EnumerateObject())
            {
                if (prop.Name == "preview") continue;
                if (prop.Name == "url" && prop.Value.ValueKind == JsonValueKind.String && prop.Value.GetString()!.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    continue;
                WalkConnectedScroll(prop.Value, snap, isDark);
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                WalkConnectedScroll(item, snap, isDark);
            }
        }
    }

    private static void ParseConnectedListRow(JsonElement rowEl, PhoneCompanionSnapshot snap, bool isDark)
    {
        string url = string.Empty;
        string tooltip = GetJsonString(rowEl, "tooltip");
        if (rowEl.TryGetProperty("selectAction", out var sa) && sa.ValueKind == JsonValueKind.Object)
        {
            url = GetJsonString(sa, "url");
            if (string.IsNullOrWhiteSpace(tooltip)) tooltip = GetJsonString(sa, "title");
        }

        string? imgDataUri = null;
        double imgWidthPx = 0;
        var rowTexts = new List<string>();
        bool hasPreview = rowEl.TryGetProperty("preview", out var previewEl) && previewEl.ValueKind == JsonValueKind.Object;

        void ExtractRowContent(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                string t = GetJsonString(node, "type");
                if (t == "Image" && imgDataUri == null)
                {
                    string u = GetJsonString(node, "url");
                    if (u.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    {
                        imgDataUri = u;
                        imgWidthPx = ParsePx(GetJsonString(node, "width"), 16);
                    }
                    return;
                }
                if (t == "TextBlock")
                {
                    string txt = GetJsonString(node, "text").Trim();
                    if (!string.IsNullOrEmpty(txt)) rowTexts.Add(txt);
                    return;
                }
                foreach (var prop in node.EnumerateObject())
                {
                    if (prop.Name == "preview") continue;
                    ExtractRowContent(prop.Value);
                }
            }
            else if (node.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in node.EnumerateArray()) ExtractRowContent(child);
            }
        }

        ExtractRowContent(rowEl);
        if (rowTexts.Count == 0) return;

        bool isRecent = hasPreview
            || rowTexts.Count >= 2
            || imgWidthPx >= 28
            || url.Contains("recent_", StringComparison.OrdinalIgnoreCase)
            || url.Contains("phonenotifications", StringComparison.OrdinalIgnoreCase);

        if (isRecent)
        {
            ImageSource? icon = !string.IsNullOrEmpty(imgDataUri)
                ? DecodeDataUriImage(imgDataUri, adaptMonochrome: false, isDark: isDark)
                : null;
            string subtitle = rowTexts.Count >= 2 ? rowTexts[1] : string.Empty;
            PhoneRecentPreview? preview = hasPreview ? ParseRecentPreview(previewEl) : null;
            snap.RecentItems.Add(new PhoneRecentItem(icon, rowTexts[0], subtitle, tooltip, url, preview));
        }
        else
        {
            ImageSource? icon = !string.IsNullOrEmpty(imgDataUri)
                ? DecodeDataUriImage(imgDataUri, adaptMonochrome: true, isDark: isDark)
                : null;
            snap.Features.Add(new PhoneFeatureItem(icon, rowTexts[0], tooltip, url));
        }
    }

    private static PhoneRecentPreview? ParseRecentPreview(JsonElement previewEl)
    {
        string heading = string.Empty;
        string body = string.Empty;
        string timeText = string.Empty;
        string countText = string.Empty;
        bool pastSeparator = false;

        void Walk(JsonElement el)
        {
            if (el.ValueKind == JsonValueKind.Object)
            {
                if (el.TryGetProperty("separator", out var sepEl) && sepEl.ValueKind == JsonValueKind.True)
                {
                    pastSeparator = true;
                }

                if (GetJsonString(el, "type") == "TextBlock")
                {
                    string txt = GetJsonString(el, "text").Trim();
                    string style = GetJsonString(el, "customStyle");
                    string hAlign = GetJsonString(el, "horizontalAlignment");
                    if (!string.IsNullOrEmpty(txt))
                    {
                        if (!pastSeparator)
                        {
                            if (style.Equals("previewHeading", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(heading))
                                heading = txt;
                            else if (style.Equals("previewBody", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(body))
                                body = txt;
                            else if (string.IsNullOrEmpty(heading))
                                heading = txt;
                            else if (string.IsNullOrEmpty(body))
                                body = txt;
                        }
                        else
                        {
                            if (hAlign.Equals("Right", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(countText))
                                countText = txt;
                            else if (string.IsNullOrEmpty(timeText))
                                timeText = txt;
                            else if (string.IsNullOrEmpty(countText))
                                countText = txt;
                        }
                    }
                    return;
                }

                foreach (var prop in el.EnumerateObject())
                {
                    Walk(prop.Value);
                }
            }
            else if (el.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in el.EnumerateArray()) Walk(item);
            }
        }

        Walk(previewEl);
        if (string.IsNullOrEmpty(heading) && string.IsNullOrEmpty(body)) return null;
        return new PhoneRecentPreview(heading, body, timeText, countText);
    }

    private static string GetJsonString(JsonElement el, string propName)
    {
        if (el.TryGetProperty(propName, out var prop) && prop.ValueKind == JsonValueKind.String)
            return prop.GetString() ?? string.Empty;
        return string.Empty;
    }

    private static double ParsePx(string raw, double fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        string cleaned = raw.Trim();
        if (cleaned.EndsWith("px", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned[..^2];
        return double.TryParse(cleaned, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double val)
            ? val
            : fallback;
    }

    private static BitmapImage? DecodeDataUriBitmap(string dataUri)
    {
        try
        {
            int comma = dataUri.IndexOf(',');
            if (comma < 0) return null;
            byte[] bytes = Convert.FromBase64String(dataUri[(comma + 1)..]);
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
            return null;
        }
    }

    private static ImageSource? DecodeDataUriImage(string dataUri, bool adaptMonochrome, bool isDark)
    {
        var bmp = DecodeDataUriBitmap(dataUri);
        if (bmp == null) return null;
        if (!adaptMonochrome || bmp.PixelWidth > 48 || bmp.PixelHeight > 48) return bmp;

        try
        {
            var bgra = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth;
            int h = bgra.PixelHeight;
            int stride = w * 4;
            byte[] pixels = new byte[stride * h];
            bgra.CopyPixels(pixels, stride, 0);

            long sumLum = 0;
            long sumChroma = 0;
            int opaqueCount = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                byte a = pixels[i + 3];
                if (a <= 40) continue;
                byte b = pixels[i];
                byte g = pixels[i + 1];
                byte r = pixels[i + 2];
                int maxC = Math.Max(r, Math.Max(g, b));
                int minC = Math.Min(r, Math.Min(g, b));
                sumChroma += (maxC - minC);
                sumLum += (r * 299 + g * 587 + b * 114) / 1000;
                opaqueCount++;
            }

            if (opaqueCount == 0) return bmp;
            double avgChroma = sumChroma / (double)opaqueCount;
            double avgLum = sumLum / (double)opaqueCount;
            if (avgChroma >= 28) return bmp;

            bool recolorToDark = !isDark && avgLum > 175;
            bool recolorToLight = isDark && avgLum < 85;
            if (!recolorToDark && !recolorToLight) return bmp;

            byte tr = recolorToDark ? (byte)0x1A : (byte)0xF2;
            byte tg = recolorToDark ? (byte)0x1C : (byte)0xF2;
            byte tb = recolorToDark ? (byte)0x20 : (byte)0xF2;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 3] == 0) continue;
                pixels[i] = tb;
                pixels[i + 1] = tg;
                pixels[i + 2] = tr;
            }

            var recolored = BitmapSource.Create(w, h, bmp.DpiX, bmp.DpiY, PixelFormats.Bgra32, null, pixels, stride);
            recolored.Freeze();
            return recolored;
        }
        catch
        {
            return bmp;
        }
    }

    private void PhoneOpenAppBtn_Click(object sender, RoutedEventArgs e)
    {
        CloseAnimated();
        LaunchShellUri(string.IsNullOrWhiteSpace(_phoneOpenAppUrl) ? "ms-phone:" : _phoneOpenAppUrl);
    }

    private void PhoneSettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        bool wasVisible = PhoneSettingsPopover.Visibility == Visibility.Visible;
        ClosePopovers();
        if (!wasVisible)
        {
            PhonePopoverBackdrop.Visibility = Visibility.Visible;
            PhoneSettingsPopover.Visibility = Visibility.Visible;
        }
    }

    private void HidePhonePaneBtn_Click(object sender, RoutedEventArgs e) => HidePhonePaneAction();

    private void HidePhonePaneAction()
    {
        ClosePopovers();
        _controller.SetShowPhoneCompanion(false);
        SpringMotion.AnimateFrom(this, "phone-op", PhoneCompanionFrame.Opacity, 0.0, SpringPreset.QuickExit with { Precision = 0.02 }, v =>
        {
            PhoneCompanionFrame.Opacity = Math.Clamp(v, 0.0, 1.0);
        }, () =>
        {
            PhoneCompanionFrame.Visibility = Visibility.Collapsed;
            PositionAnchoredToDock();
        });
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSearchEvent) return;
        string q = SearchBox.Text ?? string.Empty;
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchBtn.Visibility = string.IsNullOrEmpty(q) ? Visibility.Collapsed : Visibility.Visible;

        if (!string.IsNullOrWhiteSpace(q) && _controller.PinnedStore.Settings.LauncherEnabled)
        {
            _suppressSearchEvent = true;
            SearchBox.Text = string.Empty;
            _suppressSearchEvent = false;
            SearchPlaceholder.Visibility = Visibility.Visible;
            ClearSearchBtn.Visibility = Visibility.Collapsed;
            _controller.HandoffStartMenuToLauncher(q);
            return;
        }

        if (string.IsNullOrWhiteSpace(q))
        {
            SwitchMode(StartMode.Home);
        }
        else
        {
            SwitchMode(StartMode.Search);
            RebuildSearchResults(q);
        }
    }

    private void ClearSearchBtn_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        SearchBox.Focus();
    }

    private void AllAppsBtn_Click(object sender, RoutedEventArgs e) => SwitchMode(StartMode.AllApps);
    private void MoreRecentBtn_Click(object sender, RoutedEventArgs e) => SwitchMode(StartMode.MoreRecent);
    private void BackHomeBtn_Click(object sender, RoutedEventArgs e) => SwitchMode(StartMode.Home);

    private void HomeLayer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        int totalPages = Math.Max(1, (int)Math.Ceiling(_pinnedAll.Count / (double)PinnedPerPage));
        if (totalPages <= 1) return;

        int next = _pinnedPage + (e.Delta < 0 ? 1 : -1);
        next = Math.Clamp(next, 0, totalPages - 1);
        if (next != _pinnedPage)
        {
            _pinnedPage = next;
            RenderPinnedPage(totalPages);
            e.Handled = true;
        }
    }

    private void ExplorerBtn_Click(object sender, RoutedEventArgs e)
    {
        CloseAnimated();
        _controller.FocusHandoff.ExpectLaunch("explorer.exe", Loc.T("system.fileExplorer"));
        RunShellCommand("explorer.exe", string.Empty);
    }

    private void SettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        CloseAnimated();
        _controller.FocusHandoff.ExpectLaunch("ms-settings:", Loc.T("common.settings"), "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel");
        LaunchShellUri("ms-settings:");
    }

    private void UserProfileBtn_Click(object sender, RoutedEventArgs e)
    {
        bool wasVisible = ProfilePopover.Visibility == Visibility.Visible;
        ClosePopovers();
        if (!wasVisible)
        {
            PopoverBackdrop.Visibility = Visibility.Visible;
            ProfilePopover.Visibility = Visibility.Visible;
        }
    }

    private void PowerBtn_Click(object sender, RoutedEventArgs e)
    {
        bool wasVisible = PowerPopover.Visibility == Visibility.Visible;
        ClosePopovers();
        if (!wasVisible)
        {
            PopoverBackdrop.Visibility = Visibility.Visible;
            PowerPopover.Visibility = Visibility.Visible;
        }
    }

    private void PopoverBackdrop_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ClosePopovers();
    }

    private void LetterJumpOverlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        HideLetterJumpOverlay();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (PopoverBackdrop.Visibility == Visibility.Visible || PhonePopoverBackdrop.Visibility == Visibility.Visible)
            {
                ClosePopovers();
                return;
            }
            if (_letterJumpOpen)
            {
                HideLetterJumpOverlay();
                return;
            }
            if (!string.IsNullOrEmpty(SearchBox.Text))
            {
                SearchBox.Text = string.Empty;
                return;
            }
            if (_mode != StartMode.Home)
            {
                SwitchMode(StartMode.Home);
                return;
            }
            CloseAnimated();
            return;
        }

        if (_mode == StartMode.Search && _searchResults.Count > 0)
        {
            if (e.Key == Key.Down)
            {
                e.Handled = true;
                _searchSelectedIndex = (_searchSelectedIndex + 1) % _searchResults.Count;
                UpdateSearchSelection(animate: true);
                return;
            }
            if (e.Key == Key.Up)
            {
                e.Handled = true;
                _searchSelectedIndex = (_searchSelectedIndex - 1 + _searchResults.Count) % _searchResults.Count;
                UpdateSearchSelection(animate: true);
                return;
            }
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                bool admin = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift);
                var chosen = _searchResults[_searchSelectedIndex];
                if (admin && chosen.Kind == LauncherItemKind.App)
                {
                    CloseAnimated();
                    LaunchEntryProcess(chosen, runAsAdmin: true);
                }
                else
                {
                    ExecutePrimaryAction(chosen);
                }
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
}
