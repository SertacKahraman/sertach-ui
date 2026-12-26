using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using SertachUI.Native;

namespace SertachUI.Services;

/// <summary>
/// Safely puts Windows Shell_TrayWnd into ABS_AUTOHIDE (freeing the bottom work area natively),
/// renders it zero-opacity + click-through (WS_EX_LAYERED alpha=0 + WS_EX_TRANSPARENT) + SW_HIDE,
/// and hooks EVENT_OBJECT_SHOW on Explorer's PID so moving the cursor to the bottom edge NEVER
/// flashes the native Windows taskbar even for a single frame. Guaranteed full restoration on exit.
/// </summary>
internal sealed class TaskbarGuard : IDisposable
{
    private static readonly object _stateLock = new();
    private static readonly string StateFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "sertachUI",
        "taskbar-state.json");

    private static uint? _savedOriginalState;
    private static readonly Dictionary<IntPtr, long> _savedOriginalExStyles = new();

    private readonly DispatcherTimer _explorerWatchdogTimer;
    private readonly Win32Native.WinEventDelegate _showHookCallback;
    private IntPtr _showHook = IntPtr.Zero;
    private IntPtr _hookedTrayHwnd = IntPtr.Zero;
    private uint _hookedTrayPid;
    private bool _disposed;

    private sealed record PersistedTaskbarState(uint OriginalAppBarState);

    public bool IsTaskbarHidden { get; private set; }
    public bool HideSecondaryTaskbars { get; private set; } = true;

    public void SetHideSecondaryTaskbars(bool hide)
    {
        if (HideSecondaryTaskbars == hide) return;
        HideSecondaryTaskbars = hide;
        if (IsTaskbarHidden)
        {
            ApplySecondaryTaskbarVisibility(show: !hide);
        }
    }

    public TaskbarGuard()
    {
        _showHookCallback = OnTrayShowEvent;
        _explorerWatchdogTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(8000),
        };
        _explorerWatchdogTimer.Tick += (_, _) =>
        {
            if (!IsTaskbarHidden || _disposed) return;

            IntPtr primary = Win32Native.FindWindow("Shell_TrayWnd", null);
            bool explorerRestarted = primary != IntPtr.Zero && primary != _hookedTrayHwnd;
            if (explorerRestarted)
            {
                // Explorer restarted and created a new taskbar HWND -> re-hook and hide immediately
                InstallShowHook(primary);
            }
            if (explorerRestarted || (primary != IntPtr.Zero && Win32Native.IsWindowVisible(primary)))
            {
                ApplyTaskbarVisibility(show: false, includeSecondary: HideSecondaryTaskbars);
            }
        };
    }

    private static uint? TryLoadPersistedState()
    {
        try
        {
            if (!File.Exists(StateFilePath)) return null;
            var parsed = JsonSerializer.Deserialize<PersistedTaskbarState>(File.ReadAllText(StateFilePath));
            return parsed?.OriginalAppBarState;
        }
        catch
        {
            return null;
        }
    }

    private static void SavePersistedState(uint originalState)
    {
        try
        {
            string? dir = Path.GetDirectoryName(StateFilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            if (!File.Exists(StateFilePath))
            {
                string tmp = StateFilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(new PersistedTaskbarState(originalState)));
                File.Move(tmp, StateFilePath, overwrite: true);
            }
        }
        catch { }
    }

    private static void DeletePersistedState()
    {
        try
        {
            if (File.Exists(StateFilePath)) File.Delete(StateFilePath);
        }
        catch { }
    }

    public void HideTaskbar()
    {
        IsTaskbarHidden = true;
        SetWindowsTaskbarAutoHide(enable: true);
        ApplyTaskbarVisibility(show: false, includeSecondary: HideSecondaryTaskbars);

        IntPtr primary = Win32Native.FindWindow("Shell_TrayWnd", null);
        if (primary != IntPtr.Zero)
        {
            InstallShowHook(primary);
        }
        _explorerWatchdogTimer.Start();
    }

    public void RestoreTaskbar()
    {
        IsTaskbarHidden = false;
        _explorerWatchdogTimer.Stop();
        RemoveShowHook();
        SetWindowsTaskbarAutoHide(enable: false);
        ApplyTaskbarVisibility(show: true, includeSecondary: true);
    }

    public bool ToggleTaskbar()
    {
        if (IsTaskbarHidden)
        {
            RestoreTaskbar();
        }
        else
        {
            HideTaskbar();
        }
        return IsTaskbarHidden;
    }

    public static void ForceRestoreImmediate()
    {
        SetWindowsTaskbarAutoHide(enable: false);
        ApplyTaskbarVisibility(show: true, includeSecondary: true);
    }

    private void InstallShowHook(IntPtr primaryTray)
    {
        RemoveShowHook();
        Win32Native.GetWindowThreadProcessId(primaryTray, out uint trayPid);
        if (trayPid == 0) return;

        _hookedTrayHwnd = primaryTray;
        _hookedTrayPid = trayPid;
        _showHook = Win32Native.SetWinEventHook(
            Win32Native.EVENT_OBJECT_SHOW,
            Win32Native.EVENT_OBJECT_SHOW,
            IntPtr.Zero,
            _showHookCallback,
            trayPid,
            0,
            Win32Native.WINEVENT_OUTOFCONTEXT);
    }

    private void RemoveShowHook()
    {
        if (_showHook != IntPtr.Zero)
        {
            Win32Native.UnhookWinEvent(_showHook);
            _showHook = IntPtr.Zero;
        }
        _hookedTrayHwnd = IntPtr.Zero;
        _hookedTrayPid = 0;
    }

    private void OnTrayShowEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (!IsTaskbarHidden || _disposed || hwnd == IntPtr.Zero || idObject != 0 || idChild != 0) return;

        if (hwnd == _hookedTrayHwnd)
        {
            HideSingleTaskbar(hwnd);
            return;
        }

        var cls = new StringBuilder(40);
        Win32Native.GetClassName(hwnd, cls, cls.Capacity);
        string name = cls.ToString();
        if (name.Equals("Shell_TrayWnd", StringComparison.Ordinal)
            || (HideSecondaryTaskbars && name.Equals("Shell_SecondaryTrayWnd", StringComparison.Ordinal)))
        {
            HideSingleTaskbar(hwnd);
        }
        else if (name.Equals("TopLevelWindowForOverflowXamlIsland", StringComparison.Ordinal))
        {
            // Keep Windows 11 native tray overflow zero-opacity & click-through (without SW_HIDE)
            // so SertachUI's System Tray drawer can invoke its UIA items with zero visual flash.
            MakeOverflowInvisible(hwnd);
        }
    }

    private static void SetWindowsTaskbarAutoHide(bool enable)
    {
        IntPtr primary = Win32Native.FindWindow("Shell_TrayWnd", null);
        if (primary == IntPtr.Zero) return;

        var data = new Win32Native.APPBARDATA
        {
            cbSize = Marshal.SizeOf<Win32Native.APPBARDATA>(),
            hWnd = primary,
        };

        if (enable)
        {
            uint targetOriginal;
            lock (_stateLock)
            {
                if (_savedOriginalState == null)
                {
                    uint? persisted = TryLoadPersistedState();
                    if (persisted.HasValue)
                    {
                        _savedOriginalState = persisted.Value;
                    }
                    else
                    {
                        _savedOriginalState = Win32Native.SHAppBarMessage(Win32Native.ABM_GETSTATE, ref data);
                        SavePersistedState(_savedOriginalState.Value);
                    }
                }
                targetOriginal = _savedOriginalState.Value;
            }
            data.lParam = new IntPtr((long)(targetOriginal | Win32Native.ABS_AUTOHIDE));
            Win32Native.SHAppBarMessage(Win32Native.ABM_SETSTATE, ref data);
        }
        else
        {
            uint? toRestore;
            lock (_stateLock)
            {
                toRestore = _savedOriginalState ?? TryLoadPersistedState();
                _savedOriginalState = null;
            }
            if (toRestore != null)
            {
                data.lParam = new IntPtr((long)toRestore.Value);
                Win32Native.SHAppBarMessage(Win32Native.ABM_SETSTATE, ref data);
            }
            DeletePersistedState();
        }
    }

    private static void ApplyTaskbarVisibility(bool show, bool includeSecondary = true)
    {
        IntPtr primary = Win32Native.FindWindow("Shell_TrayWnd", null);
        if (primary != IntPtr.Zero)
        {
            if (show) RestoreSingleTaskbar(primary);
            else HideSingleTaskbar(primary);
        }

        if (includeSecondary)
        {
            ApplySecondaryTaskbarVisibility(show);
        }

        if (show)
        {
            RestoreOverflowWindows();
        }
    }

    private static void ApplySecondaryTaskbarVisibility(bool show)
    {
        IntPtr secondary = IntPtr.Zero;
        while (true)
        {
            secondary = Win32Native.FindWindowEx(IntPtr.Zero, secondary, "Shell_SecondaryTrayWnd", null);
            if (secondary == IntPtr.Zero) break;
            if (show) RestoreSingleTaskbar(secondary);
            else HideSingleTaskbar(secondary);
        }
    }

    private static void MakeOverflowInvisible(IntPtr hwnd)
    {
        long currentEx = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
        long baseline = currentEx & ~(long)(Win32Native.WS_EX_LAYERED | Win32Native.WS_EX_TRANSPARENT);
        lock (_stateLock)
        {
            if (!_savedOriginalExStyles.ContainsKey(hwnd))
            {
                _savedOriginalExStyles[hwnd] = baseline;
            }
        }

        long hiddenEx = currentEx | Win32Native.WS_EX_LAYERED | Win32Native.WS_EX_TRANSPARENT;
        if (hiddenEx != currentEx)
        {
            Win32Native.SetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(hiddenEx));
        }
        Win32Native.SetLayeredWindowAttributes(hwnd, 0, 0, Win32Native.LWA_ALPHA);
    }

    private static void RestoreOverflowWindows()
    {
        Win32Native.EnumWindows((hwnd, _) =>
        {
            var sb = new StringBuilder(64);
            Win32Native.GetClassName(hwnd, sb, sb.Capacity);
            if (!sb.ToString().Equals("TopLevelWindowForOverflowXamlIsland", StringComparison.Ordinal))
            {
                return true;
            }

            long currentEx = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
            if ((currentEx & Win32Native.WS_EX_LAYERED) != 0)
            {
                Win32Native.SetLayeredWindowAttributes(hwnd, 0, 255, Win32Native.LWA_ALPHA);
            }

            long? originalEx = null;
            lock (_stateLock)
            {
                if (_savedOriginalExStyles.TryGetValue(hwnd, out long saved))
                {
                    originalEx = saved;
                    _savedOriginalExStyles.Remove(hwnd);
                }
            }

            if (originalEx.HasValue)
            {
                long cleanedOriginal = originalEx.Value & ~(long)(Win32Native.WS_EX_TRANSPARENT | Win32Native.WS_EX_LAYERED);
                Win32Native.SetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(cleanedOriginal));
            }
            else
            {
                long cleanedEx = currentEx & ~(long)(Win32Native.WS_EX_TRANSPARENT | Win32Native.WS_EX_LAYERED);
                if (cleanedEx != currentEx)
                {
                    Win32Native.SetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(cleanedEx));
                }
            }
            return true;
        }, IntPtr.Zero);
    }

    private static void HideSingleTaskbar(IntPtr hwnd)
    {
        long currentEx = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
        long baseline = currentEx & ~(long)(Win32Native.WS_EX_LAYERED | Win32Native.WS_EX_TRANSPARENT);
        lock (_stateLock)
        {
            if (!_savedOriginalExStyles.ContainsKey(hwnd))
            {
                _savedOriginalExStyles[hwnd] = baseline;
            }
        }

        long hiddenEx = currentEx | Win32Native.WS_EX_LAYERED | Win32Native.WS_EX_TRANSPARENT;
        if (hiddenEx != currentEx)
        {
            Win32Native.SetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(hiddenEx));
        }

        // Zero opacity guarantees Explorer can NEVER flash a single frame when the cursor touches the screen edge
        Win32Native.SetLayeredWindowAttributes(hwnd, 0, 0, Win32Native.LWA_ALPHA);

        if (Win32Native.IsWindowVisible(hwnd))
        {
            Win32Native.ShowWindow(hwnd, Win32Native.SW_HIDE);
        }
    }

    private static void RestoreSingleTaskbar(IntPtr hwnd)
    {
        long currentEx = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
        if ((currentEx & Win32Native.WS_EX_LAYERED) != 0)
        {
            Win32Native.SetLayeredWindowAttributes(hwnd, 0, 255, Win32Native.LWA_ALPHA);
        }

        long? originalEx = null;
        lock (_stateLock)
        {
            if (_savedOriginalExStyles.TryGetValue(hwnd, out long saved))
            {
                originalEx = saved;
                _savedOriginalExStyles.Remove(hwnd);
            }
        }

        if (originalEx.HasValue)
        {
            long cleanedOriginal = originalEx.Value & ~(long)(Win32Native.WS_EX_TRANSPARENT | Win32Native.WS_EX_LAYERED);
            Win32Native.SetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(cleanedOriginal));
        }
        else
        {
            long cleanedEx = currentEx & ~(long)(Win32Native.WS_EX_TRANSPARENT | Win32Native.WS_EX_LAYERED);
            if (cleanedEx != currentEx)
            {
                Win32Native.SetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(cleanedEx));
            }
        }

        Win32Native.SetWindowPos(
            hwnd,
            IntPtr.Zero,
            0,
            0,
            0,
            0,
            Win32Native.SWP_NOMOVE | Win32Native.SWP_NOSIZE | Win32Native.SWP_NOZORDER | Win32Native.SWP_NOACTIVATE | Win32Native.SWP_FRAMECHANGED);

        if (!Win32Native.IsWindowVisible(hwnd))
        {
            Win32Native.ShowWindow(hwnd, Win32Native.SW_SHOW);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RestoreTaskbar();
    }
}
