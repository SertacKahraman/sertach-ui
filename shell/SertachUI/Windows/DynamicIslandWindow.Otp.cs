using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SertachUI.Services;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Point = System.Windows.Point;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Windows;

/// <summary>
/// Oriel-style Instant Login Code (OTP / 2FA) card inside Dynamic Island.
/// Features sky-blue key badge &amp; copy pill, staggered digit spring entrance,
/// left-to-right emerald green copied wave on click, and smooth collapse back into the notch.
/// </summary>
public partial class DynamicIslandWindow
{
    private static readonly Color OtpBlue = Color.FromRgb(56, 189, 248);       // #38BDF8
    private static readonly Color OtpBlueHover = Color.FromRgb(96, 206, 252);  // #60CEFC
    private static readonly Color OtpBlueBadgeBg = Color.FromArgb(34, 56, 189, 248);
    private static readonly Color OtpBlueBadgeBorder = Color.FromArgb(54, 56, 189, 248);
    private static readonly Color OtpCopyDarkInk = Color.FromRgb(10, 20, 28);  // #0A141C

    private static readonly Color OtpGreen = Color.FromRgb(45, 212, 108);      // #2DD46C
    private static readonly Color OtpGreenGlyph = Color.FromRgb(52, 211, 153); // #34D399
    private static readonly Color OtpGreenBadgeBg = Color.FromArgb(42, 34, 197, 94);
    private static readonly Color OtpGreenBadgeBorder = Color.FromArgb(85, 52, 211, 153);
    private static readonly Color OtpTileGreenBg = Color.FromArgb(72, 34, 197, 94);
    private static readonly Color OtpTileGreenBorder = Color.FromArgb(115, 52, 211, 153);

    private static readonly FontFamily OtpDigitFont = new("Segoe UI Variable Display, Segoe UI");

    private sealed record OtpDigitTile(
        Border Tile,
        SolidColorBrush BgBrush,
        SolidColorBrush BorderBrush,
        ScaleTransform Scale,
        TranslateTransform Translate);

    private readonly DispatcherTimer _otpDismissTimer = new() { Interval = TimeSpan.FromMilliseconds(14000) };
    private readonly object _otpSpringOwner = new();
    private readonly List<OtpDigitTile> _otpDigitTiles = new();

    private bool _otpActive;
    private bool _otpCopied;
    private bool _otpHovered;
    private int _otpSessionSeq;
    private string _otpCode = string.Empty;

    public event Action<string>? OtpCopied;

    private CornerRadius GetOtpRadius() =>
        _isInverted ? new CornerRadius(26, 26, 0, 0) : new CornerRadius(0, 0, 26, 26);

    private void InitializeOtp()
    {
        _otpDismissTimer.Tick += (_, _) =>
        {
            _otpDismissTimer.Stop();
            if (_otpHovered || _otpCopied) return;
            DismissOtp();
        };

        IslandCard.MouseLeave += (_, _) =>
        {
            if (!_otpHovered) return;
            _otpHovered = false;
            if (_otpActive && !_otpCopied)
            {
                _otpDismissTimer.Stop();
                _otpDismissTimer.Interval = TimeSpan.FromMilliseconds(2200);
                _otpDismissTimer.Start();
            }
        };
    }

    private void OnOtpHoverEnter()
    {
        _otpHovered = true;
        if (!_otpCopied)
        {
            _otpDismissTimer.Stop();
        }
    }

    internal void ShowOtpCode(OtpDetectedEvent evt)
    {
        if (_isFullscreenHidden || !IsVisible || string.IsNullOrWhiteSpace(evt.Code)) return;

        string cleanCode = evt.Code.Trim();
        if (cleanCode.Length is < 4 or > 8) return;

        // Yield HUD / expanded card cleanly so the Login Code takes priority immediately.
        if (_hudActive) ResetHudStateImmediate();
        if (_isExpanded) CollapseForOtp();

        int seq = ++_otpSessionSeq;
        SpringMotion.CancelByOwner(_otpSpringOwner);

        _otpActive = true;
        _otpCopied = false;
        _otpHovered = false;
        _otpCode = cleanCode;

        SetClickThrough(false);
        PositionCenteredAtTop();
        EnsureTopmostWithoutActivating();

        double cardW = cleanCode.Length >= 7 ? 386 : 364;
        double cardH = 128;

        var morphEase = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.22 };
        AnimateCardGeometry(cardW, cardH, GetOtpRadius(), TimeSpan.FromMilliseconds(310), morphEase);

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

        // Reset header visuals to initial crisp sky-blue state
        OtpTitleText.Text = Loc.T("otp.title");
        OtpSourceText.Text = string.IsNullOrWhiteSpace(evt.SourceLabel) ? Loc.T("otp.title") : evt.SourceLabel;

        OtpKeyBadge.Background = new SolidColorBrush(OtpBlueBadgeBg);
        OtpKeyBadge.BorderBrush = new SolidColorBrush(OtpBlueBadgeBorder);
        OtpKeyGlyph.Foreground = new SolidColorBrush(OtpBlue);
        OtpKeyScale.ScaleX = 1.0;
        OtpKeyScale.ScaleY = 1.0;

        OtpCopyButton.Background = new SolidColorBrush(OtpBlue);
        OtpCopyButton.Cursor = System.Windows.Input.Cursors.Hand;
        OtpCopyCheck.Visibility = Visibility.Collapsed;
        OtpCopyText.Text = Loc.T("otp.copy");
        OtpCopyText.Foreground = new SolidColorBrush(OtpCopyDarkInk);
        OtpCopyScale.ScaleX = 1.0;
        OtpCopyScale.ScaleY = 1.0;

        // Build per-digit rounded tiles (invisible until staggered spring entrance)
        OtpDigitsHost.Children.Clear();
        _otpDigitTiles.Clear();

        double fontSize = cleanCode.Length >= 7 ? 23 : 26;
        foreach (char ch in cleanCode)
        {
            var bgBrush = new SolidColorBrush(Color.FromArgb(0, 34, 197, 94));
            var borderBrush = new SolidColorBrush(Color.FromArgb(0, 52, 211, 153));
            var scale = new ScaleTransform(0.84, 0.84);
            var translate = new TranslateTransform(0.0, 12.0);
            var group = new TransformGroup();
            group.Children.Add(scale);
            group.Children.Add(translate);

            var tile = new Border
            {
                Height = 46,
                CornerRadius = new CornerRadius(12),
                Margin = new Thickness(3, 0, 3, 0),
                Background = bgBrush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                Opacity = 0.0,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = group,
                Child = new TextBlock
                {
                    Text = ch.ToString(),
                    FontFamily = OtpDigitFont,
                    FontSize = fontSize,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromArgb(248, 255, 255, 255)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };

            OtpDigitsHost.Children.Add(tile);
            _otpDigitTiles.Add(new OtpDigitTile(tile, bgBrush, borderBrush, scale, translate));
        }

        // Reveal OTP content with crisp critically-damped spring
        OtpContent.Visibility = Visibility.Visible;
        OtpContent.Opacity = 0.0;
        OtpContentScale.ScaleX = 0.94;
        OtpContentScale.ScaleY = 0.94;
        SpringMotion.AnimateFrom(_otpSpringOwner, "otp.op", 0.0, 1.0, SpringPreset.Snappy with { Precision = 0.005 }, v => OtpContent.Opacity = Math.Clamp(v, 0.0, 1.0));
        SpringMotion.AnimateFrom(_otpSpringOwner, "otp.sc", 0.94, 1.0, SpringPreset.Snappy with { Precision = 0.002 }, v =>
        {
            OtpContentScale.ScaleX = v;
            OtpContentScale.ScaleY = v;
        });

        // Staggered digit entrance (38 ms per digit)
        _ = PlayOtpDigitEntranceAsync(seq);

        _otpDismissTimer.Stop();
        _otpDismissTimer.Interval = TimeSpan.FromMilliseconds(14000);
        _otpDismissTimer.Start();
    }

    private async Task PlayOtpDigitEntranceAsync(int seq)
    {
        for (int i = 0; i < _otpDigitTiles.Count; i++)
        {
            if (i > 0) await Task.Delay(38);
            if (!_otpActive || seq != _otpSessionSeq || i >= _otpDigitTiles.Count) return;

            var t = _otpDigitTiles[i];
            string key = $"otp.d{i}";
            SpringMotion.AnimateFrom(_otpSpringOwner, $"{key}.y", 12.0, 0.0, SpringPreset.Snappy, v => t.Translate.Y = v);
            SpringMotion.AnimateFrom(_otpSpringOwner, $"{key}.sc", 0.84, 1.0, SpringPreset.Snappy with { Precision = 0.002 }, v =>
            {
                t.Scale.ScaleX = v;
                t.Scale.ScaleY = v;
            });
            SpringMotion.AnimateFrom(_otpSpringOwner, $"{key}.op", 0.0, 1.0, SpringPreset.Snappy with { Precision = 0.005 }, v => t.Tile.Opacity = Math.Clamp(v, 0.0, 1.0));
        }
    }

    private void OnOtpCopyMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_otpActive || _otpCopied) return;
        if (OtpCopyButton.Background is SolidColorBrush b && !b.IsFrozen)
        {
            b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(OtpBlueHover, TimeSpan.FromMilliseconds(110)));
        }
        SpringMotion.Animate(_otpSpringOwner, "otp.copy.sc", OtpCopyScale.ScaleX, 1.04, SpringPreset.Snappy with { Precision = 0.002 }, v =>
        {
            OtpCopyScale.ScaleX = v;
            OtpCopyScale.ScaleY = v;
        });
    }

    private void OnOtpCopyMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_otpActive || _otpCopied) return;
        if (OtpCopyButton.Background is SolidColorBrush b && !b.IsFrozen)
        {
            b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(OtpBlue, TimeSpan.FromMilliseconds(120)));
        }
        SpringMotion.Animate(_otpSpringOwner, "otp.copy.sc", OtpCopyScale.ScaleX, 1.0, SpringPreset.Snappy with { Precision = 0.002 }, v =>
        {
            OtpCopyScale.ScaleX = v;
            OtpCopyScale.ScaleY = v;
        });
    }

    private void OnOtpCopyClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_otpActive || _otpCopied || string.IsNullOrEmpty(_otpCode)) return;

        _otpCopied = true;
        int seq = _otpSessionSeq;
        _otpDismissTimer.Stop();

        try
        {
            System.Windows.Clipboard.SetText(_otpCode);
        }
        catch
        {
            // Clipboard can momentarily be locked by another process
        }
        OtpCopied?.Invoke(_otpCode);

        var colorEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        var colorDur = TimeSpan.FromMilliseconds(190);

        // Key badge sky-blue -> emerald green
        if (OtpKeyBadge.Background is SolidColorBrush kb && !kb.IsFrozen)
            kb.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(OtpGreenBadgeBg, colorDur) { EasingFunction = colorEase });
        if (OtpKeyBadge.BorderBrush is SolidColorBrush kbb && !kbb.IsFrozen)
            kbb.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(OtpGreenBadgeBorder, colorDur) { EasingFunction = colorEase });
        if (OtpKeyGlyph.Foreground is SolidColorBrush kg && !kg.IsFrozen)
            kg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(OtpGreenGlyph, colorDur) { EasingFunction = colorEase });
        SpringMotion.AnimateFrom(_otpSpringOwner, "otp.key", 0.84, 1.0, SpringPreset.Bouncy with { Precision = 0.003 }, v =>
        {
            OtpKeyScale.ScaleX = v;
            OtpKeyScale.ScaleY = v;
        });

        // Copy button sky-blue "Copy" -> emerald green "✓ Copied"
        if (OtpCopyButton.Background is SolidColorBrush cb && !cb.IsFrozen)
            cb.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(OtpGreen, colorDur) { EasingFunction = colorEase });
        OtpCopyButton.Cursor = System.Windows.Input.Cursors.Arrow;
        OtpCopyCheck.Visibility = Visibility.Visible;
        OtpCopyText.Text = Loc.T("otp.copied");
        OtpCopyText.Foreground = Brushes.White;
        SpringMotion.AnimateFrom(_otpSpringOwner, "otp.copy.sc", 0.90, 1.0, SpringPreset.Bouncy with { Precision = 0.003 }, v =>
        {
            OtpCopyScale.ScaleX = v;
            OtpCopyScale.ScaleY = v;
        });

        // Left-to-right emerald green wave across digits + smooth auto-collapse
        _ = PlayOtpCopiedWaveAndDismissAsync(seq);
    }

    private async Task PlayOtpCopiedWaveAndDismissAsync(int seq)
    {
        var colorEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        var colorDur = TimeSpan.FromMilliseconds(190);
        int count = _otpDigitTiles.Count;

        for (int i = 0; i < count; i++)
        {
            if (i > 0) await Task.Delay(48);
            if (!_otpActive || seq != _otpSessionSeq || i >= _otpDigitTiles.Count) return;

            var t = _otpDigitTiles[i];
            t.BgBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(OtpTileGreenBg, colorDur) { EasingFunction = colorEase });
            t.BorderBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(OtpTileGreenBorder, colorDur) { EasingFunction = colorEase });
            string key = $"otp.w{i}";
            SpringMotion.AnimateFrom(_otpSpringOwner, $"{key}.sc", 0.88, 1.0, SpringPreset.Bouncy with { Precision = 0.003 }, v =>
            {
                t.Scale.ScaleX = v;
                t.Scale.ScaleY = v;
            });
            SpringMotion.AnimateFrom(_otpSpringOwner, $"{key}.y", -3.5, 0.0, SpringPreset.Snappy, v => t.Translate.Y = v);
        }

        await Task.Delay(640);
        if (!_otpActive || seq != _otpSessionSeq) return;
        DismissOtp();
    }

    private void CollapseForOtp()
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

    internal void DismissOtp()
    {
        _otpDismissTimer.Stop();
        if (!_otpActive) return;

        int seq = ++_otpSessionSeq;
        _otpActive = false;
        _otpCopied = false;
        _otpHovered = false;
        SpringMotion.CancelByOwner(_otpSpringOwner);

        SpringMotion.Animate(_otpSpringOwner, "otp.sc", OtpContentScale.ScaleX, 0.93, SpringPreset.Dismiss with { Precision = 0.002 }, v =>
        {
            OtpContentScale.ScaleX = v;
            OtpContentScale.ScaleY = v;
        });
        SpringMotion.Animate(_otpSpringOwner, "otp.op", OtpContent.Opacity, 0.0, SpringPreset.Dismiss with { Precision = 0.015 }, v => OtpContent.Opacity = Math.Clamp(v, 0.0, 1.0), () =>
        {
            if (_otpActive || seq != _otpSessionSeq) return;
            OtpContent.Visibility = Visibility.Collapsed;
            OtpDigitsHost.Children.Clear();
            _otpDigitTiles.Clear();
        }, initialVelocity: -1.4);

        FadeOutElement(IslandShadow, 140);
        SyncRestingActivityVisual(animated: true);
    }

    private void ResetOtpStateImmediate()
    {
        _otpDismissTimer.Stop();
        _otpSessionSeq++;
        _otpActive = false;
        _otpCopied = false;
        _otpHovered = false;
        _otpCode = string.Empty;
        SpringMotion.CancelByOwner(_otpSpringOwner);
        OtpContent.Opacity = 0.0;
        OtpContent.Visibility = Visibility.Collapsed;
        OtpDigitsHost.Children.Clear();
        _otpDigitTiles.Clear();
    }
}
