using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SertachUI.Native;
using SertachUI.Services;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace SertachUI.Windows;

public sealed class FlyoutMenuAction
{
    public string Label { get; init; } = string.Empty;
    public string? Badge { get; init; }
    public bool IsDanger { get; init; }
    public bool IsSeparatorBefore { get; init; }
    public Action OnClick { get; init; } = static () => { };
}

public partial class FlyoutMenuWindow : Window
{
    private readonly DispatcherTimer _deferredHideTimer;
    private bool _isClosing;
    private int _closeSeq;
    private bool _openBelow;
    private bool _hasRenderedOnce;
    private int _openSeq;

    public Func<bool>? ShouldDeferDeactivateClose { get; set; }

    public FlyoutMenuWindow()
    {
        InitializeComponent();

        _deferredHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _deferredHideTimer.Tick += (_, _) =>
        {
            _deferredHideTimer.Stop();
            if (IsVisible && !IsActive) HideAnimated();
        };

        SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            long ex = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
            Win32Native.SetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(ex | Win32Native.WS_EX_TOOLWINDOW));
        };

        Deactivated += (_, _) =>
        {
            if (!IsVisible || _isClosing) return;
            if (ShouldDeferDeactivateClose != null && ShouldDeferDeactivateClose())
            {
                _deferredHideTimer.Stop();
                _deferredHideTimer.Start();
                return;
            }
            _deferredHideTimer.Stop();
            HideAnimated();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                _deferredHideTimer.Stop();
                HideAnimated();
            }
        };
        Closed += (_, _) =>
        {
            _deferredHideTimer.Stop();
            SpringMotion.CancelByOwner(this);
        };
    }

    private void HideAnimated()
    {
        if (!IsVisible || _isClosing) return;
        _isClosing = true;
        int seq = ++_closeSeq;
        _openSeq++;
        SpringMotion.CancelByOwner(this);

        double exitY = _openBelow ? -12.0 : 12.0;
        double exitVelY = _openBelow ? -40.0 : 40.0;
        SpringMotion.Animate(this, "menu.scale", CardScale.ScaleX, 0.965, SpringPreset.Dismiss with { Precision = 0.002 }, v =>
        {
            CardScale.ScaleX = v;
            CardScale.ScaleY = v;
        });
        SpringMotion.Animate(this, "menu.y", CardSlide.Y, exitY, SpringPreset.Dismiss, v => CardSlide.Y = v, initialVelocity: exitVelY);
        SpringMotion.Animate(this, "menu.op", CardFrame.Opacity, 0.0, SpringPreset.Dismiss with { Precision = 0.015 }, v => CardFrame.Opacity = Math.Clamp(v, 0.0, 1.0), () =>
        {
            if (!_isClosing || seq != _closeSeq) return;
            _isClosing = false;
            Hide();
            CardFrame.Opacity = 1.0;
            CardScale.ScaleX = 1.0;
            CardScale.ScaleY = 1.0;
            CardSlide.Y = 0.0;
        }, initialVelocity: -1.4);
    }

    public void OpenMenu(
        string header,
        string? headerBadge,
        IReadOnlyList<FlyoutMenuAction> actions,
        double anchorDipX,
        double barEdgeDipY,
        bool isDark,
        bool openBelow = false,
        bool alignLeft = false)
    {
        _deferredHideTimer.Stop();
        _isClosing = false;
        _closeSeq++;
        int openSeq = ++_openSeq;
        _openBelow = openBelow;
        SpringMotion.CancelByOwner(this);
        MenuStack.Children.Clear();
        ApplyTheme(isDark);

        // Header row
        var headerGrid = new DockPanel
        {
            LastChildFill = false,
            Margin = new Thickness(9, 5, 9, 6),
        };
        var titleBlock = new TextBlock
        {
            Text = header,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(isDark ? Color.FromArgb(155, 255, 255, 255) : Color.FromArgb(145, 15, 23, 42)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 170,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            TextAlignment = TextAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(titleBlock, Dock.Left);
        headerGrid.Children.Add(titleBlock);

        if (!string.IsNullOrEmpty(headerBadge))
        {
            var badgeBorder = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6, 1.5, 6, 1.5),
                Background = new SolidColorBrush(Color.FromArgb(isDark ? (byte)38 : (byte)28, 16, 185, 129)),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                Child = new TextBlock
                {
                    Text = headerBadge,
                    FontSize = 10,
                    FontWeight = FontWeights.Medium,
                    Foreground = new SolidColorBrush(isDark ? Color.FromRgb(52, 211, 153) : Color.FromRgb(5, 150, 105)),
                },
            };
            DockPanel.SetDock(badgeBorder, Dock.Right);
            headerGrid.Children.Add(badgeBorder);
        }
        MenuStack.Children.Add(headerGrid);

        foreach (var item in actions)
        {
            if (item.IsSeparatorBefore)
            {
                MenuStack.Children.Add(new Border
                {
                    Height = 1,
                    Margin = new Thickness(6, 4, 6, 4),
                    Background = new SolidColorBrush(isDark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0)),
                });
            }

            MenuStack.Children.Add(BuildMenuItemButton(item, isDark));
        }

        var mon = MonitorService.GetTargetMonitor();
        Show();
        MonitorService.EnsureWindowOnTargetMonitor(this, mon);
        UpdateLayout();

        const double shadowMargin = 16.0;
        double w = ActualWidth > 0 ? ActualWidth : 230 + shadowMargin * 2;
        double h = ActualHeight > 0 ? ActualHeight : 160 + shadowMargin * 2;
        double visW = Math.Max(160, w - shadowMargin * 2);
        double visH = Math.Max(80, h - shadowMargin * 2);
        double minX = mon.DipLeft + 10;
        double minY = mon.DipTop + 10;

        double targetLeft = alignLeft ? anchorDipX : anchorDipX - visW / 2.0;
        double visLeft = Math.Clamp(targetLeft, minX, Math.Max(minX, mon.DipRight - visW - 10));
        double visTop = openBelow
            ? Math.Clamp(barEdgeDipY + 5, minY, Math.Max(minY, mon.DipBottom - visH - 10))
            : Math.Max(minY, barEdgeDipY - visH - 8);
        Left = visLeft - shadowMargin;
        Top = visTop - shadowMargin;

        CardFrame.RenderTransformOrigin = openBelow
            ? new System.Windows.Point(0.5, 0.0)
            : new System.Windows.Point(0.5, 1.0);
        double startY = openBelow ? -10.0 : 10.0;
        CardFrame.Opacity = 0.0;
        CardScale.ScaleX = 0.965;
        CardScale.ScaleY = 0.965;
        CardSlide.Y = startY;

        void StartEntranceSprings()
        {
            SpringMotion.AnimateFrom(this, "menu.scale", 0.965, 1.0, SpringPreset.Snappy with { Precision = 0.002 }, v =>
            {
                CardScale.ScaleX = v;
                CardScale.ScaleY = v;
            });
            SpringMotion.AnimateFrom(this, "menu.y", startY, 0.0, SpringPreset.Snappy, v => CardSlide.Y = v);
            SpringMotion.AnimateFrom(this, "menu.op", 0.0, 1.0, SpringPreset.Snappy with { Precision = 0.004 }, v => CardFrame.Opacity = Math.Clamp(v, 0.0, 1.0));
        }

        if (!_hasRenderedOnce)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!IsVisible || _isClosing || openSeq != _openSeq) return;
                _hasRenderedOnce = true;
                StartEntranceSprings();
            }));
        }
        else
        {
            StartEntranceSprings();
        }
        Activate();
    }

    private Button BuildMenuItemButton(FlyoutMenuAction item, bool isDark)
    {
        var fg = item.IsDanger
            ? new SolidColorBrush(isDark ? Color.FromRgb(251, 113, 133) : Color.FromRgb(225, 29, 72))
            : new SolidColorBrush(isDark ? Color.FromArgb(238, 255, 255, 255) : Color.FromArgb(232, 15, 23, 42));

        var hoverBg = item.IsDanger
            ? new SolidColorBrush(Color.FromArgb(38, 244, 63, 94))
            : new SolidColorBrush(isDark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0));

        var row = new DockPanel { LastChildFill = true };
        if (!string.IsNullOrEmpty(item.Badge))
        {
            var badge = new TextBlock
            {
                Text = item.Badge,
                FontSize = 11,
                Margin = new Thickness(12, 0, 0, 0),
                Foreground = new SolidColorBrush(isDark ? Color.FromArgb(140, 255, 255, 255) : Color.FromArgb(135, 15, 23, 42)),
                VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(badge, Dock.Right);
            row.Children.Add(badge);
        }

        row.Children.Add(new TextBlock
        {
            Text = item.Label,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 12.5,
            Foreground = fg,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 7, 10, 7),
            Background = Brushes.Transparent,
            Child = row,
        };

        var btn = new Button
        {
            Content = border,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch,
            Cursor = System.Windows.Input.Cursors.Hand,
            Style = CreateCleanButtonStyle(),
        };

        btn.MouseEnter += (_, _) => border.Background = hoverBg;
        btn.MouseLeave += (_, _) => border.Background = Brushes.Transparent;
        btn.Click += (_, _) =>
        {
            SpringMotion.CancelByOwner(this);
            _isClosing = false;
            _closeSeq++;
            _openSeq++;
            Hide();
            CardFrame.Opacity = 1.0;
            CardScale.ScaleX = 1.0;
            CardScale.ScaleY = 1.0;
            CardSlide.Y = 0.0;
            item.OnClick();
        };

        return btn;
    }

    private static Style CreateCleanButtonStyle()
    {
        var style = new Style(typeof(Button));
        var factory = new FrameworkElementFactory(typeof(ContentPresenter));
        var template = new ControlTemplate(typeof(Button)) { VisualTree = factory };
        style.Setters.Add(new Setter(TemplateProperty, template));
        return style;
    }

    private void ApplyTheme(bool isDark)
    {
        if (isDark)
        {
            // Authentic Windows 11 Quick Settings (Wi-Fi) & Search Dark Acrylic charcoal (#242424)
            CardBorder.Background = new SolidColorBrush(Color.FromArgb(236, 36, 36, 36));
            CardBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
        }
        else
        {
            // Authentic Windows 11 Quick Settings (Wi-Fi) & Search Light Acrylic surface (#F3F3F3)
            CardBorder.Background = new SolidColorBrush(Color.FromArgb(240, 243, 243, 243));
            CardBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(22, 0, 0, 0));
        }
    }
}
