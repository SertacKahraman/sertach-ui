using System.Diagnostics;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SertachUI.Models;
using SertachUI.Native;
using SertachUI.Windows;

namespace SertachUI.Services;

/// <summary>
/// Central coordinator shared by NativeTopBarWindow, NativeDockWindow, and DesktopSurfaceWindow.
/// 100% pure native WPF — zero WebView2 / Chromium / JSON bridge overhead.
/// </summary>
internal sealed class ShellController : IDisposable
{
    public const uint DarkAcrylicAbgr = 0x7420120B;
    public const uint LightAcrylicAbgr = 0x9AFBF7F3;

    private static readonly string[] DefaultStarterWidgets =
    {
        "calendar",
        "weather",
        "flip-clock",
        "system-graphs",
        "sticky-note",
    };

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _statusPollTimer;
    private readonly DispatcherTimer _luminanceTimer;
    private readonly DispatcherTimer _intelliHideTimer;
    private readonly DispatcherTimer _dockHwndHideDelayTimer;
    private readonly DispatcherTimer _startupTrimTimer;
    private readonly Action _requestShutdown;
    private readonly Action _requestRestart;
    private readonly List<Action> _surfaceRefreshers = new();
    private readonly List<Action> _barRepositioners = new();
    private readonly List<Action<bool>> _fullscreenHandlers = new();

    private SettingsWindow? _settingsWindow;
    private bool _isDockDragging;
    private Action<IReadOnlyList<string>>? _beginDesktopDragTrack;
    private Action? _stopDesktopDragTrack;
    private Action<IReadOnlyList<string>>? _executeDesktopNativeDrag;
    private IntPtr _topBarHwnd;
    private string _lastSystemFingerprint = string.Empty;
    private List<BitmapSource> _cachedWidgetPhotos = new();
    private int _photoLoadGeneration;
    private bool _wasFullscreen;

    private Action<bool>? _setBottomDockVisibility;
    private Action<bool>? _setBottomDockAppBarReserve;
    private Action<bool, bool>? _applyStatusBarEdge;
    private Action<bool, bool>? _applyDockEdge;
    private Action<double?>? _setDockCustomWidth;
    private Func<Win32Native.RECT>? _topBoundsProvider;
    private Func<Win32Native.RECT>? _bottomBoundsProvider;
    private Func<double>? _topBarBottomDipProvider;
    private Func<double>? _bottomBarTopDipProvider;
    private bool _isFullscreen;
    private int _fullscreenTickCounter;
    private bool _dockHidden;
    private DateTime? _pendingHideSinceUtc;
    private DateTime _lastOverlapCheckUtc = DateTime.MinValue;
    private bool _cachedWindowOverlapsDock;
    private bool _disposed;

    public TaskbarGuard TaskbarGuard { get; }
    public DesktopGuard DesktopGuard { get; }
    public PinnedAppsStore PinnedStore { get; }
    public MonitorService Monitors { get; }
    public WindowTrackerService WindowTracker { get; }
    public DesktopItemsService DesktopItems { get; }
    public TrayAppsService TrayApps { get; }
    public ShellContextMenuService ShellContextMenu { get; }
    public SystemStatusService SystemStatus { get; }
    public MediaSessionService MediaSession { get; }
    public IslandEventMonitor IslandEvents { get; }
    public DownloadTrackerService DownloadTracker { get; }
    public IslandTimerService IslandTimer { get; }
    public OtpCodeService OtpCodes { get; }
    public NotificationCenterService Notifications { get; }
    public AltTabHookService AltTabHook { get; }
    public LauncherIndexService LauncherIndex { get; }
    public WidgetDataStore WidgetData { get; }
    public WeatherService Weather { get; }
    public CurrencyService Currency { get; }
    public BackdropLuminanceService TopLuminance { get; } = new();
    public BackdropLuminanceService BottomLuminance { get; } = new();
    public WindowWorkAreaGuard WorkAreaGuard { get; }
    private TooltipHudWindow? _tooltipHud;
    private DockPreviewWindow? _dockPreview;
    private FlyoutMenuWindow? _flyoutMenu;
    private StatusFlyoutWindow? _statusFlyout;
    private AltTabWindow? _altTabWindow;
    private LauncherWindow? _launcherWindow;
    private StartMenuWindow? _startMenuWindow;
    private Action<bool>? _setLauncherHotkeyHandler;

    public TooltipHudWindow TooltipHud => GetTooltipHud();
    public DockPreviewWindow DockPreview => GetDockPreview();
    public FlyoutMenuWindow FlyoutMenu => GetFlyoutMenu();
    public StatusFlyoutWindow StatusFlyout => GetStatusFlyout();

    private TooltipHudWindow GetTooltipHud()
    {
        if (_tooltipHud == null)
        {
            _tooltipHud = new TooltipHudWindow();
            _tooltipHud.WindowActivateRequested += hwnd => WindowTracker.ActivateWindow(hwnd);
            _tooltipHud.WindowCloseRequested += hwnd => WindowTracker.CloseWindow(hwnd);
        }
        return _tooltipHud;
    }

    private DockPreviewWindow GetDockPreview()
    {
        if (_dockPreview == null)
        {
            _dockPreview = new DockPreviewWindow();
            _dockPreview.WindowActivateRequested += hwnd => WindowTracker.ActivateWindow(hwnd);
            _dockPreview.WindowCloseRequested += hwnd => WindowTracker.CloseWindow(hwnd);
        }
        return _dockPreview;
    }

    private FlyoutMenuWindow GetFlyoutMenu()
    {
        if (_flyoutMenu == null)
        {
            _flyoutMenu = new FlyoutMenuWindow();
            _flyoutMenu.ShouldDeferDeactivateClose = () =>
                Win32Native.GetCursorPos(out var pt) && IsPointInsideStatusBar(pt);
        }
        return _flyoutMenu;
    }

    private StatusFlyoutWindow GetStatusFlyout()
    {
        _statusFlyout ??= new StatusFlyoutWindow(this);
        return _statusFlyout;
    }

    private AltTabWindow GetAltTabWindow()
    {
        if (_altTabWindow == null)
        {
            _altTabWindow = new AltTabWindow(this, AltTabHook);
            _altTabWindow.WindowActivateRequested += hwnd => WindowTracker.ActivateWindow(hwnd);
            _altTabWindow.WindowCloseRequested += hwnd => WindowTracker.CloseWindow(hwnd);
        }
        return _altTabWindow;
    }

    private LauncherWindow GetLauncherWindow()
    {
        _launcherWindow ??= new LauncherWindow(this);
        return _launcherWindow;
    }

    private StartMenuWindow GetStartMenuWindow()
    {
        _startMenuWindow ??= new StartMenuWindow(this);
        return _startMenuWindow;
    }

    public void RegisterLauncherHotkeyHandler(Action<bool> handler) => _setLauncherHotkeyHandler = handler;

    public void ToggleSpotlightLauncher(bool fromBarClick = false)
    {
        if (_disposed) return;
        _tooltipHud?.HideImmediate();
        _dockPreview?.HideImmediate();
        _flyoutMenu?.Hide();
        _statusFlyout?.CloseFlyout(immediate: true);
        _altTabWindow?.ForceHideImmediate();
        if (_startMenuWindow is { IsOpenOrVisible: true })
        {
            _startMenuWindow.DismissForHandoff();
            GetLauncherWindow().OpenFromStartMenuSwitch();
            return;
        }
        if (_startMenuWindow is { IsVisible: true }) _startMenuWindow.DismissForHandoff();
        GetLauncherWindow().Toggle(fromBarClick);
    }

    public void ToggleStartMenu(bool fromBarClick = false)
    {
        if (_disposed) return;
        _tooltipHud?.HideImmediate();
        _dockPreview?.HideImmediate();
        _flyoutMenu?.Hide();
        _statusFlyout?.CloseFlyout(immediate: true);
        _altTabWindow?.ForceHideImmediate();
        if (_launcherWindow is { IsOpenOrVisible: true })
        {
            _launcherWindow.DismissForStartMenuHandoff();
            GetStartMenuWindow().OpenFromLauncherHandoff();
            return;
        }
        if (_launcherWindow is { IsVisible: true }) _launcherWindow.DismissForStartMenuHandoff();
        GetStartMenuWindow().Toggle(fromBarClick);
    }

    public void HandoffStartMenuToLauncher(string initialQuery)
    {
        if (_disposed) return;
        _tooltipHud?.HideImmediate();
        _dockPreview?.HideImmediate();
        _flyoutMenu?.Hide();
        _statusFlyout?.CloseFlyout(immediate: true);
        _altTabWindow?.ForceHideImmediate();
        _startMenuWindow?.DismissForHandoff();
        GetLauncherWindow().OpenFromStartMenuHandoff(initialQuery);
    }

    public void HandoffLauncherBackToStartMenu()
    {
        if (_disposed) return;
        _tooltipHud?.HideImmediate();
        _dockPreview?.HideImmediate();
        _flyoutMenu?.Hide();
        _statusFlyout?.CloseFlyout(immediate: true);
        _altTabWindow?.ForceHideImmediate();
        _launcherWindow?.DismissForStartMenuHandoff();
        GetStartMenuWindow().OpenFromLauncherHandoff();
    }
    public NativeFlyoutPositioner NativeFlyouts { get; }
    public DynamicIslandWindow DynamicIsland { get; }
    public bool UseDevServer { get; }
    public bool IsDockHidden => _dockHidden;
    public SystemStatusDto LastSystemStatus { get; private set; } = new();
    public IReadOnlyList<BitmapSource> CachedWidgetPhotos => _cachedWidgetPhotos;

    public event Action? NativeTopBarStateChanged;
    public event Action? NativeDockStateChanged;
    public event Action? NativeDesktopStateChanged;
    public event Action? NativeDesktopItemsChanged;
    public event Action? NativeDesktopSystemChanged;
    public event Action? NativeDesktopMediaChanged;
    public event Action<TimerActivitySnapshot>? NativeDesktopTimerChanged;
    public event Action? NativeDesktopPhotosChanged;
    public event Action<string>? NativeDesktopRenameRequested;
    public event Action? NativeDesktopRefreshPulseRequested;
    public event Action? NativeOpenWidgetGalleryRequested;

    public ShellController(
        Dispatcher dispatcher,
        bool useDevServer,
        Action requestShutdown,
        Action requestRestart)
    {
        _dispatcher = dispatcher;
        UseDevServer = useDevServer;
        _requestShutdown = requestShutdown;
        _requestRestart = requestRestart;

        TaskbarGuard = new TaskbarGuard();
        DesktopGuard = new DesktopGuard();
        WorkAreaGuard = new WindowWorkAreaGuard(
            dispatcher,
            GetReservedWorkAreaBounds,
            () => _isFullscreen);
        PinnedStore = new PinnedAppsStore();
        EnsureActiveWidgetsInitialized();
        Monitors = new MonitorService(dispatcher, PinnedStore.Settings.TargetMonitorDevice);
        Monitors.DisplayConfigurationChanged += HandleDisplayConfigurationChanged;
        Loc.Initialize(PinnedStore.Settings.Language);

        WidgetData = new WidgetDataStore();
        Weather = new WeatherService(dispatcher);
        Currency = new CurrencyService(dispatcher);

        var sharedIcons = new IconExtractor();
        WindowTracker = new WindowTrackerService(PinnedStore, sharedIcons, dispatcher);
        DesktopItems = new DesktopItemsService(dispatcher, sharedIcons);
        TrayApps = new TrayAppsService(sharedIcons);
        ShellContextMenu = new ShellContextMenuService(dispatcher);
        SystemStatus = new SystemStatusService();

        ShellContextMenu.RenameVerbRequested += path => NativeDesktopRenameRequested?.Invoke(path);
        ShellContextMenu.ToggleDockPinRequested += path => WindowTracker.TogglePinFromFilePath(path);
        ShellContextMenu.BackgroundActionRequested += action =>
        {
            switch (action)
            {
                case "toggleIcons":
                    PinnedStore.Settings.ShowDesktopIcons = !PinnedStore.Settings.ShowDesktopIcons;
                    PinnedStore.SaveSettings();
                    BroadcastUiState();
                    break;
                case "toggleWidgets":
                    PinnedStore.Settings.ShowDesktopWidgets = !PinnedStore.Settings.ShowDesktopWidgets;
                    PinnedStore.SaveSettings();
                    BroadcastUiState();
                    break;
                case "sort:name":
                    DesktopItems.SortDesktop("name");
                    break;
                case "sort:kind":
                    DesktopItems.SortDesktop("kind");
                    break;
                case "sort:date":
                    DesktopItems.SortDesktop("date");
                    break;
                case "refresh":
                    RefreshDesktopFull();
                    break;
                case "toggleInverted":
                    ToggleInvertedLayout();
                    break;
                case "openWidgetGallery":
                    OpenWidgetGallery();
                    break;
            }
        };
        ShellContextMenu.CommandInvoked += () =>
        {
            _dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(350);
                DesktopItems.RefreshNow();
                await Task.Delay(800);
                DesktopItems.RefreshNow();
            });
        };

        MediaSession = new MediaSessionService(dispatcher);
        IslandEvents = new IslandEventMonitor(dispatcher, SystemStatus, PinnedStore.Settings);
        DownloadTracker = new DownloadTrackerService(dispatcher);
        IslandTimer = new IslandTimerService(dispatcher);
        OtpCodes = new OtpCodeService(dispatcher);
        Notifications = new NotificationCenterService();
        Notifications.Changed += () => BroadcastUiState();
        AltTabHook = new AltTabHookService(dispatcher);
        LauncherIndex = new LauncherIndexService();
        AltTabHook.TabPressed += reverse => GetAltTabWindow().OpenOrStep(reverse);
        AltTabHook.AltReleased += () => _altTabWindow?.HandleAltReleased();
        AltTabHook.StepRequested += delta => _altTabWindow?.StepSelection(delta);
        AltTabHook.CloseSelectedRequested += () => _altTabWindow?.CloseSelectedWindow();
        AltTabHook.CommitRequested += () => _altTabWindow?.CommitAndClose();
        AltTabHook.CancelRequested += () => _altTabWindow?.CancelAndClose();
        AltTabHook.SearchTriggerRequested += vk => _altTabWindow?.EnterSearchModeFromKey(vk);
        AltTabHook.WinKeyPressed += () => ToggleStartMenu(fromBarClick: false);

        NativeFlyouts = new NativeFlyoutPositioner();
        WindowTracker.StartMenuOpened += hwnd => NativeFlyouts.NotifyStartMenuOpened(hwnd);
        WindowTracker.StartMenuClosed += () => NativeFlyouts.NotifyStartMenuClosed();
        DynamicIsland = new DynamicIslandWindow();

        DynamicIsland.PlayPauseRequested += () => _ = MediaSession.TogglePlayPauseAsync();
        DynamicIsland.NextRequested += () => _ = MediaSession.SkipNextAsync();
        DynamicIsland.PreviousRequested += () => _ = MediaSession.SkipPreviousAsync();
        DynamicIsland.SeekRequested += seconds => _ = MediaSession.SeekToSecondsAsync(seconds);
        DynamicIsland.FocusSourceAppRequested += () =>
        {
            if (WindowTracker.TryFocusMediaSourceWindow(
                MediaSession.CurrentSourceAppUserModelId,
                MediaSession.Current.SourceApp,
                MediaSession.Current.Title))
            {
                DynamicIsland.Collapse();
            }
        };
        DynamicIsland.ExpandedStateChanged += _ => BroadcastUiState();
        DynamicIsland.TimerTogglePauseRequested += () => IslandTimer.TogglePause();
        DynamicIsland.TimerAddMinutesRequested += mins => IslandTimer.AddMinutes(mins);
        DynamicIsland.TimerCancelRequested += () => IslandTimer.Cancel();
        DynamicIsland.TimerDismissAlertRequested += () => IslandTimer.DismissFinishedAlert();
        DynamicIsland.OpenDownloadsFolderRequested += () => LaunchShellUri(DownloadTracker.DownloadsDirectory);
        DynamicIsland.OtpCopied += code => OtpCodes.MarkSelfCopiedCode(code);
        IslandEvents.ClipboardTextInterceptor = text => OtpCodes.TryHandleClipboardText(text);
        OtpCodes.ToastCaptured += (app, title, body) =>
        {
            if (_disposed) return;
            bool calOpen = _statusFlyout is { IsVisible: true, CurrentMode: StatusFlyoutMode.Calendar };
            Notifications.AddNotification(app, title, body, isPanelOpen: calOpen);
        };
        OtpCodes.OtpDetected += evt =>
        {
            if (_disposed || _isFullscreen || !PinnedStore.Settings.IslandLiveOtp || Notifications.DoNotDisturb) return;
            DynamicIsland.ShowOtpCode(evt);
        };

        WindowTracker.AppsChanged += () =>
        {
            BroadcastApps();
            CheckFullscreenStateNow();
            TickIntelliHide(forceOverlapRefresh: true);
            if (!_isFullscreen && UsesAdaptiveLuminance() && SampleLuminanceIfChanged())
            {
                BroadcastUiState();
            }
        };
        DesktopItems.ItemsChanged += () =>
        {
            if (!_disposed) NativeDesktopItemsChanged?.Invoke();
        };
        MediaSession.MediaChanged += () =>
        {
            DynamicIsland.UpdateMedia(
                MediaSession.Current,
                MediaSession.CurrentThumbnailPngBytes,
                MediaSession.CurrentSiteIconPngBytes);
            if (IsWidgetActive("now-playing"))
            {
                NativeDesktopMediaChanged?.Invoke();
            }
        };
        IslandEvents.HudRequested += hud =>
        {
            if (_disposed || _isFullscreen || Notifications.DoNotDisturb) return;
            if (_statusFlyout is { IsVisible: true } && hud.Kind is IslandHudKind.Volume or IslandHudKind.Brightness)
            {
                return;
            }
            DynamicIsland.ShowHud(hud);
            if (hud.Kind is IslandHudKind.Volume
                or IslandHudKind.BatteryCharging
                or IslandHudKind.BatteryDischarging
                or IslandHudKind.BatteryFull
                or IslandHudKind.WifiConnected
                or IslandHudKind.WifiDisconnected)
            {
                BroadcastSystemIfChanged(force: true);
            }
        };
        DownloadTracker.ActiveDownloadChanged += snap =>
        {
            if (!_disposed) DynamicIsland.UpdateDownloadActivity(snap);
        };
        DownloadTracker.DownloadCompleted += (finalPath, fileName, totalBytes) =>
        {
            if (_disposed || _isFullscreen || !PinnedStore.Settings.IslandLiveDownloads) return;
            DynamicIsland.ShowDownloadCompletedHud(finalPath, fileName, totalBytes);
        };
        IslandTimer.TimerChanged += snap =>
        {
            if (_disposed) return;
            DynamicIsland.UpdateTimerActivity(snap);
            NativeDesktopTimerChanged?.Invoke(snap);
        };

        _statusPollTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(2500),
        };
        _statusPollTimer.Tick += (_, _) =>
        {
            if (_disposed) return;
            CheckFullscreenStateNow();
            if (DynamicIsland.IsExpanded) MediaSession.RefreshTimelineOnly();
            BroadcastSystemIfChanged();
        };

        _luminanceTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(1400),
        };
        _luminanceTimer.Tick += (_, _) =>
        {
            if (_disposed || _isFullscreen || !UsesAdaptiveLuminance()) return;
            if (SampleLuminanceIfChanged()) BroadcastUiState();
        };

        _dockHwndHideDelayTimer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(210),
        };
        _dockHwndHideDelayTimer.Tick += (_, _) =>
        {
            _dockHwndHideDelayTimer.Stop();
            if (_dockHidden && !_disposed) _setBottomDockVisibility?.Invoke(false);
        };

        _startupTrimTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromSeconds(5),
        };
        _startupTrimTimer.Tick += (_, _) =>
        {
            _startupTrimTimer.Stop();
            if (!_disposed) TrimHostWorkingSet();
        };

        _intelliHideTimer = new DispatcherTimer(DispatcherPriority.Input, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(200),
        };
        _intelliHideTimer.Tick += (_, _) =>
        {
            if (++_fullscreenTickCounter % 3 == 0) CheckFullscreenStateNow();
            TickIntelliHide();
        };
    }

    public void RegisterBar(
        AppBarDockEdge edge,
        IntPtr hwnd,
        Action refreshSurface,
        Action repositionBar,
        Action<bool> setFullscreenHidden,
        Action<bool> setVisibility,
        Action<bool> setAppBarReserve,
        Action<bool, bool> applyInvertedEdge,
        Action<double?> setCustomWidth,
        Func<Win32Native.RECT> boundsProvider,
        Func<double> anchorEdgeDipProvider,
        Func<double> windowLeftDipProvider)
    {
        _ = windowLeftDipProvider;
        _surfaceRefreshers.Add(refreshSurface);
        _barRepositioners.Add(repositionBar);
        _fullscreenHandlers.Add(setFullscreenHidden);

        if (edge == AppBarDockEdge.Top)
        {
            _topBarHwnd = hwnd;
            _applyStatusBarEdge = applyInvertedEdge;
            _topBoundsProvider = boundsProvider;
            _topBarBottomDipProvider = anchorEdgeDipProvider;
        }
        else
        {
            _applyDockEdge = applyInvertedEdge;
            _setDockCustomWidth = setCustomWidth;
            _setBottomDockVisibility = setVisibility;
            _setBottomDockAppBarReserve = setAppBarReserve;
            _bottomBoundsProvider = boundsProvider;
            _bottomBarTopDipProvider = anchorEdgeDipProvider;
        }
    }

    public void RegisterDesktopSurface(
        Action reposition,
        Action<IReadOnlyList<string>> beginDragTrack,
        Action stopDragTrack,
        Action<IReadOnlyList<string>> executeNativeDrag,
        Action<bool>? setFullscreenPaused = null)
    {
        _beginDesktopDragTrack = beginDragTrack;
        _stopDesktopDragTrack = stopDragTrack;
        _executeDesktopNativeDrag = executeNativeDrag;
        _surfaceRefreshers.Add(reposition);
        if (setFullscreenPaused != null) _fullscreenHandlers.Add(setFullscreenPaused);
    }

    public void StartTracking()
    {
        Monitors.Start();
        TaskbarGuard.HideTaskbar();
        DesktopGuard.HideNativeDesktopIcons();
        DynamicIsland.SetInverted(PinnedStore.Settings.InvertedLayout);
        DynamicIsland.ShowAnchored();
        WindowTracker.Start();
        UpdateDockWindowWidth();
        WorkAreaGuard.Start();
        DesktopItems.Start();
        _ = MediaSession.StartAsync();
        IslandEvents.Start();
        DownloadTracker.Start(PinnedStore.Settings.IslandLiveDownloads);
        OtpCodes.Start(PinnedStore.Settings.IslandLiveOtp);
        AltTabHook.SetAltTabEnabled(PinnedStore.Settings.AltTabEnabled);
        AltTabHook.SetWinKeyEnabled(PinnedStore.Settings.CustomStartMenuEnabled);
        if (PinnedStore.Settings.AltTabEnabled)
        {
            _dispatcher.BeginInvoke(() =>
            {
                if (!_disposed && PinnedStore.Settings.AltTabEnabled) _ = GetAltTabWindow();
            }, DispatcherPriority.ApplicationIdle);
        }
        LauncherIndex.WarmUpAsync(PinnedStore);
        if (PinnedStore.Settings.LauncherEnabled)
        {
            _dispatcher.BeginInvoke(() =>
            {
                if (!_disposed && PinnedStore.Settings.LauncherEnabled) _ = GetLauncherWindow();
            }, DispatcherPriority.ApplicationIdle);
        }
        if (PinnedStore.Settings.CustomStartMenuEnabled)
        {
            _dispatcher.BeginInvoke(() =>
            {
                if (!_disposed && PinnedStore.Settings.CustomStartMenuEnabled) _ = GetStartMenuWindow();
            }, DispatcherPriority.ApplicationIdle);
        }
        if (PinnedStore.Settings.WidgetPhotoPaths is { Count: > 0 })
        {
            _ = RefreshWidgetPhotosAsync();
        }
        _statusPollTimer.Start();
        _luminanceTimer.Start();
        _intelliHideTimer.Start();
        SampleLuminanceNow();
        TickIntelliHide(forceOverlapRefresh: true);
        BroadcastSystemIfChanged(force: true);
        BroadcastUiState();
        _startupTrimTimer.Start();
    }

    public void CheckFullscreenStateNow()
    {
        if (_disposed) return;
        bool nowFs = SystemStatus.IsForegroundFullscreen();
        if (nowFs == _isFullscreen && nowFs == _wasFullscreen) return;

        _isFullscreen = nowFs;
        _wasFullscreen = nowFs;
        ShellLogger.Info($"Fullscreen state changed -> {_isFullscreen}");

        foreach (var handler in _fullscreenHandlers) handler(_isFullscreen);
        if (_isFullscreen)
        {
            TooltipHud.HideImmediate();
            DockPreview.HideImmediate();
            FlyoutMenu.Hide();
            StatusFlyout.CloseFlyout();
            _altTabWindow?.ForceHideImmediate();
            _launcherWindow?.ForceHideImmediate();
            _startMenuWindow?.ForceHideImmediate();
            DynamicIsland.SetFullscreenHidden(true);
        }
        else
        {
            DynamicIsland.SetFullscreenHidden(false);
            DynamicIsland.EnsureTopmostWithoutActivating();
            TickIntelliHide(forceOverlapRefresh: true);
        }
    }

    private void TickIntelliHide(bool forceOverlapRefresh = false)
    {
        if (_disposed || _isFullscreen || _bottomBoundsProvider == null) return;

        string dockMode = PinnedStore.Settings.DockMode ?? "intellihide";
        if (dockMode == "always")
        {
            _pendingHideSinceUtc = null;
            SetDockHidden(false);
            return;
        }

        var screen = Monitors.ResolveTargetMonitor().Bounds;
        var dockRc = _bottomBoundsProvider();
        bool dockAtTop = PinnedStore.Settings.InvertedLayout;

        bool hasCursor = Win32Native.GetCursorPos(out var pt);
        bool hasDockBand = dockRc.Right > dockRc.Left;
        int triggerLeft = hasDockBand ? Math.Max(screen.Left + 140, dockRc.Left - 16) : (screen.Left + screen.Width / 4);
        int triggerRight = hasDockBand ? Math.Min(screen.Right - 140, dockRc.Right + 16) : (screen.Right - screen.Width / 4);
        bool cursorInDockBandX = hasCursor && pt.X >= triggerLeft && pt.X <= triggerRight;

        bool cursorAtDockEdge = cursorInDockBandX && (dockAtTop ? pt.Y <= screen.Top + 2 : pt.Y >= screen.Bottom - 3);
        bool cursorInsideRevealedDock = !_dockHidden && cursorInDockBandX && (dockAtTop
            ? (pt.Y >= screen.Top && pt.Y <= dockRc.Bottom + 8)
            : (pt.Y >= dockRc.Top - 8 && pt.Y <= screen.Bottom));

        bool wantReveal;
        if (_isDockDragging
            || (_flyoutMenu is { IsVisible: true })
            || cursorAtDockEdge
            || cursorInsideRevealedDock
            || (hasCursor && ((_tooltipHud is { } th && th.IsKeepingDockOpen(pt)) || (_dockPreview is { } dp && dp.IsKeepingDockOpen(pt)))))
        {
            wantReveal = true;
        }
        else if (dockMode == "intellihide")
        {
            if (forceOverlapRefresh || (DateTime.UtcNow - _lastOverlapCheckUtc).TotalMilliseconds >= 750)
            {
                _lastOverlapCheckUtc = DateTime.UtcNow;
                _cachedWindowOverlapsDock = IsAnyWindowOverlappingDock(dockRc, screen, dockAtTop);
            }
            wantReveal = !_cachedWindowOverlapsDock;
        }
        else
        {
            wantReveal = false;
        }

        if (wantReveal)
        {
            _pendingHideSinceUtc = null;
            SetDockHidden(false);
            return;
        }

        if (_dockHidden) return;
        if (_pendingHideSinceUtc == null)
        {
            _pendingHideSinceUtc = DateTime.UtcNow;
            return;
        }
        if ((DateTime.UtcNow - _pendingHideSinceUtc.Value).TotalMilliseconds >= 260)
        {
            _pendingHideSinceUtc = null;
            SetDockHidden(true);
        }
    }

    private void SetDockHidden(bool hidden)
    {
        if (_dockHidden == hidden) return;
        _dockHidden = hidden;

        if (hidden)
        {
            _tooltipHud?.HideImmediate();
            _dockPreview?.HideImmediate();
            BroadcastUiState();
            _dockHwndHideDelayTimer.Stop();
            _dockHwndHideDelayTimer.Start();
        }
        else
        {
            _dockHwndHideDelayTimer.Stop();
            _setBottomDockVisibility?.Invoke(true);
            BroadcastUiState();
        }
    }

    private bool IsAnyWindowOverlappingDock(Win32Native.RECT dockRc, System.Drawing.Rectangle screenBounds, bool dockAtTop)
    {
        uint ownPid = (uint)Environment.ProcessId;
        bool overlaps = false;

        Win32Native.EnumWindows((hwnd, _) =>
        {
            if (!Win32Native.IsWindowVisible(hwnd) || Win32Native.IsIconic(hwnd)) return true;

            Win32Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == ownPid) return true;

            long exStyle = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
            if ((exStyle & Win32Native.WS_EX_TOOLWINDOW) != 0) return true;

            if (Win32Native.DwmGetWindowAttribute(hwnd, Win32Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0
                && cloaked != 0) return true;

            var cls = new System.Text.StringBuilder(64);
            Win32Native.GetClassName(hwnd, cls, cls.Capacity);
            string className = cls.ToString();
            if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
                or "Windows.UI.Core.CoreWindow" or "ForegroundStaging") return true;

            if (Win32Native.DwmGetWindowAttribute(
                hwnd,
                Win32Native.DWMWA_EXTENDED_FRAME_BOUNDS,
                out Win32Native.RECT ext,
                System.Runtime.InteropServices.Marshal.SizeOf<Win32Native.RECT>()) != 0)
            {
                if (!Win32Native.GetWindowRect(hwnd, out ext)) return true;
            }

            if ((ext.Right - ext.Left) <= 2 || (ext.Bottom - ext.Top) <= 2) return true;

            bool onTargetMonitor = ext.Right > screenBounds.Left + 8
                && ext.Left < screenBounds.Right - 8
                && ext.Bottom > screenBounds.Top + 8
                && ext.Top < screenBounds.Bottom - 8;
            bool reachesDock = dockAtTop ? (ext.Top < dockRc.Bottom - 4) : (ext.Bottom > dockRc.Top + 4);
            if (onTargetMonitor && (Win32Native.IsZoomed(hwnd) || reachesDock))
            {
                overlaps = true;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        return overlaps;
    }

    private bool UsesAdaptiveLuminance() => PinnedStore.Settings.Theme == "adaptive";

    public void SampleLuminanceNow()
    {
        if (!UsesAdaptiveLuminance()) return;
        if (_topBoundsProvider != null) TopLuminance.Sample(_topBoundsProvider());
        if (!_dockHidden && _bottomBoundsProvider != null) BottomLuminance.Sample(_bottomBoundsProvider());
    }

    private bool SampleLuminanceIfChanged()
    {
        bool changed = false;
        if (_topBoundsProvider != null && _statusFlyout is not { IsVisible: true } && _flyoutMenu is not { IsVisible: true })
            changed |= TopLuminance.Sample(_topBoundsProvider());
        if (!_dockHidden && _bottomBoundsProvider != null)
            changed |= BottomLuminance.Sample(_bottomBoundsProvider());
        return changed;
    }

    public Win32Native.RECT GetStatusBarPhysicalBounds() => _topBoundsProvider?.Invoke() ?? default;

    public bool IsPointInsideStatusBar(Win32Native.POINT pt)
    {
        if (_topBoundsProvider == null) return false;
        var rc = _topBoundsProvider();
        if (rc.Right <= rc.Left || rc.Bottom <= rc.Top) return false;
        return pt.X >= rc.Left - 2 && pt.X <= rc.Right + 2 && pt.Y >= rc.Top - 2 && pt.Y <= rc.Bottom + 2;
    }

    public bool IsPointInsideDock(Win32Native.POINT pt)
    {
        if (_bottomBoundsProvider == null) return false;
        var rc = _bottomBoundsProvider();
        if (rc.Right <= rc.Left || rc.Bottom <= rc.Top) return false;
        return pt.X >= rc.Left - 2 && pt.X <= rc.Right + 2 && pt.Y >= rc.Top - 2 && pt.Y <= rc.Bottom + 2;
    }

    public bool IsPointInsideShellBar(Win32Native.POINT pt) =>
        IsPointInsideStatusBar(pt) || IsPointInsideDock(pt);

    public void KeepStatusBarOnTop()
    {
        if (_topBarHwnd == IntPtr.Zero || _isFullscreen) return;
        Win32Native.SetWindowPos(_topBarHwnd, Win32Native.HWND_TOPMOST, 0, 0, 0, 0,
            Win32Native.SWP_NOMOVE | Win32Native.SWP_NOSIZE | Win32Native.SWP_NOACTIVATE);
        EnsureDynamicIslandAboveStatusBar();
    }

    public void EnsureDynamicIslandAboveStatusBar()
    {
        if (_disposed || _isFullscreen) return;
        if (DynamicIsland.IsVisible) DynamicIsland.EnsureTopmostWithoutActivating();
    }

    public void ApplySurfaceToWindow(IntPtr hwnd, AppBarDockEdge roleEdge = AppBarDockEdge.Top)
    {
        if (hwnd == IntPtr.Zero) return;
        if (roleEdge == AppBarDockEdge.Bottom)
        {
            Win32Native.SetTransparentSurface(hwnd, acrylic: false, 0);
            return;
        }
        switch (PinnedStore.Settings.Theme)
        {
            case "dark": Win32Native.SetTransparentSurface(hwnd, acrylic: true, DarkAcrylicAbgr); break;
            case "light": Win32Native.SetTransparentSurface(hwnd, acrylic: true, LightAcrylicAbgr); break;
            default: Win32Native.SetTransparentSurface(hwnd, acrylic: false, 0); break;
        }
    }

    private void UpdateDockWindowWidth()
    {
        if (_setDockCustomWidth == null) return;
        int pinned = 0, runningOnly = 0;
        foreach (var a in WindowTracker.CurrentApps)
        {
            if (a.Pinned) pinned++;
            else if (a.Running) runningOnly++;
        }
        int totalIcons = 2 + pinned + runningOnly;
        double dipWidth = totalIcons * 49.0 + (runningOnly > 0 ? 16.0 : 0.0) + 64.0;
        _setDockCustomWidth(dipWidth);
    }

    private void BroadcastApps()
    {
        if (_disposed) return;
        UpdateDockWindowWidth();
        NativeDockStateChanged?.Invoke();
    }

    public void BroadcastSystemIfChanged(bool force = false)
    {
        if (_disposed) return;

        bool needNet = IsWidgetActive("network-speed");
        bool needDrives = IsWidgetActive("storage");
        var sys = SystemStatus.ReadStatus(
            WindowTracker.LastExternalForegroundWindow,
            TaskbarGuard.IsTaskbarHidden,
            includeNetworkSpeed: needNet,
            includeDrives: needDrives);

        IslandEvents.CheckBatterySnapshot(sys.HasBattery, sys.BatteryPercent, sys.BatteryCharging);

        string driveFp = sys.Drives != null ? string.Join(",", sys.Drives.Select(d => $"{d.Name}:{d.UsedPercent}")) : "";
        string fp = $"{sys.WifiConnected}|{sys.WifiSsid}|{sys.WifiSignalPercent}|{sys.Volume}|{sys.Muted}|{sys.HasBattery}|{sys.BatteryPercent}|{sys.BatteryCharging}|{sys.KeyboardLayout}|{sys.CpuPercent}|{sys.RamPercent}|{sys.WindowsTaskbarHidden}|{sys.SystemUsesLightTheme}|{sys.NetDownBps:0}|{sys.NetUpBps:0}|{driveFp}";
        if (!force && string.Equals(fp, _lastSystemFingerprint, StringComparison.Ordinal)) return;

        _lastSystemFingerprint = fp;
        LastSystemStatus = sys;
        NativeTopBarStateChanged?.Invoke();
        if (PinnedStore.Settings.ShowDesktopWidgets) NativeDesktopSystemChanged?.Invoke();
    }

    private void BroadcastUiState()
    {
        if (_disposed) return;
        NativeTopBarStateChanged?.Invoke();
        NativeDockStateChanged?.Invoke();
        NativeDesktopStateChanged?.Invoke();
    }

    public void SetDockDragging(bool dragging) => _isDockDragging = dragging;
    public void NotifyDockInteracted() => NativeFlyouts.NotifyDockInteracted();

    public void ShowBarTooltip(string label, double screenAnchorDipX, bool fromStatusBar, string? appId = null)
    {
        bool inverted = PinnedStore.Settings.InvertedLayout;
        bool isDarkPopup = ResolvePopupDarkTheme(fromStatusBar);
        bool placeBelow = fromStatusBar ? !inverted : inverted;
        double edgeY = fromStatusBar ? GetTopBarBottomDip() : GetBottomBarTopDip();

        if (!fromStatusBar && !string.IsNullOrEmpty(appId))
        {
            var (appName, windows) = WindowTracker.GetAppWindows(appId);
            if (windows.Count > 0)
            {
                _tooltipHud?.HideImmediate();
                GetDockPreview().ShowRunningAppPreviews(!string.IsNullOrWhiteSpace(appName) ? appName : label, windows, screenAnchorDipX, edgeY, isDarkPopup, placeBelow: placeBelow);
                return;
            }
        }

        _dockPreview?.HideImmediate();
        if (!string.IsNullOrWhiteSpace(label))
            GetTooltipHud().ShowAppTooltip(label, screenAnchorDipX, edgeY, isDarkPopup, placeBelow: placeBelow);
    }

    public void HideBarTooltip()
    {
        _tooltipHud?.RequestDelayedHide();
        _dockPreview?.RequestDelayedHide();
    }

    public void ShowBarVolumeHud(int volume, bool muted, double screenAnchorDipX, bool fromStatusBar)
    {
        bool inverted = PinnedStore.Settings.InvertedLayout;
        bool isDarkPopup = ResolvePopupDarkTheme(fromStatusBar);
        bool placeBelow = fromStatusBar ? !inverted : inverted;
        double edgeY = fromStatusBar ? GetTopBarBottomDip() : GetBottomBarTopDip();
        _dockPreview?.HideImmediate();
        GetTooltipHud().ShowVolumeHud(volume, muted, screenAnchorDipX, edgeY, isDarkPopup, placeBelow: placeBelow);
    }

    public void OpenStatusFlyoutFromBar(StatusFlyoutMode mode, double? screenAnchorDipX, bool fromStatusBar) =>
        OpenStatusFlyout(mode, screenAnchorDipX, fromStatusBar);

    public void TriggerScreenshotFromBar()
    {
        _tooltipHud?.HideImmediate();
        _dockPreview?.HideImmediate();
        _flyoutMenu?.Hide();
        _statusFlyout?.CloseFlyout();
        _dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(65);
            Win32Native.SendKeyCombo(Win32Native.VK_LWIN, Win32Native.VK_LSHIFT, Win32Native.VK_S);
        });
    }

    public void TriggerStartMenuFromBar()
    {
        if (PinnedStore.Settings.CustomStartMenuEnabled)
        {
            ToggleStartMenu(fromBarClick: true);
            return;
        }
        _statusFlyout?.CloseFlyout();
        OpenNativeWindowsFlyout(NativeWindowsFlyoutKind.StartMenu);
    }

    public void TriggerWindowsSearchFromBar()
    {
        if (PinnedStore.Settings.LauncherEnabled)
        {
            ToggleSpotlightLauncher(fromBarClick: true);
            return;
        }
        OpenNativeWindowsFlyout(NativeWindowsFlyoutKind.Search);
    }

    public void AdjustVolumeFromBar(int volume)
    {
        SystemStatus.SetVolume(volume);
        BroadcastSystemIfChanged(force: true);
    }

    public void ToggleMuteFromBar()
    {
        SystemStatus.ToggleMute();
        BroadcastSystemIfChanged(force: true);
    }

    public void OpenDockAppMenu(string appId, double screenAnchorDipX)
    {
        var app = WindowTracker.FindApp(appId);
        if (app == null) return;

        _tooltipHud?.HideImmediate();
        _dockPreview?.HideImmediate();
        _statusFlyout?.CloseFlyout();
        bool isDark = ResolvePopupDarkTheme(fromTop: false);
        var actions = new List<FlyoutMenuAction>
        {
            new()
            {
                Label = !app.Running
                    ? Loc.T("dock.launchApp")
                    : app.Focused && !app.Minimized
                        ? Loc.T("dock.minimizeWindow")
                        : Loc.T("dock.bringToFront"),
                OnClick = () => WindowTracker.ActivateApp(app.Id),
            },
            new()
            {
                Label = app.Pinned ? Loc.T("dock.unpin") : Loc.T("dock.pin"),
                OnClick = () => WindowTracker.TogglePin(app.Id),
            },
        };

        if (app.Running)
        {
            actions.Add(new FlyoutMenuAction
            {
                Label = Loc.T("dock.closeWindow"),
                IsDanger = true,
                IsSeparatorBefore = true,
                OnClick = () => WindowTracker.CloseApp(app.Id),
            });
        }

        bool dockAtTop = PinnedStore.Settings.InvertedLayout;
        GetFlyoutMenu().OpenMenu(app.Name, null, actions, screenAnchorDipX, GetBottomBarTopDip(), isDark, openBelow: dockAtTop, alignLeft: false);
    }

    private void OpenStatusFlyout(StatusFlyoutMode mode, double? anchorCenterDipX, bool fromStatusBar)
    {
        _tooltipHud?.HideImmediate();
        _dockPreview?.HideImmediate();
        _flyoutMenu?.Hide();

        bool inverted = PinnedStore.Settings.InvertedLayout;
        bool openBelow = fromStatusBar ? !inverted : inverted;
        double edgeY = fromStatusBar ? GetTopBarBottomDip() : GetBottomBarTopDip();
        bool isDark = ResolvePopupDarkTheme(fromStatusBar);
        GetStatusFlyout().ToggleOrOpen(mode, anchorCenterDipX, edgeY, isDark, openBelow);
    }

    private void OpenNativeWindowsFlyout(NativeWindowsFlyoutKind kind)
    {
        TooltipHud.HideImmediate();
        DockPreview.HideImmediate();
        FlyoutMenu.Hide();
        StatusFlyout.CloseFlyout();
        _launcherWindow?.ForceHideImmediate();
        _startMenuWindow?.ForceHideImmediate();

        var statusRc = _topBoundsProvider?.Invoke() ?? default;
        var dockRc = _bottomBoundsProvider?.Invoke() ?? default;
        NativeFlyouts.OpenAndPosition(kind, PinnedStore.Settings.InvertedLayout, MediaSession.Current.HasMedia, statusRc, dockRc);
    }

    public void OpenSettingsWindow(int initialTabIndex = 0)
    {
        TooltipHud.HideImmediate();
        DockPreview.HideImmediate();
        FlyoutMenu.Hide();
        StatusFlyout.CloseFlyout();
        _launcherWindow?.ForceHideImmediate();
        _startMenuWindow?.ForceHideImmediate();

        if (_settingsWindow != null)
        {
            _settingsWindow.SelectTab(initialTabIndex);
            if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(this, initialTabIndex);
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            TrimHostWorkingSet();
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    public void RequestShutdown() => _requestShutdown();
    public void RestartApplication() => _requestRestart();

    public void RestoreWindowsShellElements()
    {
        TaskbarGuard.RestoreTaskbar();
        DesktopGuard.RestoreNativeDesktopIcons();
        BroadcastSystemIfChanged(force: true);
    }

    public void SetWindowsTaskbarHidden(bool hidden)
    {
        if (hidden == TaskbarGuard.IsTaskbarHidden) return;
        if (hidden) TaskbarGuard.HideTaskbar();
        else TaskbarGuard.RestoreTaskbar();
        BroadcastSystemIfChanged(force: true);
    }

    public void ToggleInvertedLayout() => SetInvertedLayout(!PinnedStore.Settings.InvertedLayout);

    public void RefreshDesktopFull()
    {
        DesktopItems.RefreshNow(clearIconCache: true);
        WindowTracker.RefreshNow();
        SampleLuminanceNow();
        NativeDesktopRefreshPulseRequested?.Invoke();
    }

    public void SetInvertedLayout(bool nextInverted)
    {
        if (PinnedStore.Settings.InvertedLayout == nextInverted) return;
        PinnedStore.Settings.InvertedLayout = nextInverted;

        if (PinnedStore.Settings.WidgetPositions is { Count: > 0 } savedWidgets)
        {
            double deltaY = nextInverted ? 64.0 : -64.0;
            foreach (var pos in savedWidgets.Values) pos.Y = Math.Round(pos.Y + deltaY);
        }

        PinnedStore.SaveSettings();
        TooltipHud.HideImmediate();
        DockPreview.HideImmediate();
        FlyoutMenu.Hide();
        StatusFlyout.CloseFlyout();
        _launcherWindow?.ForceHideImmediate();
        _startMenuWindow?.ForceHideImmediate();

        bool reserveDock = string.Equals(PinnedStore.Settings.DockMode, "always", StringComparison.OrdinalIgnoreCase);
        _applyStatusBarEdge?.Invoke(nextInverted, true);
        _applyDockEdge?.Invoke(nextInverted, reserveDock);
        UpdateDockWindowWidth();
        DynamicIsland.SetInverted(nextInverted);
        EnsureDynamicIslandAboveStatusBar();
        SetDockHidden(false);

        foreach (var refresh in _surfaceRefreshers) refresh();
        TickIntelliHide(forceOverlapRefresh: true);
        WorkAreaGuard.ClampAllVisibleWindows();
        SampleLuminanceNow();
        BroadcastUiState();
    }

    public void SetIconStyle(string iconStyle)
    {
        if (string.Equals(PinnedStore.Settings.IconStyle, iconStyle, StringComparison.OrdinalIgnoreCase)) return;
        PinnedStore.Settings.IconStyle = iconStyle;
        PinnedStore.SaveSettings();
        BroadcastUiState();
    }

    public void SetThemeMode(string theme)
    {
        if (string.Equals(PinnedStore.Settings.Theme, theme, StringComparison.OrdinalIgnoreCase)) return;
        PinnedStore.Settings.Theme = theme;
        PinnedStore.SaveSettings();
        foreach (var refresh in _surfaceRefreshers) refresh();
        SampleLuminanceNow();
        BroadcastUiState();
    }

    public void SetDockMode(string dockMode)
    {
        if (string.Equals(PinnedStore.Settings.DockMode, dockMode, StringComparison.OrdinalIgnoreCase)) return;
        PinnedStore.Settings.DockMode = dockMode;
        PinnedStore.SaveSettings();
        bool reserveBottom = string.Equals(PinnedStore.Settings.DockMode, "always", StringComparison.OrdinalIgnoreCase);
        _setBottomDockAppBarReserve?.Invoke(reserveBottom);
        TickIntelliHide(forceOverlapRefresh: true);
        WorkAreaGuard.ClampAllVisibleWindows();
        BroadcastUiState();
    }

    public void SetDockMagnification(bool enabled)
    {
        if (PinnedStore.Settings.DockMagnification == enabled) return;
        PinnedStore.Settings.DockMagnification = enabled;
        PinnedStore.SaveSettings();
        BroadcastUiState();
    }

    public void SetShowDesktopIcons(bool show)
    {
        if (PinnedStore.Settings.ShowDesktopIcons == show) return;
        PinnedStore.Settings.ShowDesktopIcons = show;
        PinnedStore.SaveSettings();
        BroadcastUiState();
    }

    public void SetShowDesktopWidgets(bool show)
    {
        if (PinnedStore.Settings.ShowDesktopWidgets == show) return;
        PinnedStore.Settings.ShowDesktopWidgets = show;
        PinnedStore.SaveSettings();
        BroadcastUiState();
    }

    public void UpdateWidgetSettings(Action<ShellSettingsDto> mutate)
    {
        mutate(PinnedStore.Settings);
        PinnedStore.SaveSettings();
        BroadcastUiState();
    }

    public void MoveWidget(string widgetId, double x, double y)
    {
        PinnedStore.Settings.WidgetPositions ??= new();
        PinnedStore.Settings.WidgetPositions[widgetId] = new WidgetPositionDto
        {
            X = Math.Round(x),
            Y = Math.Round(y),
        };
        PinnedStore.SaveSettings();
    }

    public void HideWidget(string widgetId) => HideIndividualWidget(widgetId);

    public void ResetWidgetPositions()
    {
        PinnedStore.Settings.WidgetPositions ??= new();
        PinnedStore.Settings.WidgetPositions.Clear();
        PinnedStore.SaveSettings();
        BroadcastUiState();
    }

    public void PickWidgetPhotos()
    {
        try
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = Loc.T("settings.widgets.pickPhotosTitle"),
                Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp",
                Multiselect = true,
                CheckFileExists = true,
            };
            if (dlg.ShowDialog() == true && dlg.FileNames.Length > 0)
            {
                PinnedStore.Settings.WidgetPhotoPaths = dlg.FileNames.Take(16).ToList();
                PinnedStore.Settings.ShowPhotoWidget = true;
                EnsureWidgetInActiveList("photo-frame");
                PinnedStore.SaveSettings();
                BroadcastUiState();
                _ = RefreshWidgetPhotosAsync();
                if (_settingsWindow is { IsVisible: true }) _settingsWindow.RefreshView();
            }
        }
        catch (Exception ex)
        {
            ShellLogger.Error("PickWidgetPhotos failed", ex);
        }
    }

    public void PickWidgetPhotoFolder()
    {
        try
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = Loc.T("settings.widgets.pickFolderTitle"),
                Multiselect = false,
            };
            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
            {
                PinnedStore.Settings.WidgetPhotoPaths = new List<string> { dlg.FolderName };
                PinnedStore.Settings.ShowPhotoWidget = true;
                EnsureWidgetInActiveList("photo-frame");
                PinnedStore.SaveSettings();
                BroadcastUiState();
                _ = RefreshWidgetPhotosAsync();
                if (_settingsWindow is { IsVisible: true }) _settingsWindow.RefreshView();
            }
        }
        catch (Exception ex)
        {
            ShellLogger.Error("PickWidgetPhotoFolder failed", ex);
        }
    }

    public void ClearWidgetPhotos()
    {
        PinnedStore.Settings.WidgetPhotoPaths = new List<string>();
        PinnedStore.SaveSettings();
        _photoLoadGeneration++;
        _cachedWidgetPhotos = new List<BitmapSource>();
        NativeDesktopPhotosChanged?.Invoke();
        if (_settingsWindow is { IsVisible: true }) _settingsWindow.RefreshView();
    }

    public async Task RefreshWidgetPhotosAsync()
    {
        int gen = ++_photoLoadGeneration;
        var paths = PinnedStore.Settings.WidgetPhotoPaths?.ToList() ?? new List<string>();
        var bitmaps = await Task.Run(() => WidgetPhotoService.BuildBitmaps(paths));
        if (_disposed || gen != _photoLoadGeneration) return;

        await _dispatcher.InvokeAsync(() =>
        {
            if (_disposed || gen != _photoLoadGeneration) return;
            _cachedWidgetPhotos = bitmaps;
            NativeDesktopPhotosChanged?.Invoke();
        });
    }

    private void EnsureActiveWidgetsInitialized()
    {
        if (PinnedStore.Settings.ActiveWidgets != null) return;
        PinnedStore.Settings.ActiveWidgets = new List<string>(DefaultStarterWidgets);
        PinnedStore.SaveSettings();
    }

    private bool IsWidgetActive(string widgetId)
    {
        if (!PinnedStore.Settings.ShowDesktopWidgets) return false;
        var list = PinnedStore.Settings.ActiveWidgets;
        return list != null && list.Contains(widgetId, StringComparer.OrdinalIgnoreCase);
    }

    private void EnsureWidgetInActiveList(string widgetId)
    {
        PinnedStore.Settings.ActiveWidgets ??= new List<string>(DefaultStarterWidgets);
        if (!PinnedStore.Settings.ActiveWidgets.Contains(widgetId, StringComparer.OrdinalIgnoreCase))
            PinnedStore.Settings.ActiveWidgets.Add(widgetId);
    }

    public void OpenWidgetGallery()
    {
        if (!PinnedStore.Settings.ShowDesktopWidgets)
        {
            PinnedStore.Settings.ShowDesktopWidgets = true;
            PinnedStore.SaveSettings();
            BroadcastUiState();
        }
        NativeOpenWidgetGalleryRequested?.Invoke();
    }

    public void ToggleWidgetActive(string widgetId)
    {
        PinnedStore.Settings.ActiveWidgets ??= new List<string>(DefaultStarterWidgets);
        int existingIdx = PinnedStore.Settings.ActiveWidgets.FindIndex(
            w => string.Equals(w, widgetId, StringComparison.OrdinalIgnoreCase));

        bool added;
        if (existingIdx >= 0)
        {
            PinnedStore.Settings.ActiveWidgets.RemoveAt(existingIdx);
            added = false;
        }
        else
        {
            PinnedStore.Settings.ActiveWidgets.Add(widgetId);
            added = true;
        }

        PinnedStore.SaveSettings();
        BroadcastUiState();

        if (added)
        {
            if (string.Equals(widgetId, "now-playing", StringComparison.OrdinalIgnoreCase))
                NativeDesktopMediaChanged?.Invoke();
            else if (string.Equals(widgetId, "network-speed", StringComparison.OrdinalIgnoreCase)
                || string.Equals(widgetId, "storage", StringComparison.OrdinalIgnoreCase))
                BroadcastSystemIfChanged(force: true);
        }
        if (_settingsWindow is { IsVisible: true }) _settingsWindow.RefreshView();
    }

    private void HideIndividualWidget(string widgetId)
    {
        UpdateWidgetSettings(s =>
        {
            s.ActiveWidgets?.RemoveAll(w => string.Equals(w, widgetId, StringComparison.OrdinalIgnoreCase));
            switch (widgetId)
            {
                case "calendar": s.ShowCalendarWidget = false; break;
                case "weather": s.ShowWeatherWidget = false; break;
                case "clock": s.ShowClockWidget = false; break;
                case "system": s.ShowSystemWidget = false; break;
                case "timer": s.ShowTimerWidget = false; break;
                case "notes": s.ShowNotesWidget = false; break;
                case "photo": s.ShowPhotoWidget = false; break;
            }
        });
        if (_settingsWindow is { IsVisible: true }) _settingsWindow.RefreshView();
    }

    public void UpdateIslandHudSettings(Action<ShellSettingsDto> mutate)
    {
        mutate(PinnedStore.Settings);
        PinnedStore.SaveSettings();
        IslandEvents.UpdateSettings(PinnedStore.Settings);
        if (!PinnedStore.Settings.IslandHudEnabled) DynamicIsland.DismissHud();
        DownloadTracker.SetEnabled(PinnedStore.Settings.IslandLiveDownloads);
        OtpCodes.SetEnabled(PinnedStore.Settings.IslandLiveOtp);
        if (!PinnedStore.Settings.IslandLiveTimer && IslandTimer.Current.IsActive) IslandTimer.Cancel();
        BroadcastUiState();
    }

    public void SetAltTabEnabled(bool enabled)
    {
        PinnedStore.Settings.AltTabEnabled = enabled;
        PinnedStore.SaveSettings();
        AltTabHook.SetAltTabEnabled(enabled);
        if (!enabled) _altTabWindow?.ForceHideImmediate();
        BroadcastUiState();
    }

    public void SetLauncherEnabled(bool enabled)
    {
        PinnedStore.Settings.LauncherEnabled = enabled;
        PinnedStore.SaveSettings();
        _setLauncherHotkeyHandler?.Invoke(enabled);
        if (!enabled) _launcherWindow?.ForceHideImmediate();
        BroadcastUiState();
    }

    public void SetCustomStartMenuEnabled(bool enabled)
    {
        PinnedStore.Settings.CustomStartMenuEnabled = enabled;
        PinnedStore.SaveSettings();
        AltTabHook.SetWinKeyEnabled(enabled);
        if (!enabled) _startMenuWindow?.ForceHideImmediate();
        BroadcastUiState();
    }

    public void SetShowPhoneCompanion(bool show)
    {
        PinnedStore.Settings.ShowPhoneCompanion = show;
        PinnedStore.SaveSettings();
        BroadcastUiState();
    }

    public void SetTargetMonitor(string deviceName)
    {
        string normalized = string.IsNullOrWhiteSpace(deviceName) ? MonitorService.PrimaryDeviceToken : deviceName.Trim();
        if (string.Equals(PinnedStore.Settings.TargetMonitorDevice, normalized, StringComparison.OrdinalIgnoreCase)) return;
        PinnedStore.Settings.TargetMonitorDevice = normalized;
        PinnedStore.SaveSettings();
        Monitors.SetPreferredDevice(normalized);
        BroadcastUiState();
    }

    private void HandleDisplayConfigurationChanged()
    {
        if (_disposed) return;
        TooltipHud.HideImmediate();
        DockPreview.HideImmediate();
        FlyoutMenu.Hide();
        StatusFlyout.CloseFlyout();
        _launcherWindow?.ForceHideImmediate();
        _startMenuWindow?.ForceHideImmediate();

        foreach (var reposition in _barRepositioners) reposition();
        UpdateDockWindowWidth();
        foreach (var refresh in _surfaceRefreshers) refresh();
        DynamicIsland.RepositionForTargetMonitor();
        EnsureDynamicIslandAboveStatusBar();

        TickIntelliHide(forceOverlapRefresh: true);
        WorkAreaGuard.ClampAllVisibleWindows();
        SampleLuminanceNow();
        BroadcastUiState();
        if (_settingsWindow is { IsVisible: true }) _settingsWindow.RefreshView();
    }

    public void SetLanguage(string languageSetting)
    {
        string normalized = string.IsNullOrWhiteSpace(languageSetting) ? "auto" : languageSetting.Trim();
        PinnedStore.Settings.Language = normalized;
        PinnedStore.SaveSettings();
        Loc.SetLanguage(normalized);
        ApplyLanguageRefresh();
    }

    public int ReloadLanguagePacks()
    {
        Loc.ReloadAndApply(PinnedStore.Settings.Language);
        ApplyLanguageRefresh();
        return Loc.AvailableLanguages.Count;
    }

    private void ApplyLanguageRefresh()
    {
        _statusFlyout?.InvalidateLocalizedCaches();
        LauncherIndex.InvalidateLocalizedEntries();
        SystemStatus.InvalidateLocalizedCache();
        WindowTracker.RefreshNow();
        DesktopItems.RefreshNow();
        BroadcastUiState();
        BroadcastSystemIfChanged(force: true);
    }

    private bool ResolvePopupDarkTheme(bool fromTop)
    {
        _ = fromTop;
        if (PinnedStore.Settings.Theme == "light") return false;
        return !SystemStatusService.ReadSystemUsesLightTheme();
    }

    internal double GetTopBarBottomDip() =>
        _topBarBottomDipProvider?.Invoke() ?? (Monitors.ResolveTargetMonitor().DipTop + AppBarManager.TopBarDipHeight);

    internal double GetBottomBarTopDip() =>
        _bottomBarTopDipProvider?.Invoke() ?? (Monitors.ResolveTargetMonitor().DipBottom - AppBarManager.BottomBarDipHeight);

    internal double GetBottomBarBottomDip()
    {
        var mon = Monitors.ResolveTargetMonitor();
        double sy = mon.DpiScaleY > 0 ? mon.DpiScaleY : 1.0;
        var rc = _bottomBoundsProvider?.Invoke() ?? default;
        if (rc.Bottom > rc.Top) return rc.Bottom / sy;
        return mon.DipTop + AppBarManager.BottomBarDipHeight;
    }

    private static void LaunchShellUri(string target)
    {
        try { Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true }); }
        catch { }
    }

    private (MonitorInfo Monitor, int ReservedTop, int ReservedBottom) GetReservedWorkAreaBounds()
    {
        var mon = Monitors.ResolveTargetMonitor();
        bool inverted = PinnedStore.Settings.InvertedLayout;
        bool dockAlways = string.Equals(PinnedStore.Settings.DockMode, "always", StringComparison.OrdinalIgnoreCase);

        Win32Native.RECT topRc = _topBoundsProvider?.Invoke() ?? default;
        Win32Native.RECT botRc = _bottomBoundsProvider?.Invoke() ?? default;

        if (!inverted)
        {
            int barBottom = topRc.Bottom > mon.Bounds.Top
                ? topRc.Bottom
                : mon.Bounds.Top + (int)Math.Round(AppBarManager.TopBarDipHeight * mon.DpiScaleY);
            int reservedTop = Math.Max(mon.WorkingArea.Top, barBottom);
            int reservedBottom = dockAlways && botRc.Top > mon.Bounds.Top ? botRc.Top : mon.Bounds.Bottom;
            return (mon, reservedTop, reservedBottom);
        }
        else
        {
            int reservedTop = dockAlways && botRc.Bottom > mon.Bounds.Top ? botRc.Bottom : mon.Bounds.Top;
            int reservedBottom = topRc.Top > mon.Bounds.Top ? topRc.Top : mon.Bounds.Bottom;
            return (mon, reservedTop, reservedBottom);
        }
    }

    private static void TrimHostWorkingSet()
    {
        try
        {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: false, compacting: true);
            using var proc = Process.GetCurrentProcess();
            Win32Native.SetProcessWorkingSetSize(proc.Handle, new IntPtr(-1), new IntPtr(-1));
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _statusPollTimer.Stop();
        _luminanceTimer.Stop();
        _intelliHideTimer.Stop();
        _dockHwndHideDelayTimer.Stop();
        _startupTrimTimer.Stop();
        TopLuminance.Dispose();
        BottomLuminance.Dispose();
        _tooltipHud?.Close();
        _dockPreview?.Close();
        _flyoutMenu?.Close();
        _statusFlyout?.Close();
        _altTabWindow?.Close();
        _altTabWindow = null;
        _launcherWindow?.Close();
        _launcherWindow = null;
        _startMenuWindow?.Close();
        _startMenuWindow = null;
        _settingsWindow?.Close();
        _settingsWindow = null;
        NativeFlyouts.Dispose();
        DynamicIsland.Close();
        AltTabHook.Dispose();
        WindowTracker.Dispose();
        DesktopItems.Dispose();
        ShellContextMenu.Dispose();
        MediaSession.Dispose();
        IslandEvents.Dispose();
        DownloadTracker.Dispose();
        IslandTimer.Dispose();
        OtpCodes.Dispose();
        Weather.Dispose();
        SystemStatus.Dispose();
        DesktopGuard.Dispose();
        WorkAreaGuard.Dispose();
        TaskbarGuard.Dispose();
        Monitors.Dispose();
    }
}
