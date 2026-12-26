using System.IO;
using System.Windows.Threading;
using SertachUI.Native;

namespace SertachUI.Services;

/// <summary>
/// Event-driven keyboard-focus handoff tracker for launches from Start, Search, or Dock.
/// Stays completely idle (0% CPU, stopped timers) unless a launch is actively in-flight.
/// Uses WindowTrackerService's existing WinEventHook events to bring newly opened or
/// already-running target windows cleanly to the foreground with keyboard focus.
/// </summary>
internal sealed class FocusHandoffService : IDisposable
{
    private readonly WindowTrackerService _tracker;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _existingFallbackTimer;
    private readonly DispatcherTimer _timeoutTimer;
    private readonly uint _ownPid = (uint)Environment.ProcessId;

    private HashSet<IntPtr> _knownHwnds = new();
    private string? _targetPath;
    private string? _appName;
    private string? _appsFolderId;
    private IntPtr _fallbackHwnd;
    private bool _active;
    private DateTime _expectUtc;
    private bool _disposed;

    public FocusHandoffService(WindowTrackerService tracker, Dispatcher dispatcher)
    {
        _tracker = tracker;
        _dispatcher = dispatcher;

        _existingFallbackTimer = new DispatcherTimer(DispatcherPriority.Input, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(280),
        };
        _existingFallbackTimer.Tick += OnExistingFallbackTick;

        _timeoutTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(3200),
        };
        _timeoutTimer.Tick += OnTimeoutTick;

        _tracker.ExternalForegroundChanged += OnExternalForegroundChanged;
        _tracker.ExternalWindowCandidate += OnExternalWindowCandidate;
    }

    public void ExpectLaunch(
        string? targetPath,
        string? appName,
        string? appsFolderId = null,
        IntPtr fallbackPreviousHwnd = default)
    {
        if (_disposed) return;

        // Grant foreground transfer right before the target process starts or activates
        Win32Native.AllowSetForegroundWindow(Win32Native.ASFW_ANY);

        _knownHwnds = _tracker.GetTrackedWindowHandlesSnapshot();
        _targetPath = targetPath;
        _appName = appName;
        _appsFolderId = appsFolderId;
        _fallbackHwnd = fallbackPreviousHwnd != IntPtr.Zero
            ? fallbackPreviousHwnd
            : _tracker.LastExternalForegroundWindow;
        _expectUtc = DateTime.UtcNow;
        _active = true;

        _existingFallbackTimer.Stop();
        _existingFallbackTimer.Start();
        _timeoutTimer.Stop();
        _timeoutTimer.Start();
    }

    public void Cancel()
    {
        _active = false;
        _targetPath = null;
        _appName = null;
        _appsFolderId = null;
        _knownHwnds.Clear();
        _existingFallbackTimer.Stop();
        _timeoutTimer.Stop();
    }

    private void OnExternalForegroundChanged(IntPtr hwnd)
    {
        if (!_active || _disposed) return;
        if (hwnd != IntPtr.Zero && hwnd != _fallbackHwnd)
        {
            // Either the launched app received focus or the user deliberately clicked another window
            Cancel();
        }
    }

    private void OnExternalWindowCandidate(IntPtr hwnd)
    {
        if (!_active || _disposed || hwnd == IntPtr.Zero) return;
        if ((DateTime.UtcNow - _expectUtc).TotalMilliseconds > 3200)
        {
            Cancel();
            return;
        }

        if (!IsUsableTopLevelWindow(hwnd)) return;

        bool isNewWindow = !_knownHwnds.Contains(hwnd);
        if (isNewWindow || MatchesLaunchedApp(hwnd))
        {
            Cancel();
            _dispatcher.BeginInvoke(() =>
            {
                if (_disposed) return;
                _tracker.ForceFocusWindow(hwnd);
            }, DispatcherPriority.Input);
        }
    }

    private void OnExistingFallbackTick(object? sender, EventArgs e)
    {
        _existingFallbackTimer.Stop();
        if (!_active || _disposed) return;

        IntPtr fg = Win32Native.GetForegroundWindow();
        if (fg != IntPtr.Zero)
        {
            Win32Native.GetWindowThreadProcessId(fg, out uint fgPid);
            if (fgPid != 0 && fgPid != _ownPid && fg != _fallbackHwnd)
            {
                Cancel();
                return;
            }
        }

        IntPtr match = _tracker.FindMatchingRunningWindow(_targetPath, _appName, _appsFolderId);
        if (match != IntPtr.Zero && match != fg)
        {
            Cancel();
            _tracker.ForceFocusWindow(match);
        }
    }

    private void OnTimeoutTick(object? sender, EventArgs e)
    {
        _timeoutTimer.Stop();
        if (!_active || _disposed) return;

        IntPtr fallback = _fallbackHwnd;
        Cancel();

        IntPtr fg = Win32Native.GetForegroundWindow();
        uint fgPid = 0;
        if (fg != IntPtr.Zero)
        {
            Win32Native.GetWindowThreadProcessId(fg, out fgPid);
        }

        if ((fg == IntPtr.Zero || fgPid == _ownPid)
            && fallback != IntPtr.Zero
            && Win32Native.IsWindow(fallback)
            && Win32Native.IsWindowVisible(fallback))
        {
            _tracker.ForceFocusWindow(fallback);
        }
    }

    private static bool IsUsableTopLevelWindow(IntPtr hwnd)
    {
        if (!Win32Native.IsWindow(hwnd) || !Win32Native.IsWindowVisible(hwnd)) return false;
        if (Win32Native.GetAncestor(hwnd, Win32Native.GA_ROOT) != hwnd) return false;

        long exStyle = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
        bool isTool = (exStyle & Win32Native.WS_EX_TOOLWINDOW) != 0;
        bool isApp = (exStyle & Win32Native.WS_EX_APPWINDOW) != 0;
        if (isTool && !isApp) return false;

        if (!Win32Native.GetWindowRect(hwnd, out var rc)) return false;
        return (rc.Right - rc.Left) >= 120 && (rc.Bottom - rc.Top) >= 80;
    }

    private bool MatchesLaunchedApp(IntPtr hwnd)
    {
        Win32Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == _ownPid) return false;

        string? exePath = Win32Native.GetProcessExecutablePath(pid);
        if (string.IsNullOrWhiteSpace(exePath)) return false;

        string resolvedTarget = ResolveTargetStem(_targetPath, out string resolvedFull);
        string exeStem = Path.GetFileNameWithoutExtension(exePath);

        if (!string.IsNullOrWhiteSpace(resolvedFull)
            && exePath.Equals(resolvedFull, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(resolvedTarget)
            && exeStem.Equals(resolvedTarget, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(_appsFolderId))
        {
            string aumidStem = ExtractAumidStem(_appsFolderId);
            if (!string.IsNullOrWhiteSpace(aumidStem)
                && exeStem.Contains(aumidStem, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static string ResolveTargetStem(string? targetPath, out string resolvedFull)
    {
        resolvedFull = string.Empty;
        if (string.IsNullOrWhiteSpace(targetPath)) return string.Empty;

        string raw = targetPath;
        if (raw.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            string resolved = LauncherIndexService.ResolveExecutablePath(raw);
            if (!string.IsNullOrWhiteSpace(resolved)) raw = resolved;
        }

        if (!raw.StartsWith("ms-", StringComparison.OrdinalIgnoreCase)
            && !raw.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
            && !raw.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            resolvedFull = raw;
            try
            {
                return Path.GetFileNameWithoutExtension(raw);
            }
            catch { }
        }

        return string.Empty;
    }

    internal static string ExtractAumidStem(string aumid)
    {
        string lower = aumid.ToLowerInvariant();
        string beforeBang = lower.Split('!')[0];
        string stem = Path.GetFileNameWithoutExtension(beforeBang);
        if (stem.Contains('_')) stem = stem.Split('_')[0];
        if (stem.Contains('.')) stem = stem.Split('.').Last();
        if (string.IsNullOrWhiteSpace(stem) && lower.Contains('!'))
        {
            stem = lower.Split('!').Last();
        }
        return stem;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Cancel();
        _tracker.ExternalForegroundChanged -= OnExternalForegroundChanged;
        _tracker.ExternalWindowCandidate -= OnExternalWindowCandidate;
    }
}
