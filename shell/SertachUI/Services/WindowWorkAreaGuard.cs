using System.Runtime.InteropServices;
using System.Windows.Threading;
using SertachUI.Native;

namespace SertachUI.Services;

/// <summary>
/// Event-driven (0% idle CPU) guard that keeps non-maximized user windows (such as WinUI/Electron apps
/// restoring saved Y=0 coordinates or snapped/dragged windows) below Sertach UI's reserved top AppBar
/// and within the vertical work area. Never touches fullscreen apps, overlays, or maximized windows.
/// </summary>
internal sealed class WindowWorkAreaGuard : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Func<(MonitorInfo Monitor, int ReservedTop, int ReservedBottom)> _boundsProvider;
    private readonly Func<bool> _isFullscreenProvider;
    private readonly Win32Native.WinEventDelegate _eventCallback;
    private readonly List<IntPtr> _hooks = new();
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private readonly DispatcherTimer _delayedShowTimer;
    private readonly HashSet<IntPtr> _pendingShowHwnds = new();
    private readonly object _pendingLock = new();

    private bool _disposed;

    public WindowWorkAreaGuard(
        Dispatcher dispatcher,
        Func<(MonitorInfo Monitor, int ReservedTop, int ReservedBottom)> boundsProvider,
        Func<bool> isFullscreenProvider)
    {
        _dispatcher = dispatcher;
        _boundsProvider = boundsProvider;
        _isFullscreenProvider = isFullscreenProvider;
        _eventCallback = OnWinEvent;

        _delayedShowTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(140),
        };
        _delayedShowTimer.Tick += OnDelayedShowTick;
    }

    public void Start()
    {
        if (_disposed) return;

        uint flags = Win32Native.WINEVENT_OUTOFCONTEXT | Win32Native.WINEVENT_SKIPOWNPROCESS;
        RegisterHook(Win32Native.EVENT_SYSTEM_FOREGROUND, Win32Native.EVENT_SYSTEM_FOREGROUND, flags);
        RegisterHook(Win32Native.EVENT_SYSTEM_MOVESIZEEND, Win32Native.EVENT_SYSTEM_MOVESIZEEND, flags);
        RegisterHook(Win32Native.EVENT_SYSTEM_MINIMIZEEND, Win32Native.EVENT_SYSTEM_MINIMIZEEND, flags);
        RegisterHook(Win32Native.EVENT_OBJECT_SHOW, Win32Native.EVENT_OBJECT_SHOW, flags);

        ClampAllVisibleWindows();
    }

    public void ClampAllVisibleWindows()
    {
        if (_disposed || _isFullscreenProvider()) return;

        var (mon, reservedTop, reservedBottom) = _boundsProvider();
        if (reservedTop <= mon.Bounds.Top) return;

        Win32Native.EnumWindows((hwnd, _) =>
        {
            ClampWindowInternal(hwnd, mon, reservedTop, reservedBottom);
            return true;
        }, IntPtr.Zero);
    }

    private void RegisterHook(uint min, uint max, uint flags)
    {
        IntPtr hook = Win32Native.SetWinEventHook(min, max, IntPtr.Zero, _eventCallback, 0, 0, flags);
        if (hook != IntPtr.Zero)
        {
            _hooks.Add(hook);
        }
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed || hwnd == IntPtr.Zero || idObject != 0 || idChild != 0) return;

        long style = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_STYLE).ToInt64();
        if ((style & Win32Native.WS_CHILD) != 0) return;

        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (_disposed || _isFullscreenProvider()) return;

            var (mon, reservedTop, reservedBottom) = _boundsProvider();
            if (reservedTop <= mon.Bounds.Top) return;

            ClampWindowInternal(hwnd, mon, reservedTop, reservedBottom);

            // WinUI / Electron apps frequently apply saved window bounds shortly after EVENT_OBJECT_SHOW.
            if (eventType == Win32Native.EVENT_OBJECT_SHOW)
            {
                lock (_pendingLock)
                {
                    _pendingShowHwnds.Add(hwnd);
                }
                if (!_delayedShowTimer.IsEnabled)
                {
                    _delayedShowTimer.Start();
                }
            }
        }));
    }

    private void OnDelayedShowTick(object? sender, EventArgs e)
    {
        _delayedShowTimer.Stop();
        if (_disposed || _isFullscreenProvider()) return;

        IntPtr[] batch;
        lock (_pendingLock)
        {
            if (_pendingShowHwnds.Count == 0) return;
            batch = _pendingShowHwnds.ToArray();
            _pendingShowHwnds.Clear();
        }

        var (mon, reservedTop, reservedBottom) = _boundsProvider();
        if (reservedTop <= mon.Bounds.Top) return;

        foreach (IntPtr hwnd in batch)
        {
            ClampWindowInternal(hwnd, mon, reservedTop, reservedBottom);
        }
    }

    private void ClampWindowInternal(IntPtr hwnd, MonitorInfo targetMon, int reservedTop, int reservedBottom)
    {
        if (_disposed || hwnd == IntPtr.Zero) return;
        if (!Win32Native.IsWindowVisible(hwnd)) return;
        if (Win32Native.IsIconic(hwnd) || Win32Native.IsZoomed(hwnd)) return;

        Win32Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == _ownPid) return;

        int cloaked = 0;
        Win32Native.DwmGetWindowAttribute(hwnd, Win32Native.DWMWA_CLOAKED, out cloaked, sizeof(int));
        if (cloaked != 0) return;

        long style = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_STYLE).ToInt64();
        if ((style & Win32Native.WS_CHILD) != 0) return;

        if (Win32Native.GetWindow(hwnd, Win32Native.GW_OWNER) != IntPtr.Zero) return;

        long exStyle = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
        if ((exStyle & (Win32Native.WS_EX_TOOLWINDOW | Win32Native.WS_EX_NOACTIVATE | Win32Native.WS_EX_TOPMOST)) != 0)
        {
            return;
        }

        bool hasCaption = (style & Win32Native.WS_CAPTION) == Win32Native.WS_CAPTION;
        bool hasThickFrame = (style & Win32Native.WS_THICKFRAME) != 0;
        if (!hasCaption && !hasThickFrame) return;

        var winMon = MonitorService.GetMonitorForWindow(hwnd);
        if (!string.Equals(winMon.DeviceName, targetMon.DeviceName, StringComparison.OrdinalIgnoreCase)) return;

        if (!Win32Native.GetWindowRect(hwnd, out var winRect)) return;

        if (Win32Native.DwmGetWindowAttribute(
                hwnd,
                Win32Native.DWMWA_EXTENDED_FRAME_BOUNDS,
                out Win32Native.RECT extFrame,
                Marshal.SizeOf<Win32Native.RECT>()) != 0)
        {
            extFrame = winRect;
        }

        // Never disturb true fullscreen / borderless-monitor-covering windows
        if (extFrame.Left <= targetMon.Bounds.Left + 2
            && extFrame.Top <= targetMon.Bounds.Top + 2
            && extFrame.Right >= targetMon.Bounds.Right - 2
            && extFrame.Bottom >= targetMon.Bounds.Bottom - 2)
        {
            return;
        }

        if (extFrame.Top >= reservedTop) return;
        if (extFrame.Bottom <= targetMon.Bounds.Top + 32) return;

        int shiftY = reservedTop - extFrame.Top;
        int newWinTop = winRect.Top + shiftY;
        int winW = winRect.Right - winRect.Left;
        int winH = winRect.Bottom - winRect.Top;
        int newExtBottom = extFrame.Bottom + shiftY;

        bool sizeChanged = false;
        if (newExtBottom > reservedBottom && hasThickFrame)
        {
            int overflow = newExtBottom - reservedBottom;
            int minH = Math.Min(winH, 240);
            int nextH = Math.Max(minH, winH - overflow);
            if (nextH != winH)
            {
                winH = nextH;
                sizeChanged = true;
            }
        }

        uint swpFlags = Win32Native.SWP_NOZORDER | Win32Native.SWP_NOACTIVATE | Win32Native.SWP_ASYNCWINDOWPOS;
        if (!sizeChanged)
        {
            swpFlags |= Win32Native.SWP_NOSIZE;
        }

        Win32Native.SetWindowPos(hwnd, IntPtr.Zero, winRect.Left, newWinTop, winW, winH, swpFlags);
        ShellLogger.Info(
            $"WindowWorkAreaGuard clamped hwnd=0x{hwnd.ToInt64():X} top {extFrame.Top}->{reservedTop}" +
            (sizeChanged ? $" (resized H->{winH})" : string.Empty));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _delayedShowTimer.Stop();
        lock (_pendingLock)
        {
            _pendingShowHwnds.Clear();
        }
        foreach (IntPtr hook in _hooks)
        {
            Win32Native.UnhookWinEvent(hook);
        }
        _hooks.Clear();
    }
}
