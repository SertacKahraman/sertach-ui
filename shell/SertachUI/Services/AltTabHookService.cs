using System.Runtime.InteropServices;
using System.Windows.Threading;
using SertachUI.Native;

namespace SertachUI.Services;

/// <summary>
/// Event-driven WH_KEYBOARD_LL hook that intercepts Alt+Tab / Alt+Shift+Tab and standalone Win key
/// presses cleanly with 0% idle CPU and guarantees modifier keys never get stuck.
/// </summary>
internal sealed class AltTabHookService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Win32Native.LowLevelKeyboardProc _hookProc;
    private IntPtr _hookHandle;
    private bool _altTabEnabled;
    private bool _winKeyEnabled;
    private bool _winVEnabled;
    private string _clipboardHotkey = "Win+V";
    private bool _screenshotMonitorEnabled;
    private bool _winKeyDown;
    private bool _winComboUsed;
    private bool _swallowVKeyUp;
    private bool _disposed;

    public volatile bool IsSwitcherOpen;
    public volatile bool IsSearchMode;

    public event Action<bool>? TabPressed;
    public event Action? AltReleased;
    public event Action<int>? StepRequested;
    public event Action<int>? RowStepRequested;
    public event Action? CloseSelectedRequested;
    public event Action? CommitRequested;
    public event Action? CancelRequested;
    public event Action<uint>? SearchTriggerRequested;
    public event Action? WinKeyPressed;
    public event Action? WinVKeyPressed;
    public event Action? ScreenshotHotkeyPressed;

    public AltTabHookService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _hookProc = HookCallback;
    }

    public bool IsHookInstalled => _hookHandle != IntPtr.Zero;

    public void SetEnabled(bool enabled) => SetAltTabEnabled(enabled);

    public void SetAltTabEnabled(bool enabled)
    {
        if (_disposed) return;
        _altTabEnabled = enabled;
        if (!enabled)
        {
            IsSwitcherOpen = false;
            IsSearchMode = false;
        }
        SyncHookRegistration();
    }

    public void SetWinKeyEnabled(bool enabled)
    {
        if (_disposed) return;
        _winKeyEnabled = enabled;
        if (!enabled)
        {
            _winKeyDown = false;
            _winComboUsed = false;
        }
        SyncHookRegistration();
    }

    public void SetWinVEnabled(bool enabled)
    {
        if (_disposed) return;
        _winVEnabled = enabled;
        if (!enabled)
        {
            _swallowVKeyUp = false;
        }
        SyncHookRegistration();
    }

    public void SetClipboardHotkey(string? hotkey)
    {
        if (_disposed) return;
        _clipboardHotkey = hotkey switch
        {
            "Ctrl+Shift+V" => "Ctrl+Shift+V",
            "Alt+V" => "Alt+V",
            _ => "Win+V",
        };
    }

    public void SetScreenshotMonitorEnabled(bool enabled)
    {
        if (_disposed) return;
        _screenshotMonitorEnabled = enabled;
        SyncHookRegistration();
    }

    private void SyncHookRegistration()
    {
        if (_altTabEnabled || _winKeyEnabled || _winVEnabled || _screenshotMonitorEnabled) InstallHook();
        else UninstallHook();
    }

    private void InstallHook()
    {
        if (_hookHandle != IntPtr.Zero) return;
        IntPtr hMod = Win32Native.GetModuleHandle(null);
        _hookHandle = Win32Native.SetWindowsHookEx(Win32Native.WH_KEYBOARD_LL, _hookProc, hMod, 0);
        if (_hookHandle != IntPtr.Zero)
        {
            ShellLogger.Info("AltTabHookService started (WH_KEYBOARD_LL installed, 0 idle CPU).");
        }
        else
        {
            int err = Marshal.GetLastWin32Error();
            ShellLogger.Error($"AltTabHookService failed to install WH_KEYBOARD_LL (error={err}).");
        }
    }

    private void UninstallHook()
    {
        if (_hookHandle == IntPtr.Zero) return;
        Win32Native.UnhookWindowsHookEx(_hookHandle);
        _hookHandle = IntPtr.Zero;
        ShellLogger.Info("AltTabHookService stopped (WH_KEYBOARD_LL uninstalled).");
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0 || _disposed)
        {
            return Win32Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var info = Marshal.PtrToStructure<Win32Native.KBDLLHOOKSTRUCT>(lParam);
        if ((info.flags & Win32Native.LLKHF_INJECTED) != 0)
        {
            return Win32Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        uint msg = (uint)wParam.ToInt64();
        uint vk = info.vkCode;

        bool altDown = (info.flags & Win32Native.LLKHF_ALTDOWN) != 0
            || (Win32Native.GetAsyncKeyState(Win32Native.VK_MENU) & 0x8000) != 0;
        bool ctrlDown = (Win32Native.GetAsyncKeyState(Win32Native.VK_CONTROL) & 0x8000) != 0;
        bool winDown = (Win32Native.GetAsyncKeyState(Win32Native.VK_LWIN) & 0x8000) != 0
            || (Win32Native.GetAsyncKeyState(Win32Native.VK_RWIN) & 0x8000) != 0;
        bool shiftDown = (Win32Native.GetAsyncKeyState(Win32Native.VK_SHIFT) & 0x8000) != 0;
        bool isWinVk = vk is Win32Native.VK_LWIN or Win32Native.VK_RWIN;

        if (msg is Win32Native.WM_KEYDOWN or Win32Native.WM_SYSKEYDOWN)
        {
            if (_winKeyEnabled && !IsSwitcherOpen)
            {
                if (isWinVk)
                {
                    if (!altDown && !ctrlDown && !shiftDown)
                    {
                        _winKeyDown = true;
                        _winComboUsed = false;
                    }
                    else
                    {
                        _winComboUsed = true;
                    }
                    // Never block Win keydown so Win+E, Win+R, Win+D, Win+Shift+S, Win+Arrows stay native.
                    return Win32Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                }
                else if (_winKeyDown)
                {
                    _winComboUsed = true;
                }
            }

            if (_screenshotMonitorEnabled && !IsSwitcherOpen &&
                (vk == Win32Native.VK_SNAPSHOT || (vk == Win32Native.VK_S && winDown && shiftDown && !altDown && !ctrlDown)))
            {
                _dispatcher.BeginInvoke(() => ScreenshotHotkeyPressed?.Invoke(), DispatcherPriority.Background);
            }

            if (_winVEnabled && !IsSwitcherOpen && vk == Win32Native.VK_V)
            {
                bool matched = _clipboardHotkey switch
                {
                    "Ctrl+Shift+V" => ctrlDown && shiftDown && !altDown && !winDown,
                    "Alt+V" => altDown && !ctrlDown && !shiftDown && !winDown,
                    _ => winDown && !altDown && !ctrlDown && !shiftDown,
                };
                if (matched)
                {
                    if (_clipboardHotkey == "Win+V")
                    {
                        _winComboUsed = true;
                        Win32Native.SendKeyCombo(0xE8);
                    }
                    _swallowVKeyUp = true;
                    _dispatcher.BeginInvoke(() => WinVKeyPressed?.Invoke(), DispatcherPriority.Input);
                    return new IntPtr(1);
                }
            }

            if (_altTabEnabled && vk == Win32Native.VK_TAB && altDown && !ctrlDown && !winDown)
            {
                IsSwitcherOpen = true;
                bool reverse = shiftDown;
                _dispatcher.BeginInvoke(() => TabPressed?.Invoke(reverse), DispatcherPriority.Input);
                return new IntPtr(1);
            }

            if (_altTabEnabled && IsSwitcherOpen)
            {
                if (vk == Win32Native.VK_ESCAPE)
                {
                    _dispatcher.BeginInvoke(() => CancelRequested?.Invoke(), DispatcherPriority.Input);
                    return new IntPtr(1);
                }

                if (altDown && !IsSearchMode)
                {
                    switch (vk)
                    {
                        case Win32Native.VK_LEFT:
                            _dispatcher.BeginInvoke(() => StepRequested?.Invoke(-1), DispatcherPriority.Input);
                            return new IntPtr(1);
                        case Win32Native.VK_RIGHT:
                            _dispatcher.BeginInvoke(() => StepRequested?.Invoke(1), DispatcherPriority.Input);
                            return new IntPtr(1);
                        case Win32Native.VK_UP:
                            _dispatcher.BeginInvoke(() => RowStepRequested?.Invoke(-1), DispatcherPriority.Input);
                            return new IntPtr(1);
                        case Win32Native.VK_DOWN:
                            _dispatcher.BeginInvoke(() => RowStepRequested?.Invoke(1), DispatcherPriority.Input);
                            return new IntPtr(1);
                        case Win32Native.VK_DELETE:
                            _dispatcher.BeginInvoke(() => CloseSelectedRequested?.Invoke(), DispatcherPriority.Input);
                            return new IntPtr(1);
                        case Win32Native.VK_RETURN:
                            _dispatcher.BeginInvoke(() => CommitRequested?.Invoke(), DispatcherPriority.Input);
                            return new IntPtr(1);
                    }

                    if (vk == Win32Native.VK_SPACE || vk is >= 0x41 and <= 0x5A || vk is >= 0xBA and <= 0xDF)
                    {
                        IsSearchMode = true;
                        uint triggerVk = vk;
                        _dispatcher.BeginInvoke(() => SearchTriggerRequested?.Invoke(triggerVk), DispatcherPriority.Input);
                        return new IntPtr(1);
                    }
                }
            }
        }
        else if (msg is Win32Native.WM_KEYUP or Win32Native.WM_SYSKEYUP)
        {
            if (vk == Win32Native.VK_V && _swallowVKeyUp)
            {
                _swallowVKeyUp = false;
                return new IntPtr(1);
            }

            if (_winKeyEnabled && !IsSwitcherOpen && isWinVk)
            {
                bool trigger = _winKeyDown && !_winComboUsed;
                _winKeyDown = false;
                _winComboUsed = false;
                if (trigger)
                {
                    // Unassigned synthetic VK suppresses stock Explorer Start Menu while cleanly releasing Win.
                    Win32Native.SendKeyCombo(0xE8);
                    _dispatcher.BeginInvoke(() => WinKeyPressed?.Invoke(), DispatcherPriority.Input);
                }
                return Win32Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
            }

            if (_altTabEnabled && IsSwitcherOpen && vk is Win32Native.VK_LMENU or Win32Native.VK_RMENU or Win32Native.VK_MENU)
            {
                if (!IsSearchMode)
                {
                    _dispatcher.BeginInvoke(() => AltReleased?.Invoke(), DispatcherPriority.Input);
                }
                // Always let Alt keyup pass through so Alt can never get stuck.
                return Win32Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
            }
        }

        return Win32Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _altTabEnabled = false;
        _winKeyEnabled = false;
        _winVEnabled = false;
        _screenshotMonitorEnabled = false;
        _winKeyDown = false;
        _winComboUsed = false;
        _swallowVKeyUp = false;
        IsSwitcherOpen = false;
        IsSearchMode = false;
        UninstallHook();
    }
}
