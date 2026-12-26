using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SertachUI.Native;
using SertachUI.Services;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using DragDrop = System.Windows.DragDrop;
using DragDropEffects = System.Windows.DragDropEffects;
using Point = System.Windows.Point;

namespace SertachUI.Windows;

/// <summary>
/// Screenshot fly-in animation and interactive Dynamic Island preview (Faz 4).
/// Launches a lightweight transient click-through thumbnail that arcs from the cursor
/// into the notch, then reveals drag-out, Copy, Add-to-Shelf, and Quick Markup actions.
/// </summary>
public partial class DynamicIslandWindow
{
    private const double ScreenshotWidth = 358;
    private const double ScreenshotHeight = 114;

    private static readonly Color ShotBlue = Color.FromRgb(56, 189, 248);
    private static readonly Color ShotBlueHover = Color.FromRgb(96, 206, 252);
    private static readonly Color ShotGlassBg = Color.FromArgb(32, 255, 255, 255);
    private static readonly Color ShotGreen = Color.FromRgb(45, 212, 108);

    private readonly DispatcherTimer _shotDismissTimer = new() { Interval = TimeSpan.FromMilliseconds(6500) };
    private readonly object _shotSpringOwner = new();

    private bool _shotActive;
    private bool _shotHovered;
    private bool _isShotDraggingOut;
    private bool _shotCopied;
    private bool _shotDragArmed;
    private int _shotSessionSeq;
    private Point _shotDragStart;
    private ClipboardEntry? _shotEntry;

    public event Action<ClipboardEntry>? ScreenshotAnnotateRequested;
    public event Action<ClipboardEntry>? ScreenshotCopyRequested;
    public event Action<ClipboardEntry>? ScreenshotStashRequested;

    private CornerRadius GetScreenshotRadius() =>
        _isInverted ? new CornerRadius(28, 28, 0, 0) : new CornerRadius(0, 0, 28, 28);

    private void InitializeScreenshot()
    {
        _shotDismissTimer.Tick += (_, _) =>
        {
            _shotDismissTimer.Stop();
            if (_shotHovered || _isShotDraggingOut) return;
            DismissScreenshot();
        };

        IslandCard.MouseLeave += (_, _) =>
        {
            if (!_shotHovered) return;
            _shotHovered = false;
            if (_shotActive && !_isShotDraggingOut && !_shotCopied)
            {
                _shotDismissTimer.Stop();
                _shotDismissTimer.Interval = TimeSpan.FromMilliseconds(1800);
                _shotDismissTimer.Start();
            }
        };
    }

    private void OnScreenshotHoverEnter()
    {
        _shotHovered = true;
        if (!_isShotDraggingOut && !_shotCopied)
        {
            _shotDismissTimer.Stop();
        }
    }

    internal void ShowScreenshotPreview(ClipboardEntry entry)
    {
        if (_isFullscreenHidden || !IsVisible || _otpActive) return;
        if (string.IsNullOrWhiteSpace(entry.ImagePath) || !File.Exists(entry.ImagePath)) return;

        BitmapImage? thumb = ClipboardStashService.LoadThumbnailBitmap(entry.ImagePath, decodeWidth: 320);
        if (thumb == null) return;

        if (_hudActive) ResetHudStateImmediate();
        if (_isExpanded) CollapseForScreenshot();

        int seq = ++_shotSessionSeq;
        SpringMotion.CancelByOwner(_shotSpringOwner);

        _shotActive = true;
        _shotHovered = false;
        _isShotDraggingOut = false;
        _shotCopied = false;
        _shotDragArmed = false;
        _shotEntry = entry;

        SetClickThrough(false);
        PositionCenteredAtTop();
        EnsureTopmostWithoutActivating();

        LaunchFlyInThumbnail(thumb);

        AnimateCardGeometry(ScreenshotWidth, ScreenshotHeight, GetScreenshotRadius(), TimeSpan.FromMilliseconds(300), new QuarticEase { EasingMode = EasingMode.EaseOut });

        IslandShadow.Visibility = Visibility.Visible;
        IslandShadow.BeginAnimation(OpacityProperty, new DoubleAnimation(IslandShadow.Opacity, 0.88, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });

        FadeOutElement(IdleContent, 65);
        FadeOutElement(CompactContent, 70);
        FadeOutElement(LiveCompactContent, 70);
        FadeOutElement(ExpandedContent, 65);
        FadeOutElement(LiveExpandedContent, 65);

        var thumbBrush = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill };
        thumbBrush.Freeze();
        ShotThumbFill.Background = thumbBrush;
        ShotThumbHintBadge.Opacity = 0;

        ScreenshotTitleText.Text = Loc.T("screenshot.captured");
        ScreenshotMetaText.Text = entry.ImageWidth > 0 && entry.ImageHeight > 0
            ? $"{entry.ImageWidth} \u00D7 {entry.ImageHeight}"
            : string.Empty;

        ShotAnnotateBtn.Background = new SolidColorBrush(IslandAccentSky);
        ShotAnnotateGlyph.Foreground = new SolidColorBrush(IslandAccentOnSky);
        ShotAnnotateText.Text = Loc.T("screenshot.annotate");
        ShotAnnotateText.Foreground = new SolidColorBrush(IslandAccentOnSky);
        ShotAnnotateScale.ScaleX = 1;
        ShotAnnotateScale.ScaleY = 1;

        ShotCopyBtn.Background = new SolidColorBrush(IslandGlass(32, 18));
        ShotCopyBtn.Cursor = Cursors.Hand;
        ShotCopyGlyph.Text = "\uE8C8";
        ShotCopyGlyph.Foreground = new SolidColorBrush(IslandInk(242, 238));
        ShotCopyText.Text = Loc.T("otp.copy");
        ShotCopyText.Foreground = new SolidColorBrush(IslandInk(242, 238));
        ShotCopyScale.ScaleX = 1;
        ShotCopyScale.ScaleY = 1;

        ShotStashBtn.Background = new SolidColorBrush(IslandGlass(32, 18));
        ShotStashGlyph.Foreground = new SolidColorBrush(IslandInk(242, 238));
        ShotStashBtn.ToolTip = Loc.T("screenshot.stash");
        ShotCloseBtn.Background = new SolidColorBrush(IslandGlass(26, 16));
        ShotCloseGlyph.Foreground = new SolidColorBrush(IslandInk(216, 220));

        ScreenshotContent.Visibility = Visibility.Visible;
        ScreenshotContent.Opacity = 0;
        ScreenshotContentScale.ScaleX = 0.94;
        ScreenshotContentScale.ScaleY = 0.94;

        SpringMotion.AnimateFrom(_shotSpringOwner, "shot.op", 0.0, 1.0, SpringPreset.Snappy with { Precision = 0.005 }, v =>
        {
            if (_shotActive && seq == _shotSessionSeq)
                ScreenshotContent.Opacity = Math.Clamp(v, 0.0, 1.0);
        }, delaySeconds: 0.05);

        SpringMotion.AnimateFrom(_shotSpringOwner, "shot.sc", 0.94, 1.0, SpringPreset.Snappy with { Precision = 0.002 }, v =>
        {
            if (_shotActive && seq == _shotSessionSeq)
            {
                ScreenshotContentScale.ScaleX = v;
                ScreenshotContentScale.ScaleY = v;
            }
        }, delaySeconds: 0.04);

        _shotDismissTimer.Stop();
        _shotDismissTimer.Interval = TimeSpan.FromMilliseconds(6500);
        _shotDismissTimer.Start();
    }

    private void LaunchFlyInThumbnail(BitmapSource thumb)
    {
        try
        {
            var mon = MonitorService.GetTargetMonitor();
            double endX = mon.DipLeft + mon.DipWidth / 2.0;
            double endY = _isInverted ? mon.DipBottom - 54.0 : mon.DipTop + 54.0;

            double startX = mon.DipRight - 140.0;
            double startY = mon.DipBottom - 120.0;
            if (Win32Native.GetCursorPos(out var pt))
            {
                double cx = pt.X / Math.Max(0.5, mon.DpiScaleX);
                double cy = pt.Y / Math.Max(0.5, mon.DpiScaleY);
                double dist = Math.Sqrt(Math.Pow(cx - endX, 2) + Math.Pow(cy - endY, 2));
                if (dist > 150.0)
                {
                    startX = Math.Clamp(cx, mon.DipLeft + 80, mon.DipRight - 80);
                    startY = Math.Clamp(cy, mon.DipTop + 80, mon.DipBottom - 80);
                }
            }

            const double w = 116;
            const double h = 78;

            var brush = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill };
            brush.Freeze();

            var scale = new ScaleTransform(1.08, 1.08);
            var card = new Border
            {
                Width = w,
                Height = h,
                CornerRadius = new CornerRadius(12),
                Background = brush,
                BorderBrush = new SolidColorBrush(Color.FromArgb(95, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = scale,
                Opacity = 0.95,
            };

            var fly = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                IsHitTestVisible = false,
                Width = w + 16,
                Height = h + 16,
                Left = startX - (w + 16) / 2.0,
                Top = startY - (h + 16) / 2.0,
                Content = card,
            };

            fly.SourceInitialized += (_, _) =>
            {
                var hWnd = new WindowInteropHelper(fly).Handle;
                if (hWnd == IntPtr.Zero) return;
                long ex = Win32Native.GetWindowLongPtr(hWnd, Win32Native.GWL_EXSTYLE).ToInt64();
                Win32Native.SetWindowLongPtr(
                    hWnd,
                    Win32Native.GWL_EXSTYLE,
                    new IntPtr(ex | Win32Native.WS_EX_TOOLWINDOW | Win32Native.WS_EX_NOACTIVATE | Win32Native.WS_EX_TRANSPARENT));
            };

            fly.Show();

            var startUtc = DateTime.UtcNow;
            const double durationMs = 230.0;
            double ctrlX = (startX + endX) / 2.0;
            double ctrlY = Math.Min(startY, endY) - 48.0;

            void OnFrame(object? _, EventArgs __)
            {
                try
                {
                    double t = Math.Clamp((DateTime.UtcNow - startUtc).TotalMilliseconds / durationMs, 0.0, 1.0);
                    double e = 1.0 - Math.Pow(1.0 - t, 3.0);
                    double inv = 1.0 - e;

                    double x = inv * inv * startX + 2.0 * inv * e * ctrlX + e * e * endX;
                    double y = inv * inv * startY + 2.0 * inv * e * ctrlY + e * e * endY;

                    fly.Left = x - (w + 16) / 2.0;
                    fly.Top = y - (h + 16) / 2.0;
                    double s = 1.08 + (0.48 - 1.08) * e;
                    scale.ScaleX = s;
                    scale.ScaleY = s;
                    card.Opacity = t < 0.65 ? 0.95 : Math.Max(0.0, 0.95 * (1.0 - (t - 0.65) / 0.35));

                    if (t >= 1.0)
                    {
                        CompositionTarget.Rendering -= OnFrame;
                        try { fly.Close(); } catch { }
                        card.Background = Brushes.Transparent;
                    }
                }
                catch
                {
                    CompositionTarget.Rendering -= OnFrame;
                    try { fly.Close(); } catch { }
                }
            }

            fly.Closed += (_, _) => CompositionTarget.Rendering -= OnFrame;
            CompositionTarget.Rendering += OnFrame;
        }
        catch
        {
            // Transient fly-in is purely visual; never block screenshot preview.
        }
    }

    private void OnShotThumbMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        ShotThumbHintBadge.BeginAnimation(OpacityProperty, new DoubleAnimation(ShotThumbHintBadge.Opacity, 1.0, TimeSpan.FromMilliseconds(120)));
    }

    private void OnShotThumbMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        ShotThumbHintBadge.BeginAnimation(OpacityProperty, new DoubleAnimation(ShotThumbHintBadge.Opacity, 0.0, TimeSpan.FromMilliseconds(120)));
    }

    private void OnShotThumbMouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _shotDragStart = e.GetPosition(ShotThumbCard);
        _shotDragArmed = true;
    }

    private void OnShotThumbMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_shotDragArmed || e.LeftButton != MouseButtonState.Pressed || _shotEntry == null) return;
        Point now = e.GetPosition(ShotThumbCard);
        if (Math.Abs(now.X - _shotDragStart.X) < 6 && Math.Abs(now.Y - _shotDragStart.Y) < 6) return;

        _shotDragArmed = false;
        var data = ClipboardStashService.CreateDragDataObject(_shotEntry);
        if (data == null) return;

        _isShotDraggingOut = true;
        _shotDismissTimer.Stop();
        DragDropEffects result = DragDropEffects.None;
        try
        {
            result = DragDrop.DoDragDrop(ShotThumbCard, data, DragDropEffects.Copy);
        }
        catch
        {
            // Ignore drag cancellation failures
        }
        finally
        {
            _isShotDraggingOut = false;
        }

        if (result != DragDropEffects.None && _shotActive)
        {
            DismissScreenshot();
        }
        else if (_shotActive && !_shotHovered && !_shotCopied)
        {
            _shotDismissTimer.Stop();
            _shotDismissTimer.Interval = TimeSpan.FromMilliseconds(2200);
            _shotDismissTimer.Start();
        }
    }

    private void OnShotThumbMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_shotDragArmed) return;
        _shotDragArmed = false;
        e.Handled = true;
        if (_shotEntry == null) return;
        var entry = _shotEntry;
        DismissScreenshot();
        ScreenshotAnnotateRequested?.Invoke(entry);
    }

    private void OnShotAnnotateMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_shotActive) return;
        if (ShotAnnotateBtn.Background is SolidColorBrush b && !b.IsFrozen)
            b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(IslandAccentSkyHover, TimeSpan.FromMilliseconds(110)));
    }

    private void OnShotAnnotateMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_shotActive) return;
        if (ShotAnnotateBtn.Background is SolidColorBrush b && !b.IsFrozen)
            b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(IslandAccentSky, TimeSpan.FromMilliseconds(120)));
    }

    private void OnShotAnnotateClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_shotActive || _shotEntry == null) return;
        var entry = _shotEntry;
        DismissScreenshot();
        ScreenshotAnnotateRequested?.Invoke(entry);
    }

    private void OnShotCopyClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_shotActive || _shotCopied || _shotEntry == null) return;

        _shotCopied = true;
        int seq = _shotSessionSeq;
        _shotDismissTimer.Stop();
        ScreenshotCopyRequested?.Invoke(_shotEntry);

        var dur = TimeSpan.FromMilliseconds(180);
        if (ShotCopyBtn.Background is SolidColorBrush b && !b.IsFrozen)
            b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(ShotGreen, dur));
        ShotCopyBtn.Cursor = Cursors.Arrow;
        ShotCopyGlyph.Text = "\uE73E";
        ShotCopyGlyph.Foreground = Brushes.White;
        ShotCopyText.Text = Loc.T("screenshot.copied");
        ShotCopyText.Foreground = Brushes.White;

        SpringMotion.AnimateFrom(_shotSpringOwner, "shot.copy.sc", 0.90, 1.0, SpringPreset.Bouncy with { Precision = 0.003 }, v =>
        {
            ShotCopyScale.ScaleX = v;
            ShotCopyScale.ScaleY = v;
        });

        _ = AutoDismissScreenshotAfterCopyAsync(seq);
    }

    private async Task AutoDismissScreenshotAfterCopyAsync(int seq)
    {
        await Task.Delay(950);
        if (!_shotActive || seq != _shotSessionSeq) return;
        DismissScreenshot();
    }

    private void OnShotStashClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_shotActive || _shotEntry == null) return;
        var entry = _shotEntry;
        DismissScreenshot();
        ScreenshotStashRequested?.Invoke(entry);
    }

    private void OnShotCloseMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        ShotCloseBtn.Background = new SolidColorBrush(IslandGlass(50, 32));
    }

    private void OnShotCloseMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        ShotCloseBtn.Background = new SolidColorBrush(IslandGlass(26, 16));
    }

    private void OnShotGlassBtnMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is Border b && !(ReferenceEquals(b, ShotCopyBtn) && _shotCopied))
        {
            b.Background = new SolidColorBrush(IslandGlass(50, 32));
        }
    }

    private void OnShotGlassBtnMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is Border b && !(ReferenceEquals(b, ShotCopyBtn) && _shotCopied))
        {
            b.Background = new SolidColorBrush(IslandGlass(32, 18));
        }
    }

    private void OnShotActionMouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }

    private void OnShotCloseClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        DismissScreenshot();
    }

    private void CollapseForScreenshot()
    {
        CancelScrubIfActive();
        _isExpanded = false;
        _activeExpandedMode = LiveActivityMode.None;
        _timerBuiltAsFinishedAlert = false;
        _hoverCheckTimer.Stop();
        StopLiveExpandedAnimations();
        ExpandedContent.Visibility = Visibility.Collapsed;
        ExpandedContent.Opacity = 0;
        LiveExpandedContent.Visibility = Visibility.Collapsed;
        LiveExpandedContent.Opacity = 0;
        ExpandedStateChanged?.Invoke(false);
    }

    internal void DismissScreenshot()
    {
        _shotDismissTimer.Stop();
        if (!_shotActive) return;

        int seq = ++_shotSessionSeq;
        _shotActive = false;
        _shotHovered = false;
        _isShotDraggingOut = false;
        _shotCopied = false;
        _shotDragArmed = false;
        _shotEntry = null;
        SpringMotion.CancelByOwner(_shotSpringOwner);

        SpringMotion.Animate(_shotSpringOwner, "shot.sc", ScreenshotContentScale.ScaleX, 0.93, SpringPreset.Dismiss with { Precision = 0.002 }, v =>
        {
            ScreenshotContentScale.ScaleX = v;
            ScreenshotContentScale.ScaleY = v;
        });
        SpringMotion.Animate(_shotSpringOwner, "shot.op", ScreenshotContent.Opacity, 0.0, SpringPreset.Dismiss with { Precision = 0.015 }, v =>
        {
            ScreenshotContent.Opacity = Math.Clamp(v, 0.0, 1.0);
        }, () =>
        {
            if (_shotActive || seq != _shotSessionSeq) return;
            ScreenshotContent.Visibility = Visibility.Collapsed;
            ShotThumbFill.Background = Brushes.Transparent;
        }, initialVelocity: -1.4);

        FadeOutElement(IslandShadow, 140);
        SyncRestingActivityVisual(animated: true);
    }

    private void ResetScreenshotStateImmediate()
    {
        _shotDismissTimer.Stop();
        _shotSessionSeq++;
        _shotActive = false;
        _shotHovered = false;
        _isShotDraggingOut = false;
        _shotCopied = false;
        _shotDragArmed = false;
        _shotEntry = null;
        SpringMotion.CancelByOwner(_shotSpringOwner);
        ScreenshotContent.Opacity = 0.0;
        ScreenshotContent.Visibility = Visibility.Collapsed;
        ShotThumbFill.Background = Brushes.Transparent;
    }
}
