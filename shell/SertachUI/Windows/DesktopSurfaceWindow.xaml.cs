using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SertachUI.Native;
using SertachUI.Services;
using SertachUI.Widgets;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace SertachUI.Windows;

/// <summary>
/// Pure native WPF full-desktop transparent surface hosting desktop icons (right), all 24 widgets (top-left),
/// rubber-band selection, native Shell right-click menus, and outbound/inbound Windows OLE drag-and-drop.
/// Uses GWLP_HWNDPARENT = Progman + WM_WINDOWPOSCHANGING(HWND_BOTTOM) so it ALWAYS stays behind normal
/// application windows while surviving Win+D. Zero WebView2 / Chromium overhead.
/// </summary>
public partial class DesktopSurfaceWindow : Window
{
    private readonly ShellController _controller;
    private readonly uint _ownProcessId = (uint)Environment.ProcessId;
    private readonly DispatcherTimer _outboundDragTimer;
    private readonly DispatcherTimer _widgetClockTimer;
    private readonly DispatcherTimer _midnightTimer;
    private readonly DesktopContextMenuHost _contextMenuHost;

    private IntPtr _hwnd;
    private bool _disposed;
    private bool _fullscreenPaused;
    private bool _isRunningNativeOleDrag;
    private string[]? _activeDragPaths;
    private WidgetGalleryWindow? _galleryWindow;
    private DateTime _lastGalleryClosedUtc = DateTime.MinValue;
    private string _lastDesktopIconsSignature = string.Empty;

    // Marquee rubber-band selection
    private bool _marqueeActive;
    private Point _marqueeStart;
    private Border? _marqueeBox;
    private Border? _externalDropHighlight;

    internal DesktopSurfaceWindow(ShellController controller)
    {
        InitializeComponent();
        _controller = controller;
        _contextMenuHost = new DesktopContextMenuHost(controller, this);

        var mon = MonitorService.GetTargetMonitor();
        Left = mon.DipLeft;
        Top = mon.DipTop + AppBarManager.TopBarDipHeight;
        Width = mon.DipWidth;
        Height = Math.Max(200, mon.DipHeight - AppBarManager.TopBarDipHeight);

        _outboundDragTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(25),
        };
        _outboundDragTimer.Tick += OnOutboundDragTick;

        _widgetClockTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _widgetClockTimer.Tick += OnWidgetClockTick;

        _midnightTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        _midnightTimer.Tick += (_, _) =>
        {
            if (_disposed) return;
            NotifyWidgetsIfDateChanged();
            ScheduleNextMidnightTick();
        };
        Microsoft.Win32.SystemEvents.TimeChanged += OnSystemTimeChanged;
        ScheduleNextMidnightTick();

        InitOverlayElements();
        WireSurfaceEvents();
        WireControllerEvents();

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        SizeChanged += (_, _) =>
        {
            if (!_disposed)
            {
                RebuildWidgetsLayout();
                RebuildIconsLayout();
            }
        };
        Closing += (_, _) => Cleanup();
    }

    private void InitOverlayElements()
    {
        _marqueeBox = new Border
        {
            CornerRadius = new CornerRadius(4),
            Background = WidgetVisualHelper.SolidAlpha(46, 14, 165, 233),
            BorderBrush = WidgetVisualHelper.SolidAlpha(205, 56, 189, 248),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
        };
        OverlayCanvas.Children.Add(_marqueeBox);

        _externalDropHighlight = new Border
        {
            Width = WidgetLayoutEngine.DesktopCellW,
            Height = WidgetLayoutEngine.DesktopCellH,
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(2),
            Visibility = Visibility.Collapsed,
        };
        OverlayCanvas.Children.Add(_externalDropHighlight);
    }

    private void WireSurfaceEvents()
    {
        RootSurface.MouseLeftButtonDown += OnSurfaceMouseLeftButtonDown;
        RootSurface.MouseMove += OnSurfaceMouseMove;
        RootSurface.MouseLeftButtonUp += OnSurfaceMouseLeftButtonUp;
        RootSurface.MouseRightButtonUp += OnSurfaceMouseRightButtonUp;
        RootSurface.LostMouseCapture += (_, _) =>
        {
            if (!_marqueeActive) return;
            _marqueeActive = false;
            if (_marqueeBox != null) _marqueeBox.Visibility = Visibility.Collapsed;
        };

        RootSurface.DragEnter += OnExternalDragOver;
        RootSurface.DragOver += OnExternalDragOver;
        RootSurface.DragLeave += (_, _) => _externalDropHighlight!.Visibility = Visibility.Collapsed;
        RootSurface.Drop += OnExternalDrop;

        PreviewKeyDown += OnDesktopKeyDown;
    }

    private void WireControllerEvents()
    {
        _controller.NativeDesktopStateChanged += OnControllerStateChanged;
        _controller.NativeDesktopItemsChanged += OnControllerItemsChanged;
        _controller.NativeDesktopSystemChanged += OnControllerSystemChanged;
        _controller.NativeDesktopMediaChanged += OnControllerMediaChanged;
        _controller.NativeDesktopTimerChanged += OnControllerTimerChanged;
        _controller.NativeDesktopPhotosChanged += OnControllerPhotosChanged;
        _controller.NativeDesktopRenameRequested += OnControllerRenameRequested;
        _controller.NativeDesktopRefreshPulseRequested += TriggerRefreshPulse;
        _controller.NativeOpenWidgetGalleryRequested += OpenWidgetGalleryWindow;
        _controller.CustomWidgetReloaded += OnCustomWidgetReloaded;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        ShellLogger.Info($"DesktopSurfaceWindow (Native WPF) SourceInitialized hwnd=0x{_hwnd.ToInt64():X}");

        long ex = Win32Native.GetWindowLongPtr(_hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
        Win32Native.SetWindowLongPtr(
            _hwnd,
            Win32Native.GWL_EXSTYLE,
            new IntPtr(ex | Win32Native.WS_EX_TOOLWINDOW));

        // Pure 100% transparent DWM frame — hardware rendering preserved
        Win32Native.SetTransparentSurface(_hwnd, acrylic: false, 0);
        var src = HwndSource.FromHwnd(_hwnd);
        if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;

        // Owner = Progman so Win+D never hides our desktop surface
        IntPtr progman = DesktopGuard.FindProgmanWindow();
        if (progman != IntPtr.Zero)
        {
            Win32Native.SetWindowLongPtr(_hwnd, Win32Native.GWLP_HWNDPARENT, progman);
        }

        src?.AddHook(WndProc);
        PositionToDesktop();

        _controller.RegisterDesktopSurface(
            PositionToDesktop,
            BeginTrackInternalDrag,
            StopTrackInternalDrag,
            ExecuteNativeOleDrag,
            SetFullscreenPaused);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        PositionToDesktop();
        RebuildWidgets();
        RebuildIconsLayout();
        UpdateWidgetClockTimerState();
    }

    public void PositionToDesktop()
    {
        if (_hwnd == IntPtr.Zero || _disposed) return;

        var mon = MonitorService.GetTargetMonitor();
        double scaleX = mon.DpiScaleX;
        double scaleY = mon.DpiScaleY;
        bool inverted = _controller.PinnedStore.Settings.InvertedLayout;
        int barOffset = (int)Math.Round(AppBarManager.TopBarDipHeight * scaleY);
        int physX = mon.Bounds.Left;
        int physY = inverted ? mon.Bounds.Top : (mon.Bounds.Top + barOffset);
        int physW = mon.Bounds.Width;
        int physH = Math.Max(200, mon.Bounds.Height - barOffset);

        Win32Native.SetWindowPos(
            _hwnd,
            Win32Native.HWND_BOTTOM,
            physX,
            physY,
            physW,
            physH,
            Win32Native.SWP_NOACTIVATE | Win32Native.SWP_SHOWWINDOW);

        Left = physX / scaleX;
        Top = physY / scaleY;
        Width = physW / scaleX;
        Height = physH / scaleY;

        Win32Native.SetWindowPos(
            _hwnd,
            Win32Native.HWND_BOTTOM,
            physX,
            physY,
            physW,
            physH,
            Win32Native.SWP_NOACTIVATE | Win32Native.SWP_SHOWWINDOW);

        RebuildWidgetsLayout();
        RebuildIconsLayout();
    }

    private void SetFullscreenPaused(bool paused)
    {
        _fullscreenPaused = paused;
        UpdateWidgetClockTimerState();
    }

    private void OnControllerStateChanged()
    {
        if (_disposed) return;
        RebuildWidgets();
        var s = _controller.PinnedStore.Settings;
        string sig = $"{s.ShowDesktopIcons}|{s.InvertedLayout}|{s.ShowDesktopWidgets}|{s.TopBarSize}|{s.DockSize}|{string.Join(",", _currentWidgetRects.Select(r => $"{r.Id}:{r.X:F0},{r.Y:F0}"))}";
        if (sig != _lastDesktopIconsSignature)
        {
            _lastDesktopIconsSignature = sig;
            RebuildIconsLayout();
        }
        foreach (var entry in _widgetEntries.Values) entry.View.OnLocaleOrSettingsUpdated();
        UpdateWidgetClockTimerState();
    }

    private void OnControllerItemsChanged()
    {
        if (_disposed) return;
        RebuildIconsLayout();
    }

    private void OnControllerSystemChanged()
    {
        if (_disposed) return;
        var sys = _controller.LastSystemStatus;
        foreach (var entry in _widgetEntries.Values) entry.View.OnSystemUpdated(sys);
    }

    private void OnControllerMediaChanged()
    {
        if (_disposed) return;
        var media = _controller.MediaSession.Current;
        var thumb = _controller.MediaSession.CurrentThumbnailPngBytes;
        var site = _controller.MediaSession.CurrentSiteIconPngBytes;
        foreach (var entry in _widgetEntries.Values) entry.View.OnMediaUpdated(media, thumb, site);
    }

    private void OnControllerTimerChanged(TimerActivitySnapshot snap)
    {
        if (_disposed) return;
        foreach (var entry in _widgetEntries.Values) entry.View.OnTimerUpdated(snap);
    }

    private void OnControllerPhotosChanged()
    {
        if (_disposed) return;
        var photos = _controller.CachedWidgetPhotos;
        foreach (var entry in _widgetEntries.Values) entry.View.OnPhotosUpdated(photos);
    }

    private void OnControllerRenameRequested(string path)
    {
        if (_disposed) return;
        var target = _controller.DesktopItems.CurrentItems
            .FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
        if (target != null)
        {
            _selectedIconIds.Clear();
            _selectedIconIds.Add(target.Id);
            _renamingIconId = target.Id;
            RebuildIconsLayout();
        }
    }

    private void OpenWidgetGalleryWindow()
    {
        if (_disposed) return;
        if (_galleryWindow is { IsVisible: true })
        {
            if (!_galleryWindow.IsClosing)
            {
                _galleryWindow.RequestClose();
            }
            return;
        }
        if ((DateTime.UtcNow - _lastGalleryClosedUtc).TotalMilliseconds < 280) return;

        if (_galleryWindow == null)
        {
            _galleryWindow = new WidgetGalleryWindow(_controller, CanFitWidget);
            _galleryWindow.Hidden += () =>
            {
                _lastGalleryClosedUtc = DateTime.UtcNow;
                _controller.ScheduleIdleMemoryTrim(2500);
            };
        }
        _galleryWindow.ShowGallery();
    }

    private bool IsContextMenuLightTheme() => !_controller.ResolveEffectiveDarkTheme();

    // ─── Empty Desktop Pointer / Marquee / Context Menu ─────────────────────────
    private void OnSurfaceMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_iconDragActive || _widgetDragActive) return;
        if (!ReferenceEquals(e.OriginalSource, RootSurface)) return;

        RootSurface.Focus();
        _contextMenuHost.Close();
        _renamingIconId = null;
        _selectedIconIds.Clear();
        UpdateIconSelectionVisuals();

        if (!_controller.PinnedStore.Settings.ShowDesktopIcons) return;
        _marqueeActive = true;
        _marqueeStart = e.GetPosition(RootSurface);
        RootSurface.CaptureMouse();
    }

    private void OnSurfaceMouseMove(object sender, MouseEventArgs e)
    {
        if (!_marqueeActive || _marqueeBox == null) return;
        var cur = e.GetPosition(RootSurface);
        double left = Math.Min(_marqueeStart.X, cur.X);
        double top = Math.Min(_marqueeStart.Y, cur.Y);
        double w = Math.Abs(cur.X - _marqueeStart.X);
        double h = Math.Abs(cur.Y - _marqueeStart.Y);
        if (w < 6 && h < 6) return;

        Canvas.SetLeft(_marqueeBox, left);
        Canvas.SetTop(_marqueeBox, top);
        _marqueeBox.Width = Math.Max(1, w);
        _marqueeBox.Height = Math.Max(1, h);
        _marqueeBox.Visibility = Visibility.Visible;

        SelectIconsInRect(new Rect(left, top, w, h));
    }

    private void OnSurfaceMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_marqueeActive) return;
        _marqueeActive = false;
        RootSurface.ReleaseMouseCapture();
        if (_marqueeBox != null) _marqueeBox.Visibility = Visibility.Collapsed;
    }

    private void OnSurfaceMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, RootSurface)) return;
        e.Handled = true;
        _renamingIconId = null;
        _selectedIconIds.Clear();
        UpdateIconSelectionVisuals();

        var pt = e.GetPosition(RootSurface);
        var s = _controller.PinnedStore.Settings;
        var dto = _controller.ShellContextMenu.BuildMenuForDesktopBackground(
            s.ShowDesktopIcons, s.ShowDesktopWidgets, s.InvertedLayout, pt.X, pt.Y);
        if (dto != null)
        {
            _contextMenuHost.Show(dto, IsContextMenuLightTheme());
        }
    }

    private void OnDesktopKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _contextMenuHost.Close();
            _renamingIconId = null;
            _selectedIconIds.Clear();
            RebuildIconsLayout();
            return;
        }

        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox) return;

        if (e.Key == Key.F5)
        {
            e.Handled = true;
            _controller.RefreshDesktopFull();
            return;
        }

        if (_selectedIconIds.Count == 0 || _renamingIconId != null) return;

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            foreach (string id in _selectedIconIds.ToList())
            {
                var item = _placedIcons.FirstOrDefault(p => p.Item.Id == id)?.Item;
                if (item != null) _controller.DesktopItems.OpenItem(item.Path);
            }
        }
        else if (e.Key == Key.F2 && _selectedIconIds.Count == 1)
        {
            string id = _selectedIconIds.First();
            var item = _placedIcons.FirstOrDefault(p => p.Item.Id == id)?.Item;
            if (item != null && item.Kind != "recycle-bin")
            {
                e.Handled = true;
                _renamingIconId = id;
                RebuildIconsLayout();
            }
        }
        else if (e.Key == Key.Delete)
        {
            e.Handled = true;
            foreach (string id in _selectedIconIds.ToList())
            {
                var item = _placedIcons.FirstOrDefault(p => p.Item.Id == id)?.Item;
                if (item != null && item.Kind != "recycle-bin")
                {
                    _controller.DesktopItems.MoveToRecycleBin(item.Path);
                }
            }
            _selectedIconIds.Clear();
        }
        else if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            e.Handled = true;
            NavigateIconSelection(e.Key);
        }
    }

    // ─── External OS File Drop-In ───────────────────────────────────────────────
    private (int Col, int Row, int MaxCols, int MaxRows, string? TargetFolder, string? TargetKind, double Left, double Top) ResolveExternalDrop(Point pt)
    {
        double vw = Math.Max(100, ActualWidth);
        double vh = Math.Max(100, ActualHeight);
        bool inv = _controller.PinnedStore.Settings.InvertedLayout;
        var m = WidgetLayoutEngine.ComputeDesktopGridMetrics(vw, vh, inv);

        int rawCol = (int)Math.Floor((vw - m.EdgeMarginX - pt.X) / WidgetLayoutEngine.DesktopCellW);
        int rawRow = (int)Math.Floor((pt.Y - m.MarginTop) / WidgetLayoutEngine.DesktopCellH);
        int col = Math.Clamp(rawCol, 0, m.MaxCols - 1);
        int row = Math.Clamp(rawRow, 0, m.MaxRows - 1);
        double left = vw - m.EdgeMarginX - (col + 1) * WidgetLayoutEngine.DesktopCellW;
        double top = m.MarginTop + row * WidgetLayoutEngine.DesktopCellH;

        string? targetPath = null;
        string? targetKind = null;
        if (_controller.PinnedStore.Settings.ShowDesktopIcons && rawCol >= 0 && rawCol < m.MaxCols && rawRow >= 0 && rawRow < m.MaxRows)
        {
            var hit = _placedIcons.FirstOrDefault(p => p.Col == rawCol && p.Row == rawRow && (p.Item.Kind is "folder" or "recycle-bin"));
            if (hit != null)
            {
                targetPath = hit.Item.Path;
                targetKind = hit.Item.Kind;
            }
        }
        return (col, row, m.MaxCols, m.MaxRows, targetPath, targetKind, left, top);
    }

    private void OnExternalDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        e.Handled = true;
        bool canMove = (e.AllowedEffects & DragDropEffects.Move) != 0;
        bool canCopy = (e.AllowedEffects & DragDropEffects.Copy) != 0;
        bool canLink = (e.AllowedEffects & DragDropEffects.Link) != 0;
        bool ctrl = (e.KeyStates & DragDropKeyStates.ControlKey) != 0;
        bool alt = (e.KeyStates & DragDropKeyStates.AltKey) != 0;
        if ((ctrl || !canMove) && canCopy) e.Effects = DragDropEffects.Copy;
        else if (alt && canLink) e.Effects = DragDropEffects.Link;
        else if (canMove) e.Effects = DragDropEffects.Move;
        else if (canCopy) e.Effects = DragDropEffects.Copy;
        else e.Effects = DragDropEffects.None;

        var slot = ResolveExternalDrop(e.GetPosition(RootSurface));
        if (_externalDropHighlight != null)
        {
            Canvas.SetLeft(_externalDropHighlight, slot.Left);
            Canvas.SetTop(_externalDropHighlight, slot.Top);
            _externalDropHighlight.BorderBrush = slot.TargetKind == "recycle-bin"
                ? WidgetVisualHelper.SolidAlpha(230, 251, 113, 133)
                : slot.TargetKind == "folder"
                    ? WidgetVisualHelper.SolidAlpha(240, 125, 211, 252)
                    : WidgetVisualHelper.SolidAlpha(220, 125, 211, 252);
            _externalDropHighlight.Background = slot.TargetKind == "recycle-bin"
                ? WidgetVisualHelper.SolidAlpha(52, 244, 63, 94)
                : WidgetVisualHelper.SolidAlpha(42, 56, 189, 248);
            _externalDropHighlight.Visibility = Visibility.Visible;
        }
    }

    private void OnExternalDrop(object sender, DragEventArgs e)
    {
        if (_externalDropHighlight != null) _externalDropHighlight.Visibility = Visibility.Collapsed;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Handled = true;

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
        var slot = ResolveExternalDrop(e.GetPosition(RootSurface));
        bool ctrl = (e.KeyStates & DragDropKeyStates.ControlKey) != 0;
        bool shift = (e.KeyStates & DragDropKeyStates.ShiftKey) != 0;
        bool alt = (e.KeyStates & DragDropKeyStates.AltKey) != 0;
        bool forceCopy = ctrl || (e.AllowedEffects & DragDropEffects.Move) == 0;

        _controller.DesktopItems.HandleExternalFileDrop(
            files, slot.Col, slot.Row, slot.MaxCols, slot.MaxRows, slot.TargetFolder, forceCopy, shift, alt);
    }

    // ─── Outbound Native Windows Shell OLE Drag-and-Drop ────────────────────────
    public void BeginTrackInternalDrag(IReadOnlyList<string> sourcePaths)
    {
        if (_disposed || _isRunningNativeOleDrag) return;
        var valid = sourcePaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (valid.Length == 0)
        {
            StopTrackInternalDrag();
            return;
        }

        _activeDragPaths = valid;
        _outboundDragTimer.Start();
    }

    public void StopTrackInternalDrag()
    {
        _outboundDragTimer.Stop();
        _activeDragPaths = null;
    }

    private void OnOutboundDragTick(object? sender, EventArgs e)
    {
        if (_disposed || _isRunningNativeOleDrag || _activeDragPaths is not { Length: > 0 } paths)
        {
            StopTrackInternalDrag();
            return;
        }

        if ((Win32Native.GetAsyncKeyState(Win32Native.VK_LBUTTON) & 0x8000) == 0)
        {
            StopTrackInternalDrag();
            return;
        }

        if (!Win32Native.GetCursorPos(out var pt)) return;
        IntPtr under = Win32Native.WindowFromPoint(pt);
        if (!IsExternalDropCandidateWindow(under)) return;

        // Cursor entered external app (e.g. File Explorer) -> release WPF capture & run native OLE drag!
        StopTrackInternalDrag();
        CancelInternalIconDragForOleHandoff();
        _outboundDragTimer.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => ExecuteNativeOleDrag(paths));
    }

    private bool IsExternalDropCandidateWindow(IntPtr underHwnd)
    {
        if (underHwnd == IntPtr.Zero || underHwnd == _hwnd) return false;
        if (_hwnd != IntPtr.Zero && Win32Native.IsChild(_hwnd, underHwnd)) return false;

        IntPtr root = Win32Native.GetAncestor(underHwnd, Win32Native.GA_ROOT);
        if (root == IntPtr.Zero) root = underHwnd;
        if (root == _hwnd) return false;

        // Allow dragging desktop icons directly onto the Dynamic Island File Shelf (Faz 3)
        IntPtr islandHwnd = _controller.DynamicIsland.WindowHandle;
        if (islandHwnd != IntPtr.Zero && root == islandHwnd) return true;

        Win32Native.GetWindowThreadProcessId(root, out uint rootPid);
        if (rootPid == 0 || rootPid == _ownProcessId) return false;

        var cls = new StringBuilder(64);
        Win32Native.GetClassName(root, cls, cls.Capacity);
        string className = cls.ToString();
        if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        return true;
    }

    public void ExecuteNativeOleDrag(IReadOnlyList<string> sourcePaths)
    {
        if (_disposed || _isRunningNativeOleDrag)
        {
            ClearOutboundDragDimming();
            return;
        }
        StopTrackInternalDrag();

        if ((Win32Native.GetAsyncKeyState(Win32Native.VK_LBUTTON) & 0x8000) == 0)
        {
            ClearOutboundDragDimming();
            return;
        }

        string[] validPaths = sourcePaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (validPaths.Length == 0)
        {
            ClearOutboundDragDimming();
            return;
        }

        _isRunningNativeOleDrag = true;
        try
        {
            Win32Native.ReleaseCapture();
            if (!TryRunShellDragDrop(validPaths, out _))
            {
                var dataObj = new DataObject(DataFormats.FileDrop, validPaths);
                System.Windows.DragDrop.DoDragDrop(
                    this, dataObj, DragDropEffects.Move | DragDropEffects.Copy | DragDropEffects.Link);
            }
        }
        catch (Exception ex)
        {
            ShellLogger.Error("DesktopSurfaceWindow native OLE drag failed", ex);
        }
        finally
        {
            _isRunningNativeOleDrag = false;
            ClearOutboundDragDimming();
            _controller.DesktopItems.RefreshNow();
            _ = Task.Delay(320).ContinueWith(_ =>
            {
                if (!_disposed) Dispatcher.BeginInvoke(() => _controller.DesktopItems.RefreshNow());
            });
        }
    }

    private bool TryRunShellDragDrop(string[] paths, out uint effect)
    {
        effect = 0;
        var pidls = new List<IntPtr>(paths.Length);
        Win32Native.IShellItemArray? itemArray = null;
        object? rawDataObj = null;
        object? rawDragHelper = null;

        try
        {
            foreach (string path in paths)
            {
                if (Win32Native.SHParseDisplayName(path, IntPtr.Zero, out IntPtr pidl, 0, out _) == 0 && pidl != IntPtr.Zero)
                    pidls.Add(pidl);
            }
            if (pidls.Count == 0) return false;

            int hr = Win32Native.SHCreateShellItemArrayFromIDLists((uint)pidls.Count, pidls.ToArray(), out itemArray);
            if (hr < 0 || itemArray == null) return false;

            Guid bhid = Win32Native.BHID_DataObject;
            Guid iid = Win32Native.IID_IDataObject;
            hr = itemArray.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out rawDataObj);
            if (hr < 0 || rawDataObj is not System.Runtime.InteropServices.ComTypes.IDataObject shellDataObj) return false;

            AttachShellDragImage(paths, shellDataObj, out rawDragHelper);

            uint allowed = Win32Native.DROPEFFECT_COPY | Win32Native.DROPEFFECT_MOVE | Win32Native.DROPEFFECT_LINK;
            hr = Win32Native.SHDoDragDrop(IntPtr.Zero, shellDataObj, IntPtr.Zero, allowed, out effect);
            return hr >= 0;
        }
        catch (Exception ex)
        {
            ShellLogger.Error("TryRunShellDragDrop failed, falling back to WPF DoDragDrop", ex);
            return false;
        }
        finally
        {
            if (rawDragHelper != null && Marshal.IsComObject(rawDragHelper)) Marshal.ReleaseComObject(rawDragHelper);
            if (rawDataObj != null && Marshal.IsComObject(rawDataObj)) Marshal.ReleaseComObject(rawDataObj);
            if (itemArray != null && Marshal.IsComObject(itemArray)) Marshal.ReleaseComObject(itemArray);
            foreach (IntPtr pidl in pidls) Win32Native.CoTaskMemFree(pidl);
        }
    }

    private void AttachShellDragImage(
        string[] paths,
        System.Runtime.InteropServices.ComTypes.IDataObject dataObj,
        out object? helperComObject)
    {
        helperComObject = null;
        IntPtr hBitmap = IntPtr.Zero;
        try
        {
            Type? helperType = Type.GetTypeFromCLSID(Win32Native.CLSID_DragDropHelper);
            if (helperType == null) return;
            helperComObject = Activator.CreateInstance(helperType);
            if (helperComObject is not Win32Native.IDragSourceHelper2 dragHelper) return;

            dragHelper.SetFlags(Win32Native.DSH_ALLOWDROPDESCRIPTIONTEXT);
            const int canvasSize = 96;
            hBitmap = CreateDragPreviewHBitmap(paths, canvasSize);
            if (hBitmap == IntPtr.Zero) return;

            var shdi = new Win32Native.SHDRAGIMAGE
            {
                sizeDragImage = new Win32Native.PSIZE { x = canvasSize, y = canvasSize },
                ptOffset = new Win32Native.POINT { X = canvasSize / 2, Y = canvasSize / 2 },
                hbmpDragImage = hBitmap,
                crColorKey = Win32Native.CLR_NONE,
            };
            if (dragHelper.InitializeFromBitmap(ref shdi, dataObj) >= 0) hBitmap = IntPtr.Zero;
        }
        catch (Exception ex)
        {
            ShellLogger.Error("AttachShellDragImage failed", ex);
        }
        finally
        {
            if (hBitmap != IntPtr.Zero) Win32Native.DeleteObject(hBitmap);
        }
    }

    private IntPtr CreateDragPreviewHBitmap(string[] paths, int canvasSize)
    {
        using var canvas = new System.Drawing.Bitmap(canvasSize, canvasSize, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using var g = System.Drawing.Graphics.FromImage(canvas);
        g.Clear(System.Drawing.Color.Transparent);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;

        System.Drawing.Bitmap? iconBmp = null;
        try
        {
            var item = _controller.DesktopItems.CurrentItems
                .FirstOrDefault(i => string.Equals(i.Path, paths[0], StringComparison.OrdinalIgnoreCase));
            string? dataUrl = item?.IconDataUrl;
            const string prefix = "base64,";
            if (!string.IsNullOrWhiteSpace(dataUrl))
            {
                int idx = dataUrl.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    using var ms = new MemoryStream(Convert.FromBase64String(dataUrl[(idx + prefix.Length)..]));
                    iconBmp = new System.Drawing.Bitmap(ms);
                }
            }

            if (iconBmp != null)
            {
                const int iconSize = 68;
                int offset = (canvasSize - iconSize) / 2;
                g.DrawImage(iconBmp, new System.Drawing.Rectangle(offset, offset, iconSize, iconSize));
            }
            else
            {
                using var bgBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(215, 36, 44, 58));
                g.FillEllipse(bgBrush, 18, 18, canvasSize - 36, canvasSize - 36);
            }

            if (paths.Length > 1)
            {
                string countText = paths.Length.ToString();
                using var badgeBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(245, 10, 132, 255));
                using var badgeBorder = new System.Drawing.Pen(System.Drawing.Color.FromArgb(230, 255, 255, 255), 1.5f);
                using var font = new System.Drawing.Font("Segoe UI", 10f, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point);
                var ts = g.MeasureString(countText, font);
                float pillW = Math.Max(24f, ts.Width + 10f), pillH = 22f;
                float pillX = canvasSize - pillW - 6f, pillY = canvasSize - pillH - 6f;
                g.FillEllipse(badgeBrush, pillX, pillY, pillW, pillH);
                g.DrawEllipse(badgeBorder, pillX, pillY, pillW, pillH);
                using var textBrush = new System.Drawing.SolidBrush(System.Drawing.Color.White);
                using var sf = new System.Drawing.StringFormat { Alignment = System.Drawing.StringAlignment.Center, LineAlignment = System.Drawing.StringAlignment.Center };
                g.DrawString(countText, font, textBrush, new System.Drawing.RectangleF(pillX, pillY, pillW, pillH), sf);
            }
        }
        finally
        {
            iconBmp?.Dispose();
        }
        return canvas.GetHbitmap(System.Drawing.Color.FromArgb(0));
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == (int)Win32Native.WM_DPICHANGED)
        {
            MonitorService.Current?.NotifyDpiChanged();
        }
        if (msg == Win32Native.WM_WINDOWPOSCHANGING && lParam != IntPtr.Zero)
        {
            var wp = Marshal.PtrToStructure<Win32Native.WINDOWPOS>(lParam);
            wp.hwndInsertAfter = Win32Native.HWND_BOTTOM;
            wp.flags &= ~Win32Native.SWP_NOZORDER;
            Marshal.StructureToPtr(wp, lParam, false);
        }
        return IntPtr.Zero;
    }

    private void ScheduleNextMidnightTick()
    {
        var delay = DateTime.Today.AddDays(1) - DateTime.Now + TimeSpan.FromSeconds(2);
        if (delay < TimeSpan.FromSeconds(5)) delay = TimeSpan.FromSeconds(5);
        _midnightTimer.Interval = delay;
        if (!_disposed && !_midnightTimer.IsEnabled) _midnightTimer.Start();
    }

    private void OnSystemTimeChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            NotifyWidgetsIfDateChanged();
            ScheduleNextMidnightTick();
        });
    }

    private void Cleanup()
    {
        if (_disposed) return;
        _disposed = true;
        _outboundDragTimer.Stop();
        _widgetClockTimer.Stop();
        _midnightTimer.Stop();
        Microsoft.Win32.SystemEvents.TimeChanged -= OnSystemTimeChanged;
        _galleryWindow?.ForceCloseForShutdown();
        _contextMenuHost.Dispose();
        DisposeAllWidgets();

        _controller.NativeDesktopStateChanged -= OnControllerStateChanged;
        _controller.NativeDesktopItemsChanged -= OnControllerItemsChanged;
        _controller.NativeDesktopSystemChanged -= OnControllerSystemChanged;
        _controller.NativeDesktopMediaChanged -= OnControllerMediaChanged;
        _controller.NativeDesktopTimerChanged -= OnControllerTimerChanged;
        _controller.NativeDesktopPhotosChanged -= OnControllerPhotosChanged;
        _controller.NativeDesktopRenameRequested -= OnControllerRenameRequested;
        _controller.NativeDesktopRefreshPulseRequested -= TriggerRefreshPulse;
        _controller.NativeOpenWidgetGalleryRequested -= OpenWidgetGalleryWindow;
        _controller.CustomWidgetReloaded -= OnCustomWidgetReloaded;
    }
}
