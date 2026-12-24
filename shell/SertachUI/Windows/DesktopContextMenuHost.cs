using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using SertachUI.Models;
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
    private readonly DispatcherTimer _subOpenTimer;
    private int _activeSessionId;
    private bool _isLight;
    private (int Depth, ShellMenuItemDto Item, FrameworkElement Anchor)? _pendingSub;
    private bool _disposed;

    public DesktopContextMenuHost(ShellController controller, Window ownerWindow)
    {
        _controller = controller;
        _ownerWindow = ownerWindow;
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

        var popup = BuildPanelPopup(session.Items, session.Title, depth: 0, mon.DipLeft, mon.DipTop, mon.DipWidth, mon.DipHeight);
        popup.Placement = PlacementMode.AbsolutePoint;
        popup.HorizontalOffset = Math.Clamp(screenX, mon.DipLeft + 10, Math.Max(mon.DipLeft + 10, mon.DipRight - 256));
        popup.VerticalOffset = Math.Clamp(screenY, mon.DipTop + 10, Math.Max(mon.DipTop + 10, mon.DipBottom - 360));
        popup.StaysOpen = false;
        popup.Closed += (_, _) =>
        {
            if (_openPopups.Count > 0 && ReferenceEquals(_openPopups[0], popup))
            {
                Close();
            }
        };

        _openPopups.Add(popup);
        popup.IsOpen = true;

        // Re-clamp precisely once rendered size is known so tall folder menus never clip bottom edge
        popup.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (popup.Child is FrameworkElement fe && popup.IsOpen)
            {
                double w = fe.ActualWidth;
                double h = fe.ActualHeight;
                double padTop = _controller.PinnedStore.Settings.InvertedLayout ? 62 : 12;
                double padBot = _controller.PinnedStore.Settings.InvertedLayout ? 16 : 64;
                double maxL = Math.Max(mon.DipLeft + 10, mon.DipRight - w - 12);
                double maxT = Math.Max(mon.DipTop + padTop, mon.DipBottom - h - padBot);
                popup.HorizontalOffset = Math.Clamp(screenX, mon.DipLeft + 12, maxL);
                popup.VerticalOffset = Math.Clamp(screenY, mon.DipTop + padTop, maxT);
            }
        });
    }

    public void Close()
    {
        _subOpenTimer.Stop();
        _pendingSub = null;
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

        var mon = MonitorService.GetTargetMonitor();
        var topLeft = anchor.PointToScreen(new Point(0, 0));
        double dipScaleX = mon.DpiScaleX;
        double dipScaleY = mon.DpiScaleY;
        double anchorLeft = topLeft.X / dipScaleX;
        double anchorRight = anchorLeft + anchor.ActualWidth;
        double anchorTop = topLeft.Y / dipScaleY;

        var subPopup = BuildPanelPopup(children, null, parentDepth + 1, mon.DipLeft, mon.DipTop, mon.DipWidth, mon.DipHeight);
        subPopup.Placement = PlacementMode.AbsolutePoint;
        subPopup.HorizontalOffset = anchorRight - 2;
        subPopup.VerticalOffset = anchorTop - 5;
        subPopup.StaysOpen = true;
        _openPopups.Add(subPopup);
        subPopup.IsOpen = true;

        subPopup.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (subPopup.Child is FrameworkElement fe && subPopup.IsOpen)
            {
                double w = fe.ActualWidth;
                double h = fe.ActualHeight;
                double padTop = _controller.PinnedStore.Settings.InvertedLayout ? 62 : 12;
                double padBot = _controller.PinnedStore.Settings.InvertedLayout ? 16 : 64;
                bool fitsRight = anchorRight + w + 12 <= mon.DipRight;
                subPopup.HorizontalOffset = fitsRight
                    ? anchorRight - 2
                    : Math.Max(mon.DipLeft + 12, anchorLeft - w + 2);
                subPopup.VerticalOffset = Math.Clamp(anchorTop - 5, mon.DipTop + padTop, Math.Max(mon.DipTop + padTop, mon.DipBottom - h - padBot));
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
                    padding: new Thickness(8, 6, 8, 6));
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

        double maxH = Math.Max(180, monH - 96);
        var scroller = new ScrollViewer
        {
            Content = stack,
            MaxHeight = maxH,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        var panel = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = bg,
            BorderBrush = brd,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6),
            Child = scroller,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 22,
                ShadowDepth = 6,
                Opacity = _isLight ? 0.2 : 0.45,
                RenderingBias = RenderingBias.Performance,
            },
        };

        return new Popup
        {
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            Child = panel,
        };
    }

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
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Close();
    }
}
