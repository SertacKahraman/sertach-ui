using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using SertachUI.Models;
using SertachUI.Native;
using SertachUI.Services;
using SertachUI.Widgets;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using Point = System.Windows.Point;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Windows;

/// <summary>
/// Renders live Windows Shell right-click context menus (ShellMenuSessionDto) inside crisp native WPF
/// cascading Popups with real Shell icons, shortcuts, separators, danger highlights, and lazy submenus.
/// </summary>
internal sealed class DesktopContextMenuHost : IDisposable
{
    private readonly ShellController _controller;
    private readonly Window _ownerWindow;
    private readonly List<Popup> _openPopups = new();
    private readonly List<Win32Native.RECT> _popupScreenRects = new();
    private readonly Win32Native.LowLevelMouseProc _mouseHookProc;
    private readonly DispatcherTimer _subOpenTimer;
    private IntPtr _mouseHookHandle;
    private int _activeSessionId;
    private bool _isLight;
    private (int Depth, ShellMenuItemDto Item, FrameworkElement Anchor)? _pendingSub;
    private bool _disposed;

    public DesktopContextMenuHost(ShellController controller, Window ownerWindow)
    {
        _controller = controller;
        _ownerWindow = ownerWindow;
        _mouseHookProc = MouseHookCallback;
        _subOpenTimer = new DispatcherTimer(DispatcherPriority.Input, ownerWindow.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(110),
        };
        _subOpenTimer.Tick += (_, _) =>
        {
            _subOpenTimer.Stop();
            if (_pendingSub.HasValue)
            {
                var p = _pendingSub.Value;
                _pendingSub = null;
                OpenSubmenuPanel(p.Depth, p.Item, p.Anchor);
            }
        };
    }

    private void InstallMouseHook()
    {
        if (_mouseHookHandle != IntPtr.Zero) return;
        IntPtr hMod = Win32Native.GetModuleHandle(null);
        _mouseHookHandle = Win32Native.SetWindowsHookEx(Win32Native.WH_MOUSE_LL, _mouseHookProc, hMod, 0);
    }

    private void UninstallMouseHook()
    {
        if (_mouseHookHandle == IntPtr.Zero) return;
        Win32Native.UnhookWindowsHookEx(_mouseHookHandle);
        _mouseHookHandle = IntPtr.Zero;
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && !_disposed && _openPopups.Count > 0)
        {
            uint msg = (uint)wParam.ToInt64();
            if (msg is Win32Native.WM_LBUTTONDOWN or Win32Native.WM_RBUTTONDOWN or Win32Native.WM_MBUTTONDOWN)
            {
                var info = Marshal.PtrToStructure<Win32Native.MSLLHOOKSTRUCT>(lParam);
                int px = info.pt.X;
                int py = info.pt.Y;
                bool insideAny = false;
                for (int i = 0; i < _popupScreenRects.Count; i++)
                {
                    var r = _popupScreenRects[i];
                    if (px >= r.Left && px <= r.Right && py >= r.Top && py <= r.Bottom)
                    {
                        insideAny = true;
                        break;
                    }
                }
                if (!insideAny)
                {
                    _ownerWindow.Dispatcher.BeginInvoke(Close);
                }
            }
        }
        return Win32Native.CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
    }

    private void RefreshPopupScreenRects()
    {
        _popupScreenRects.Clear();
        for (int i = 0; i < _openPopups.Count; i++)
        {
            var popup = _openPopups[i];
            if (!popup.IsOpen || popup.Child == null) continue;
            if (PresentationSource.FromVisual(popup.Child) is HwndSource src && src.Handle != IntPtr.Zero)
            {
                if (Win32Native.GetWindowRect(src.Handle, out var rc))
                {
                    _popupScreenRects.Add(rc);
                }
            }
        }
    }

    private void OnOwnerPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _openPopups.Count > 0)
        {
            e.Handled = true;
            Close();
        }
    }

    public bool IsOpen => _openPopups.Count > 0;

    public void Show(ShellMenuSessionDto session, bool isLight)
    {
        Close();
        if (_disposed || session == null) return;

        _activeSessionId = session.SessionId;
        _isLight = isLight;

        var mon = MonitorService.GetTargetMonitor();
        double screenX = _ownerWindow.Left + session.X;
        double screenY = _ownerWindow.Top + session.Y;

        const double shadowPadX = 10;
        const double shadowPadTop = 6;
        const double shadowPadBot = 12;

        double sx = mon.DpiScaleX > 0 ? mon.DpiScaleX : 1.0;
        double sy = mon.DpiScaleY > 0 ? mon.DpiScaleY : 1.0;
        var popup = BuildPanelPopup(session.Items, session.Title, depth: 0, mon.DipLeft, mon.DipTop, mon.DipWidth, mon.DipHeight);
        popup.Placement = PlacementMode.AbsolutePoint;
        popup.HorizontalOffset = SnapDip(Math.Clamp(screenX - shadowPadX, mon.DipLeft + 10 - shadowPadX, Math.Max(mon.DipLeft + 10 - shadowPadX, mon.DipRight - 256 - shadowPadX)), sx);
        popup.VerticalOffset = SnapDip(Math.Clamp(screenY - shadowPadTop, mon.DipTop + 10 - shadowPadTop, Math.Max(mon.DipTop + 10 - shadowPadTop, mon.DipBottom - 360 - shadowPadTop)), sy);
        popup.StaysOpen = true;
        popup.Closed += (_, _) =>
        {
            if (_openPopups.Count > 0 && ReferenceEquals(_openPopups[0], popup))
            {
                Close();
            }
        };

        _openPopups.Add(popup);
        _ownerWindow.PreviewKeyDown += OnOwnerPreviewKeyDown;
        popup.IsOpen = true;
        InstallMouseHook();
        RefreshPopupScreenRects();

        // Re-clamp precisely once rendered size is known so tall folder menus never clip bottom edge
        popup.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (popup.Child is FrameworkElement fe && popup.IsOpen)
            {
                double panelW = Math.Max(0, fe.ActualWidth - (shadowPadX * 2));
                double panelH = Math.Max(0, fe.ActualHeight - (shadowPadTop + shadowPadBot));
                double padTop = _controller.PinnedStore.Settings.InvertedLayout ? 62 : 12;
                double padBot = _controller.PinnedStore.Settings.InvertedLayout ? 16 : 64;
                double maxL = Math.Max(mon.DipLeft + 10, mon.DipRight - panelW - 12);
                double maxT = Math.Max(mon.DipTop + padTop, mon.DipBottom - panelH - padBot);
                popup.HorizontalOffset = SnapDip(Math.Clamp(screenX, mon.DipLeft + 12, maxL) - shadowPadX, sx);
                popup.VerticalOffset = SnapDip(Math.Clamp(screenY, mon.DipTop + padTop, maxT) - shadowPadTop, sy);
                RefreshPopupScreenRects();
            }
        });
    }

    public void Close()
    {
        _subOpenTimer.Stop();
        _pendingSub = null;
        UninstallMouseHook();
        _ownerWindow.PreviewKeyDown -= OnOwnerPreviewKeyDown;
        _popupScreenRects.Clear();
        int sid = _activeSessionId;
        _activeSessionId = 0;

        for (int i = _openPopups.Count - 1; i >= 0; i--)
        {
            _openPopups[i].IsOpen = false;
        }
        _openPopups.Clear();

        if (sid > 0)
        {
            _controller.ShellContextMenu.CloseSession(sid);
        }
    }

    private void CloseFromDepth(int minDepth)
    {
        while (_openPopups.Count > minDepth)
        {
            var last = _openPopups[^1];
            _openPopups.RemoveAt(_openPopups.Count - 1);
            last.IsOpen = false;
        }
        RefreshPopupScreenRects();
    }

    private void OpenSubmenuPanel(int parentDepth, ShellMenuItemDto item, FrameworkElement anchor)
    {
        if (parentDepth >= 3 || string.IsNullOrEmpty(item.SubmenuKey) || _activeSessionId <= 0) return;
        CloseFromDepth(parentDepth + 1);

        var children = item.Children;
        if (children == null)
        {
            children = _controller.ShellContextMenu.ExpandSubmenu(_activeSessionId, item.SubmenuKey);
            item.Children = children;
        }

        if (children.Count == 0 || children.All(c => c.Kind == "separator" || c.Disabled))
        {
            return;
        }

        var mon = MonitorService.GetTargetMonitor();
        var topLeft = anchor.PointToScreen(new Point(0, 0));
        double dipScaleX = mon.DpiScaleX;
        double dipScaleY = mon.DpiScaleY;
        double anchorLeft = topLeft.X / dipScaleX;
        double anchorRight = anchorLeft + anchor.ActualWidth;
        double anchorTop = topLeft.Y / dipScaleY;

        const double shadowPadX = 10;
        const double shadowPadTop = 6;
        const double shadowPadBot = 12;

        var subPopup = BuildPanelPopup(children, null, parentDepth + 1, mon.DipLeft, mon.DipTop, mon.DipWidth, mon.DipHeight);
        subPopup.Placement = PlacementMode.AbsolutePoint;
        subPopup.HorizontalOffset = SnapDip(anchorRight - 2 - shadowPadX, dipScaleX);
        subPopup.VerticalOffset = SnapDip(anchorTop - 5 - shadowPadTop, dipScaleY);
        subPopup.StaysOpen = true;
        _openPopups.Add(subPopup);
        subPopup.IsOpen = true;
        RefreshPopupScreenRects();

        subPopup.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (subPopup.Child is FrameworkElement fe && subPopup.IsOpen)
            {
                double panelW = Math.Max(0, fe.ActualWidth - (shadowPadX * 2));
                double panelH = Math.Max(0, fe.ActualHeight - (shadowPadTop + shadowPadBot));
                double padTop = _controller.PinnedStore.Settings.InvertedLayout ? 62 : 12;
                double padBot = _controller.PinnedStore.Settings.InvertedLayout ? 16 : 64;
                bool fitsRight = anchorRight + panelW + 12 <= mon.DipRight;
                double rawX = (fitsRight
                    ? anchorRight - 2
                    : Math.Max(mon.DipLeft + 12, anchorLeft - panelW + 2)) - shadowPadX;
                double rawY = Math.Clamp(anchorTop - 5, mon.DipTop + padTop, Math.Max(mon.DipTop + padTop, mon.DipBottom - panelH - padBot)) - shadowPadTop;
                subPopup.HorizontalOffset = SnapDip(rawX, dipScaleX);
                subPopup.VerticalOffset = SnapDip(rawY, dipScaleY);
                RefreshPopupScreenRects();
            }
        });
    }

    private Popup BuildPanelPopup(
        IReadOnlyList<ShellMenuItemDto> items,
        string? title,
        int depth,
        double monL,
        double monT,
        double monW,
        double monH)
    {
        var bg = _isLight ? WidgetVisualHelper.SolidAlpha(242, 248, 249, 252) : WidgetVisualHelper.SolidAlpha(242, 26, 28, 34);
        var brd = _isLight ? WidgetVisualHelper.SolidAlpha(28, 15, 23, 42) : WidgetVisualHelper.SolidAlpha(32, 255, 255, 255);
        var divBrush = _isLight ? WidgetVisualHelper.SolidAlpha(22, 0, 0, 0) : WidgetVisualHelper.SolidAlpha(22, 255, 255, 255);
        var fg = _isLight ? WidgetVisualHelper.Solid("#111827") : WidgetVisualHelper.Solid("#F3F4F6");
        var mutedFg = _isLight ? WidgetVisualHelper.SolidAlpha(142, 0, 0, 0) : WidgetVisualHelper.SolidAlpha(142, 255, 255, 255);
        var hoverBg = _isLight ? WidgetVisualHelper.SolidAlpha(16, 0, 0, 0) : WidgetVisualHelper.SolidAlpha(22, 255, 255, 255);
        var dangerFg = _isLight ? WidgetVisualHelper.Solid("#E11D48") : WidgetVisualHelper.Solid("#FB7185");
        var dangerHover = _isLight ? WidgetVisualHelper.SolidAlpha(28, 244, 63, 94) : WidgetVisualHelper.SolidAlpha(36, 244, 63, 94);

        var stack = new StackPanel();
        if (!string.IsNullOrWhiteSpace(title))
        {
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontFamily = WidgetVisualHelper.UiFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = mutedFg,
                Padding = new Thickness(10, 5, 10, 4),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 280,
            });
            stack.Children.Add(new Border { Height = 1, Background = divBrush, Margin = new Thickness(6, 2, 6, 3) });
        }

        if (items.Count == 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "—",
                FontFamily = WidgetVisualHelper.UiFont,
                FontSize = 12,
                Foreground = mutedFg,
                Padding = new Thickness(12, 6, 12, 6),
            });
        }
        else
        {
            foreach (var item in items)
            {
                if (item.Kind == "separator")
                {
                    stack.Children.Add(new Border { Height = 1, Background = divBrush, Margin = new Thickness(6, 4, 6, 4) });
                    continue;
                }

                bool isSub = item.Kind == "submenu" && !string.IsNullOrEmpty(item.SubmenuKey);
                bool isDanger = !item.Disabled && IsDangerItem(item);

                var row = new Grid { MinWidth = 216, MaxWidth = 294 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                UIElement iconEl;
                if (item.Checked)
                {
                    iconEl = WidgetVisualHelper.MakeFluentGlyph("\uE73E", 10.5, WidgetVisualHelper.Solid(_isLight ? "#0284C7" : "#38BDF8"));
                }
                else if (!string.IsNullOrWhiteSpace(item.IconDataUrl))
                {
                    var bmp = WidgetVisualHelper.DecodeDataUrlToBitmap(item.IconDataUrl, 32);
                    iconEl = bmp != null
                        ? new Image { Source = bmp, Width = 15, Height = 15, Stretch = Stretch.Uniform }
                        : new Border();
                }
                else
                {
                    string? glyph = GetFallbackGlyph(item);
                    iconEl = glyph != null
                        ? WidgetVisualHelper.MakeFluentGlyph(glyph, 11.5, isDanger ? dangerFg : fg)
                        : new Border();
                }
                Grid.SetColumn(iconEl, 0);
                row.Children.Add(iconEl);

                var lbl = new TextBlock
                {
                    Text = item.Label,
                    FontFamily = WidgetVisualHelper.UiFont,
                    FontSize = 12.2,
                    FontWeight = item.IsDefault ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = isDanger ? dangerFg : fg,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 12, 0),
                };
                Grid.SetColumn(lbl, 1);
                row.Children.Add(lbl);

                if (isSub)
                {
                    var chev = WidgetVisualHelper.MakeFluentGlyph("\uE76C", 9.5, mutedFg);
                    Grid.SetColumn(chev, 2);
                    row.Children.Add(chev);
                }
                else if (!string.IsNullOrWhiteSpace(item.Shortcut))
                {
                    var sc = new TextBlock
                    {
                        Text = item.Shortcut,
                        FontFamily = WidgetVisualHelper.UiFont,
                        FontSize = 10.8,
                        Foreground = mutedFg,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    Grid.SetColumn(sc, 2);
                    row.Children.Add(sc);
                }

                var btn = WidgetVisualHelper.CreatePlainButton(
                    row,
                    () =>
                    {
                        if (item.Disabled || isSub) return;
                        int sid = _activeSessionId;
                        int cmdId = item.Id;
                        _activeSessionId = 0; // Prevent double CloseSession after InvokeCommand
                        Close();
                        if (sid > 0) _controller.ShellContextMenu.InvokeCommand(sid, cmdId);
                    },
                    bg: Brushes.Transparent,
                    hoverBg: item.Disabled ? Brushes.Transparent : (isDanger ? dangerHover : hoverBg),
                    radius: new CornerRadius(7),
                    padding: new Thickness(8, 5, 8, 5));
                btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                btn.Opacity = item.Disabled ? 0.42 : 1.0;
                btn.Cursor = item.Disabled ? Cursors.Arrow : Cursors.Hand;

                var capturedItem = item;
                btn.MouseEnter += (_, _) =>
                {
                    if (capturedItem.Disabled) return;
                    _subOpenTimer.Stop();
                    if (isSub)
                    {
                        _pendingSub = (depth, capturedItem, btn);
                        _subOpenTimer.Start();
                    }
                    else
                    {
                        _pendingSub = null;
                        CloseFromDepth(depth + 1);
                    }
                };

                stack.Children.Add(btn);
            }
        }

        double padTop = _controller.PinnedStore.Settings.InvertedLayout ? 62 : 12;
        double padBot = _controller.PinnedStore.Settings.InvertedLayout ? 16 : 64;
        double maxH = Math.Max(180, monH - padTop - padBot - 20);
        stack.Margin = new Thickness(0, 0, 2, 0);
        var scroller = new ScrollViewer
        {
            Content = stack,
            MaxHeight = maxH,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        var shadowEffect = new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 22,
            ShadowDepth = 6,
            Opacity = _isLight ? 0.2 : 0.45,
            RenderingBias = RenderingBias.Performance,
        };
        shadowEffect.Freeze();

        var shadowLayer = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = bg,
            IsHitTestVisible = false,
            Effect = shadowEffect,
        };

        var panel = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = bg,
            BorderBrush = brd,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6),
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
            Child = scroller,
        };
        TextOptions.SetTextFormattingMode(panel, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(panel, TextRenderingMode.ClearType);

        var root = new Grid
        {
            Margin = new Thickness(10, 6, 10, 12),
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
        };
        root.Children.Add(shadowLayer);
        root.Children.Add(panel);
        root.PreviewKeyDown += OnOwnerPreviewKeyDown;

        var popup = new Popup
        {
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            Child = root,
        };
        popup.Closed += (_, _) => root.PreviewKeyDown -= OnOwnerPreviewKeyDown;
        return popup;
    }

    private static double SnapDip(double value, double dpiScale) =>
        dpiScale > 0 ? Math.Round(value * dpiScale) / dpiScale : Math.Round(value);

    private static bool IsDangerItem(ShellMenuItemDto item)
    {
        string v = (item.Verb ?? string.Empty).ToLowerInvariant();
        if (v is "delete" or "empty") return true;
        string lbl = item.Label.ToLowerInvariant();
        return lbl is "delete" or "sil" || lbl.Contains("empty recycle bin") || lbl.Contains("boşalt");
    }

    private static string? GetFallbackGlyph(ShellMenuItemDto item)
    {
        string v = (item.Verb ?? string.Empty).ToLowerInvariant();
        string l = item.Label.ToLowerInvariant();
        if (v is "view" or "view-icons" or "view-widgets" || l == "görünüm") return "\uE80A";
        if (v == "sort" || l.StartsWith("sıralama")) return "\uE8CB";
        if (v == "refresh" || l == "yenile") return "\uE72C";
        if (v is "delete" or "empty" || l == "sil" || l.Contains("boşalt")) return "\uE74D";
        if (v == "cut" || l == "kes") return "\uE8C6";
        if (v == "copy" || l.StartsWith("kopyala")) return "\uE8C8";
        if (v is "paste" or "pastelink" || l.StartsWith("yapıştır")) return "\uE77F";
        if (v == "rename" || l.Contains("yeniden adlandır")) return "\uE8AC";
        if (v == "properties" || l == "özellikler") return "\uE713";
        if (v == "runas" || l.Contains("yönetici")) return "\uEA18";
        if (v == "open" || l == "aç") return "\uE8E5";
        if (v == "edit" || l.StartsWith("düzenle")) return "\uE70F";
        if (v == "link" || l.Contains("kısayol")) return "\uE71B";
        if (l is "yeni" or "new") return "\uE8F4";
        if (l.Contains("görüntü") || l.Contains("display")) return "\uE7F4";
        if (l.Contains("kişiselleştir") || l.Contains("personalize")) return "\uE790";
        if (l.Contains("terminal") || l.Contains("powershell")) return "\uE756";
        if (v.Contains("pin") || l.Contains("sabitle")) return "\uE718";
        if (l.Contains("paylaş") || l.Contains("share")) return "\uE72D";
        if (l.StartsWith("geri al") || l.StartsWith("undo")) return "\uE7A7";
        if (l.Contains("dosya konumunu aç") || l.Contains("open file location")) return "\uE8B7";
        if (l.Contains("yol olarak kopyala") || l.Contains("copy as path")) return "\uE8C8";
        if (l.Contains("gönder") || l.Contains("send to")) return "\uE724";
        if (l.Contains("defender")) return "\uE83D";
        if (l.Contains("önceki sürümler") || l.Contains("previous versions")) return "\uE81C";
        if (l.Contains("uyumluluk") || l.Contains("compatibility")) return "\uE90F";
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Close();
    }
}
