using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SertachUI.Services;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using FlowDirection = System.Windows.FlowDirection;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Windows;

/// <summary>
/// Minimal, fluid 4-step onboarding wizard for Sertach UI.
/// Uses a fixed transparent outer window and spring-morphs the centered surface
/// width and height smoothly across steps (zero HWND resize jitter, zero clipping).
/// Releases all spring tracks and popup resources on close.
/// </summary>
public partial class OnboardingWindow : Window
{
    private static readonly (double Width, double Height)[] StepSizes =
    [
        (376, 330), // 0: Language (narrow, focused)
        (564, 418), // 1: Appearance (expands wide)
        (564, 404), // 2: Workspace (dock & desktop)
        (376, 276), // 3: Ready (calm bookend finale)
    ];

    private static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Segoe UI");
    private static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly ShellController _controller;
    private readonly List<Border> _dotElements = new();

    private Popup? _langPopup;
    private RotateTransform? _langChevronRotate;
    private Border? _langTrigger;

    private int _step;
    private int _renderSeq;
    private bool _isDark = true;
    private bool _isClosing;
    private bool _completedSaved;

    internal OnboardingWindow(ShellController controller)
    {
        _controller = controller;
        InitializeComponent();

        StageRoot.Width = StepSizes[0].Width;
        StageRoot.Height = StepSizes[0].Height;

        CenterOnTargetMonitor();
        ApplyTheme();
        BuildProgressDots();
        RenderStep(animateDir: 0, animateMorph: false);

        if (AnimationsEnabled)
        {
            StageRoot.Opacity = 0.0;
            StageScale.ScaleX = 0.94;
            StageScale.ScaleY = 0.94;
            StageTranslate.Y = 16.0;
        }

        ContentRendered += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            if (!_isClosing) PlayWindowEntrance();
        }));
        LocationChanged += (_, _) => CloseLangPopup();
        Deactivated += (_, _) => CloseLangPopup();
        Closing += (_, _) =>
        {
            CloseLangPopup();
            MarkCompletedOnce();
        };
        Closed += (_, _) =>
        {
            CloseLangPopup();
            _langPopup = null;
            _langChevronRotate = null;
            _langTrigger = null;
            SpringMotion.CancelByOwner(this);
        };
    }

    public void RefreshTheme()
    {
        ApplyTheme();
        RenderStep(animateDir: 0, animateMorph: false);
    }

    public void RefreshLocale()
    {
        ApplyTheme();
        RenderStep(animateDir: 0, animateMorph: false);
    }

    private static bool AnimationsEnabled => SystemParameters.ClientAreaAnimation;

    private void CenterOnTargetMonitor()
    {
        var mon = MonitorService.GetTargetMonitor();
        double sx = Math.Max(0.5, mon.DpiScaleX);
        double sy = Math.Max(0.5, mon.DpiScaleY);
        double workLeft = mon.WorkingArea.Left / sx;
        double workTop = mon.WorkingArea.Top / sy;
        double workW = mon.WorkingArea.Width / sx;
        double workH = mon.WorkingArea.Height / sy;
        Left = workLeft + Math.Max(0, (workW - Width) / 2.0);
        Top = workTop + Math.Max(0, (workH - Height) / 2.0);
    }

    private void PlayWindowEntrance()
    {
        if (!AnimationsEnabled)
        {
            StageRoot.Opacity = 1.0;
            StageScale.ScaleX = 1.0;
            StageScale.ScaleY = 1.0;
            StageTranslate.Y = 0.0;
            return;
        }

        StageRoot.Opacity = 0.0;
        StageScale.ScaleX = 0.94;
        StageScale.ScaleY = 0.94;
        StageTranslate.Y = 16.0;

        SpringMotion.AnimateFrom(this, "win.op", 0.0, 1.0, SpringPreset.SmoothFadeIn,
            v => StageRoot.Opacity = Math.Clamp(v, 0.0, 1.0));
        SpringMotion.AnimateFrom(this, "win.sc", 0.94, 1.0, SpringPreset.SmoothPanelOpen with { Precision = 0.0015 }, v =>
        {
            StageScale.ScaleX = v;
            StageScale.ScaleY = v;
        });
        SpringMotion.AnimateFrom(this, "win.y", 16.0, 0.0, SpringPreset.SmoothPanelOpen,
            v => StageTranslate.Y = v);
    }

    private void CloseWithAnimation()
    {
        if (_isClosing) return;
        _isClosing = true;
        CloseLangPopup();
        MarkCompletedOnce();

        if (!AnimationsEnabled)
        {
            try { Close(); } catch { }
            return;
        }

        SpringMotion.Animate(this, "win.op", StageRoot.Opacity, 0.0, SpringPreset.SmoothFadeOut,
            v => StageRoot.Opacity = Math.Clamp(v, 0.0, 1.0));
        SpringMotion.Animate(this, "win.sc", StageScale.ScaleX, 0.95, SpringPreset.SmoothPanelRetreat with { Precision = 0.002 }, v =>
        {
            StageScale.ScaleX = v;
            StageScale.ScaleY = v;
        });
        SpringMotion.Animate(this, "win.y", StageTranslate.Y, 12.0, SpringPreset.SmoothPanelRetreat,
            v => StageTranslate.Y = v, () =>
            {
                try { Close(); } catch { }
            });
    }

    private void CloseLangPopup()
    {
        if (_langPopup != null && _langPopup.IsOpen)
        {
            _langPopup.IsOpen = false;
        }
    }

    // ─── Palette Tokens ──────────────────────────────────────────────────────
    private Color AccentColor()
    {
        if (_controller.PinnedStore.Settings.WallpaperTintEnabled && _controller.WallpaperPalette.Current.HasPalette)
        {
            return _isDark ? _controller.WallpaperPalette.Current.AccentDark : _controller.WallpaperPalette.Current.AccentLight;
        }
        return _isDark ? Color.FromRgb(96, 205, 255) : Color.FromRgb(0, 103, 192);
    }

    private SolidColorBrush AccentBrush() => new(AccentColor());
    private SolidColorBrush PrimaryBrush() => new(_isDark ? Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xF0, 0x11, 0x18, 0x27));
    private SolidColorBrush SecondaryBrush() => new(_isDark ? Color.FromArgb(0xAD, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x9E, 0x11, 0x18, 0x27));
    private SolidColorBrush MutedBrush() => new(_isDark ? Color.FromArgb(0x76, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x72, 0x11, 0x18, 0x27));
    private SolidColorBrush SubtleFillBrush() => new(_isDark ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0D, 0x00, 0x00, 0x00));
    private SolidColorBrush SubtleHoverBrush() => new(_isDark ? Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0x00, 0x00, 0x00));
    private SolidColorBrush SubtleBorderBrush() => new(_isDark ? Color.FromArgb(0x1D, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x18, 0x00, 0x00, 0x00));
    private SolidColorBrush SubtleBorderHoverBrush() => new(_isDark ? Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x2A, 0x00, 0x00, 0x00));
    private SolidColorBrush DividerBrush() => new(_isDark ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0x00, 0x00, 0x00));

    private void ApplyTheme()
    {
        _isDark = _controller.ResolveEffectiveDarkTheme();

        ShellSurface.FlowDirection = Loc.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        ShellShadowBorder.Background = new SolidColorBrush(_isDark
            ? Color.FromArgb(0xE6, 0x0E, 0x10, 0x15)
            : Color.FromArgb(0xF6, 0xF3, 0xF4, 0xF7));

        if (_controller.TryGetWallpaperShellGradient(_isDark, out var wpGrad))
        {
            ShellSurface.Background = wpGrad;
        }
        else
        {
            var g = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(_isDark ? Color.FromArgb(0xFC, 0x15, 0x16, 0x1A) : Color.FromArgb(0xFC, 0xF7, 0xF8, 0xFA), 0.00),
                    new(_isDark ? Color.FromArgb(0xFB, 0x1B, 0x1C, 0x21) : Color.FromArgb(0xFB, 0xEF, 0xF1, 0xF5), 0.58),
                    new(_isDark ? Color.FromArgb(0xF8, 0x22, 0x24, 0x2B) : Color.FromArgb(0xF8, 0xE6, 0xE9, 0xEF), 1.00),
                },
                new Point(0, 0),
                new Point(0, 1));
            g.Freeze();
            ShellSurface.Background = g;
        }

        ShellSurface.BorderBrush = new SolidColorBrush(_isDark
            ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x1E, 0x00, 0x00, 0x00));

        CloseBtn.Background = Brushes.Transparent;
        CloseGlyph.Foreground = MutedBrush();

        UpdateFooterControls();
        UpdateProgressDots(animate: false);
    }

    private void UpdateFooterControls()
    {
        bool isFirst = _step == 0;
        bool isLast = _step == StepSizes.Length - 1;

        LeftActionText.Text = isFirst ? Loc.T("onboarding.skip") : Loc.T("onboarding.back");
        LeftActionText.Foreground = isFirst ? MutedBrush() : SecondaryBrush();

        Color accent = AccentColor();
        Color btnInk = _isDark ? Color.FromRgb(10, 18, 26) : Colors.White;
        NextBtn.Background = new SolidColorBrush(accent);
        NextBtnText.Foreground = new SolidColorBrush(btnInk);
        NextBtnText.Text = isLast ? Loc.T("onboarding.start") : Loc.T("onboarding.next");
    }

    private void BuildProgressDots()
    {
        DotsHost.Children.Clear();
        _dotElements.Clear();

        for (int i = 0; i < StepSizes.Length; i++)
        {
            var dot = new Border
            {
                Width = i == _step ? 18 : 6,
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(3, 0, 3, 0),
                Tag = "interactive",
                Cursor = Cursors.Hand,
            };
            int captured = i;
            dot.MouseLeftButtonDown += (_, e) => e.Handled = true;
            dot.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (captured == _step) return;
                NavigateTo(captured);
            };
            DotsHost.Children.Add(dot);
            _dotElements.Add(dot);
        }

        UpdateProgressDots(animate: false);
    }

    private void UpdateProgressDots(bool animate)
    {
        Color accent = AccentColor();
        Color inactive = _isDark
            ? Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x26, 0x00, 0x00, 0x00);

        for (int i = 0; i < _dotElements.Count; i++)
        {
            bool active = i == _step;
            var dot = _dotElements[i];
            dot.Background = new SolidColorBrush(active ? accent : inactive);
            double targetW = active ? 18 : 6;

            if (animate && AnimationsEnabled)
            {
                SpringMotion.Animate(this, $"dot.{i}", dot.Width, targetW,
                    SpringPreset.SmoothFollow with { Precision = 0.2 },
                    v => dot.Width = Math.Max(4, v));
            }
            else
            {
                SpringMotion.Cancel(this, $"dot.{i}");
                dot.Width = targetW;
            }
        }
    }

    private void NavigateTo(int targetStep)
    {
        int clamped = Math.Clamp(targetStep, 0, StepSizes.Length - 1);
        if (clamped == _step) return;
        int dir = clamped > _step ? 1 : -1;
        CloseLangPopup();
        _step = clamped;
        RenderStep(animateDir: dir, animateMorph: true);
    }

    private void MorphStageToStep(int step, bool animate)
    {
        var (w, h) = StepSizes[step];
        if (animate && AnimationsEnabled)
        {
            SpringMotion.Animate(this, "stage.w", StageRoot.Width, w,
                SpringPreset.SmoothPanelOpen,
                v => StageRoot.Width = Math.Max(280, v));
            SpringMotion.Animate(this, "stage.h", StageRoot.Height, h,
                SpringPreset.SmoothPanelOpen,
                v => StageRoot.Height = Math.Max(260, v));
        }
        else
        {
            SpringMotion.Cancel(this, "stage.w");
            SpringMotion.Cancel(this, "stage.h");
            StageRoot.Width = w;
            StageRoot.Height = h;
        }
    }

    private void RenderStep(int animateDir, bool animateMorph)
    {
        int seq = ++_renderSeq;
        CloseLangPopup();
        _langPopup = null;
        _langChevronRotate = null;
        _langTrigger = null;

        MorphStageToStep(_step, animateMorph);

        double contentWidth = StepSizes[_step].Width - 56;
        StepHost.Width = contentWidth;
        StepHost.Children.Clear();

        switch (_step)
        {
            case 0:
                BuildLanguageStep(contentWidth);
                break;
            case 1:
                BuildAppearanceStep();
                break;
            case 2:
                BuildWorkspaceStep();
                break;
            default:
                BuildReadyStep();
                break;
        }

        UpdateFooterControls();
        UpdateProgressDots(animateMorph);

        if (animateDir != 0 && AnimationsEnabled)
        {
            var tt = new TranslateTransform(animateDir * 18.0, 0);
            StepHost.RenderTransform = tt;
            StepHost.Opacity = 0.0;

            SpringMotion.AnimateFrom(this, $"step.{seq}.x", animateDir * 18.0, 0.0,
                SpringPreset.SmoothFollow,
                v => tt.X = v);
            SpringMotion.AnimateFrom(this, $"step.{seq}.op", 0.0, 1.0,
                SpringPreset.SmoothFadeIn,
                v => StepHost.Opacity = Math.Clamp(v, 0.0, 1.0));
        }
        else if (animateDir != 0)
        {
            StepHost.RenderTransform = Transform.Identity;
            SpringMotion.AnimateFrom(this, $"step.{seq}.op", 0.0, 1.0,
                SpringPreset.SmoothFadeIn,
                v => StepHost.Opacity = Math.Clamp(v, 0.0, 1.0));
        }
        else
        {
            StepHost.RenderTransform = Transform.Identity;
            StepHost.Opacity = 1.0;
        }
    }

    // ─── STEP 0: Narrow, Pure Language Step with Glass Dropdown ──────────────
    private void BuildLanguageStep(double contentWidth)
    {
        try
        {
            string logoFile = _isDark ? "sertach-ui-logo-white.png" : "sertach-ui-logo-black.png";
            var bmp = new BitmapImage(new Uri($"pack://application:,,,/Assets/{logoFile}", UriKind.Absolute));
            bmp.Freeze();
            var logo = new Image
            {
                Source = bmp,
                Width = 44,
                Height = 44,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
            StepHost.Children.Add(logo);
        }
        catch { }

        StepHost.Children.Add(new TextBlock
        {
            Text = "Sertach UI",
            FontFamily = DisplayFont,
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 14, 0, 0),
        });

        StepHost.Children.Add(new TextBlock
        {
            Text = Loc.T("onboarding.welcomeShort"),
            FontFamily = UiFont,
            FontSize = 13,
            Foreground = SecondaryBrush(),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 5, 0, 22),
        });

        StepHost.Children.Add(BuildLanguageDropdown(contentWidth));
    }

    private Border BuildLanguageDropdown(double dropdownWidth)
    {
        string activeCode = Loc.CurrentCode ?? "en";
        var activeLang = Loc.AvailableLanguages.FirstOrDefault(
            l => string.Equals(l.Code, activeCode, StringComparison.OrdinalIgnoreCase))
            ?? Loc.AvailableLanguages[0];

        var chevronRotate = new RotateTransform(0);
        _langChevronRotate = chevronRotate;

        var row = new DockPanel { LastChildFill = true };
        var chevron = new TextBlock
        {
            Text = "\uE70D",
            FontFamily = IconFont,
            FontSize = 10,
            Foreground = SecondaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 1, 0, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = chevronRotate,
        };
        DockPanel.SetDock(chevron, Dock.Right);
        row.Children.Add(chevron);

        row.Children.Add(new TextBlock
        {
            Text = activeLang.NativeName,
            FontFamily = UiFont,
            FontSize = 13.5,
            FontWeight = FontWeights.Medium,
            Foreground = PrimaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var trigger = new Border
        {
            Height = 44,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 0, 12, 0),
            Background = SubtleFillBrush(),
            BorderThickness = new Thickness(1),
            BorderBrush = SubtleBorderBrush(),
            Tag = "interactive",
            Cursor = Cursors.Hand,
            Child = row,
        };
        _langTrigger = trigger;

        var popupSurface = BuildLanguagePopupSurface(dropdownWidth, activeCode);
        var popup = new Popup
        {
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.None,
            Placement = PlacementMode.Bottom,
            VerticalOffset = 6,
            PlacementTarget = trigger,
            Child = popupSurface,
        };
        _langPopup = popup;

        popup.Opened += (_, _) =>
        {
            AnimateChevron(180.0);
            trigger.Background = SubtleHoverBrush();
            trigger.BorderBrush = SubtleBorderHoverBrush();

            var tt = popupSurface.RenderTransform as TranslateTransform;
            if (AnimationsEnabled && tt != null)
            {
                popupSurface.Opacity = 0.0;
                tt.Y = -6.0;
                SpringMotion.AnimateFrom(this, "lang.pop.op", 0.0, 1.0, SpringPreset.SmoothFadeIn,
                    v => popupSurface.Opacity = Math.Clamp(v, 0.0, 1.0));
                SpringMotion.AnimateFrom(this, "lang.pop.y", -6.0, 0.0, SpringPreset.Snappy,
                    v => tt.Y = v);
            }
            else
            {
                popupSurface.Opacity = 1.0;
                if (tt != null) tt.Y = 0.0;
            }
        };

        popup.Closed += (_, _) =>
        {
            AnimateChevron(0.0);
            trigger.Background = SubtleFillBrush();
            trigger.BorderBrush = SubtleBorderBrush();
        };

        trigger.MouseEnter += (_, _) =>
        {
            if (popup.IsOpen) return;
            trigger.Background = SubtleHoverBrush();
            trigger.BorderBrush = SubtleBorderHoverBrush();
        };
        trigger.MouseLeave += (_, _) =>
        {
            if (popup.IsOpen) return;
            trigger.Background = SubtleFillBrush();
            trigger.BorderBrush = SubtleBorderBrush();
        };
        trigger.MouseLeftButtonDown += (_, e) => e.Handled = true;
        trigger.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            popup.IsOpen = !popup.IsOpen;
        };

        return trigger;
    }

    private void AnimateChevron(double angle)
    {
        var rot = _langChevronRotate;
        if (rot == null) return;
        if (AnimationsEnabled)
        {
            SpringMotion.Animate(this, "lang.chev", rot.Angle, angle,
                SpringPreset.Snappy with { Precision = 0.5 },
                v => rot.Angle = v);
        }
        else
        {
            SpringMotion.Cancel(this, "lang.chev");
            rot.Angle = angle;
        }
    }

    private Grid BuildLanguagePopupSurface(double width, string activeCode)
    {
        Color accent = AccentColor();
        var list = new StackPanel { Margin = new Thickness(5) };

        var idleActiveBg = new SolidColorBrush(_isDark
            ? Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x12, 0x00, 0x00, 0x00));
        var hoverBg = new SolidColorBrush(_isDark
            ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x14, 0x00, 0x00, 0x00));

        foreach (var lang in Loc.AvailableLanguages)
        {
            bool active = string.Equals(lang.Code, activeCode, StringComparison.OrdinalIgnoreCase);

            var itemDock = new DockPanel { LastChildFill = true };
            if (active)
            {
                var check = new TextBlock
                {
                    Text = "\uE73E",
                    FontFamily = IconFont,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(accent),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0),
                };
                DockPanel.SetDock(check, Dock.Right);
                itemDock.Children.Add(check);
            }

            itemDock.Children.Add(new TextBlock
            {
                Text = lang.NativeName,
                FontFamily = UiFont,
                FontSize = 13,
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = PrimaryBrush(),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            var restBg = active ? idleActiveBg : Brushes.Transparent;
            var item = new Border
            {
                Height = 36,
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(12, 0, 10, 0),
                Background = restBg,
                Cursor = Cursors.Hand,
                Child = itemDock,
            };

            string codeCopy = lang.Code;
            item.MouseEnter += (_, _) => item.Background = hoverBg;
            item.MouseLeave += (_, _) => item.Background = restBg;
            item.MouseLeftButtonDown += (_, e) => e.Handled = true;
            item.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                CloseLangPopup();
                if (!string.Equals(codeCopy, activeCode, StringComparison.OrdinalIgnoreCase))
                {
                    _controller.SetLanguage(codeCopy);
                    ApplyTheme();
                    RenderStep(animateDir: 0, animateMorph: false);
                }
            };
            list.Children.Add(item);
        }

        var scroll = new ScrollViewer
        {
            MaxHeight = 244,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = list,
        };

        var popupBg = new SolidColorBrush(_isDark
            ? Color.FromArgb(0xF7, 0x1E, 0x20, 0x27)
            : Color.FromArgb(0xFC, 0xFF, 0xFF, 0xFF));

        var shadow = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = popupBg,
            IsHitTestVisible = false,
            Effect = new DropShadowEffect
            {
                BlurRadius = 22,
                ShadowDepth = 8,
                Direction = 270,
                Opacity = _isDark ? 0.48 : 0.18,
                Color = Colors.Black,
            },
        };

        var surface = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = popupBg,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(_isDark
                ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0x1E, 0x00, 0x00, 0x00)),
            Child = scroll,
        };
        RenderOptions.SetClearTypeHint(surface, ClearTypeHint.Enabled);

        var wrapper = new Grid
        {
            Width = width,
            FlowDirection = ShellSurface.FlowDirection,
            Margin = new Thickness(0, 0, 10, 14),
            RenderTransform = new TranslateTransform(0, 0),
        };
        wrapper.Children.Add(shadow);
        wrapper.Children.Add(surface);
        return wrapper;
    }

    // ─── STEP 1: Appearance ──────────────────────────────────────────────────
    private void BuildAppearanceStep()
    {
        AddStepHeader(Loc.T("onboarding.appearanceTitle"), Loc.T("onboarding.appearanceSubtitle"));

        string curTheme = _controller.PinnedStore.Settings.Theme ?? "adaptive";
        var cards = new Grid { Margin = new Thickness(0, 0, 0, 0) };
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var modes = new[]
        {
            ("adaptive", Loc.T("menu.themeAdaptive")),
            ("dark", Loc.T("menu.themeDark")),
            ("light", Loc.T("menu.themeLight")),
        };

        for (int i = 0; i < modes.Length; i++)
        {
            var (value, label) = modes[i];
            bool selected = string.Equals(curTheme, value, StringComparison.OrdinalIgnoreCase);
            var card = BuildThemePreviewCard(value, label, selected, () =>
            {
                _controller.SetThemeMode(value);
                ApplyTheme();
                RenderStep(animateDir: 0, animateMorph: false);
            });
            Grid.SetColumn(card, i * 2);
            cards.Children.Add(card);
        }
        StepHost.Children.Add(cards);

        StepHost.Children.Add(new Border
        {
            Height = 1,
            Background = DividerBrush(),
            Margin = new Thickness(0, 16, 0, 0),
        });

        StepHost.Children.Add(BuildWallpaperTintRow());
    }

    // ─── STEP 2: Workspace (Dock & Desktop) ──────────────────────────────────
    private void BuildWorkspaceStep()
    {
        AddStepHeader(Loc.T("onboarding.step2Title"), Loc.T("onboarding.step2Subtitle"));

        string curDock = _controller.PinnedStore.Settings.DockMode ?? "intellihide";
        var cards = new Grid();
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var modes = new[]
        {
            ("intellihide", Loc.T("settings.dockMode.intelliTitle")),
            ("autohide", Loc.T("settings.dockMode.autoTitle")),
            ("always", Loc.T("settings.dockMode.alwaysTitle")),
        };

        for (int i = 0; i < modes.Length; i++)
        {
            var (value, label) = modes[i];
            bool selected = string.Equals(curDock, value, StringComparison.OrdinalIgnoreCase);
            var card = BuildDockPreviewCard(value, label, selected, () =>
            {
                _controller.SetDockMode(value);
                RenderStep(animateDir: 0, animateMorph: false);
            });
            Grid.SetColumn(card, i * 2);
            cards.Children.Add(card);
        }
        StepHost.Children.Add(cards);

        StepHost.Children.Add(new Border
        {
            Height = 1,
            Background = DividerBrush(),
            Margin = new Thickness(0, 16, 0, 0),
        });

        StepHost.Children.Add(BuildFramelessToggleRow(
            Loc.T("onboarding.widgetsToggle"),
            _controller.PinnedStore.Settings.ShowDesktopWidgets,
            next =>
            {
                _controller.SetShowDesktopWidgets(next);
                RenderStep(animateDir: 0, animateMorph: false);
            }));

        StepHost.Children.Add(new Border
        {
            Height = 1,
            Background = DividerBrush(),
            Margin = new Thickness(4, 0, 4, 0),
        });

        StepHost.Children.Add(BuildFramelessToggleRow(
            Loc.T("onboarding.iconsToggle"),
            _controller.PinnedStore.Settings.ShowDesktopIcons,
            next =>
            {
                _controller.SetShowDesktopIcons(next);
                RenderStep(animateDir: 0, animateMorph: false);
            }));
    }

    // ─── STEP 3: Ready (Calm Bookend Finale) ─────────────────────────────────
    private void BuildReadyStep()
    {
        try
        {
            string logoFile = _isDark ? "sertach-ui-logo-white.png" : "sertach-ui-logo-black.png";
            var bmp = new BitmapImage(new Uri($"pack://application:,,,/Assets/{logoFile}", UriKind.Absolute));
            bmp.Freeze();
            var logo = new Image
            {
                Source = bmp,
                Width = 44,
                Height = 44,
                HorizontalAlignment = HorizontalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
            };
            RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);

            if (AnimationsEnabled)
            {
                var sc = new ScaleTransform(0.90, 0.90);
                logo.RenderTransform = sc;
                SpringMotion.AnimateFrom(this, "ready.logo.sc", 0.90, 1.0,
                    SpringPreset.SmoothPanelOpen with { Precision = 0.002 },
                    v => { sc.ScaleX = v; sc.ScaleY = v; },
                    delaySeconds: 0.06);
            }

            StepHost.Children.Add(logo);
        }
        catch { }

        StepHost.Children.Add(new TextBlock
        {
            Text = Loc.T("onboarding.readyTitle"),
            FontFamily = DisplayFont,
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 16, 0, 0),
        });

        StepHost.Children.Add(new TextBlock
        {
            Text = Loc.T("onboarding.readyShort"),
            FontFamily = UiFont,
            FontSize = 13,
            Foreground = SecondaryBrush(),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
        });
    }

    // ─── Component Builders ──────────────────────────────────────────────────
    private void AddStepHeader(string title, string subtitle)
    {
        StepHost.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = DisplayFont,
            FontSize = 21,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        });

        StepHost.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontFamily = UiFont,
            FontSize = 12.5,
            Foreground = SecondaryBrush(),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 18),
        });
    }

    private Border BuildThemePreviewCard(string mode, string label, bool selected, Action onClick)
    {
        var preview = new Border
        {
            Height = 86,
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            Margin = new Thickness(0, 0, 0, 9),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(_isDark
                ? Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0x16, 0x00, 0x00, 0x00)),
        };

        if (mode == "adaptive")
        {
            preview.Background = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromRgb(26, 30, 44), 0.0),
                    new(Color.FromRgb(26, 30, 44), 0.49),
                    new(Color.FromRgb(226, 232, 240), 0.51),
                    new(Color.FromRgb(226, 232, 240), 1.0),
                },
                new Point(0, 0), new Point(1, 1));
        }
        else if (mode == "dark")
        {
            preview.Background = new LinearGradientBrush(
                Color.FromRgb(18, 22, 34), Color.FromRgb(34, 41, 62), new Point(0, 0), new Point(1, 1));
        }
        else
        {
            preview.Background = new LinearGradientBrush(
                Color.FromRgb(236, 242, 250), Color.FromRgb(210, 222, 238), new Point(0, 0), new Point(1, 1));
        }

        bool lightMock = mode == "light";
        var mock = new Grid();
        mock.SizeChanged += (_, _) =>
        {
            if (mock.ActualWidth > 0 && mock.ActualHeight > 0)
                mock.Clip = new RectangleGeometry(new Rect(0, 0, mock.ActualWidth, mock.ActualHeight), 9, 9);
        };
        mock.Children.Add(new Border
        {
            Height = 7,
            CornerRadius = new CornerRadius(9, 9, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(lightMock ? Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x88, 0x10, 0x12, 0x18)),
        });
        mock.Children.Add(new Border
        {
            Width = 24,
            Height = 4,
            CornerRadius = new CornerRadius(2),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2.5, 0, 0),
            Background = new SolidColorBrush(Color.FromRgb(10, 12, 16)),
        });
        mock.Children.Add(new Border
        {
            Width = 76,
            Height = 40,
            CornerRadius = new CornerRadius(5),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(lightMock ? Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xB8, 0x1E, 0x22, 0x30)),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(lightMock ? Color.FromArgb(0x28, 0x00, 0x00, 0x00) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
        });
        mock.Children.Add(new Border
        {
            Width = 60,
            Height = 10,
            CornerRadius = new CornerRadius(5),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 6),
            Background = new SolidColorBrush(lightMock ? Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xB0, 0x14, 0x16, 0x1E)),
        });
        preview.Child = mock;

        return WrapPreviewCard(preview, label, selected, onClick);
    }

    private Border BuildDockPreviewCard(string mode, string label, bool selected, Action onClick)
    {
        Color accent = AccentColor();
        var preview = new Border
        {
            Height = 84,
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            Margin = new Thickness(0, 0, 0, 9),
            Background = new LinearGradientBrush(
                _isDark ? Color.FromRgb(22, 27, 42) : Color.FromRgb(224, 232, 245),
                _isDark ? Color.FromRgb(36, 44, 68) : Color.FromRgb(200, 214, 235),
                new Point(0, 0), new Point(1, 1)),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(_isDark
                ? Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0x16, 0x00, 0x00, 0x00)),
        };

        var mock = new Grid();
        mock.SizeChanged += (_, _) =>
        {
            if (mock.ActualWidth > 0 && mock.ActualHeight > 0)
                mock.Clip = new RectangleGeometry(new Rect(0, 0, mock.ActualWidth, mock.ActualHeight), 9, 9);
        };
        mock.Children.Add(new Border
        {
            Margin = new Thickness(12, 12, 12, mode == "always" ? 23 : 9),
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(_isDark
                ? Color.FromArgb(0x68, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0xB4, 0xFF, 0xFF, 0xFF)),
        });

        var dockDots = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        for (int d = 0; d < 4; d++)
        {
            dockDots.Children.Add(new Border
            {
                Width = 7,
                Height = 7,
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(2, 0, 2, 0),
                Background = d == 1
                    ? new SolidColorBrush(accent)
                    : new SolidColorBrush(Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF)),
            });
        }

        if (mode == "autohide")
        {
            // Minimal tucked bottom-edge reveal indicator
            mock.Children.Add(new Border
            {
                Width = 34,
                Height = 3,
                CornerRadius = new CornerRadius(1.5),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 3),
                Background = new SolidColorBrush(_isDark
                    ? Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF)
                    : Color.FromArgb(0x66, 0x0F, 0x17, 0x2A)),
            });
        }
        else if (mode == "intellihide")
        {
            // Subtle bottom dock bar that steps aside when windows approach
            mock.Children.Add(new Border
            {
                Width = 56,
                Height = 5,
                CornerRadius = new CornerRadius(2.5),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 3),
                Background = new SolidColorBrush(Color.FromArgb(0x88, accent.R, accent.G, accent.B)),
            });
        }
        else
        {
            // Always visible floating dock pill
            mock.Children.Add(new Border
            {
                Width = 60,
                Height = 13,
                CornerRadius = new CornerRadius(6.5),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 5),
                Background = new SolidColorBrush(_isDark
                    ? Color.FromArgb(0xC8, 0x10, 0x12, 0x18)
                    : Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
                Child = dockDots,
            });
        }
        preview.Child = mock;

        return WrapPreviewCard(preview, label, selected, onClick);
    }

    private Border WrapPreviewCard(Border preview, string label, bool selected, Action onClick)
    {
        Color accent = AccentColor();
        var content = new StackPanel();
        content.Children.Add(preview);
        content.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = UiFont,
            FontSize = 12.5,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = selected ? PrimaryBrush() : SecondaryBrush(),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var restBg = selected
            ? new SolidColorBrush(Color.FromArgb(0x1E, accent.R, accent.G, accent.B))
            : SubtleFillBrush();
        var hoverBg = selected
            ? new SolidColorBrush(Color.FromArgb(0x26, accent.R, accent.G, accent.B))
            : SubtleHoverBrush();
        var restBorder = selected ? new SolidColorBrush(accent) : SubtleBorderBrush();
        var hoverBorder = selected ? new SolidColorBrush(accent) : SubtleBorderHoverBrush();

        var card = new Border
        {
            Padding = new Thickness(8, 8, 8, 10),
            CornerRadius = new CornerRadius(14),
            Background = restBg,
            BorderThickness = new Thickness(selected ? 1.5 : 1),
            BorderBrush = restBorder,
            Tag = "interactive",
            Cursor = Cursors.Hand,
            Child = content,
        };
        card.MouseEnter += (_, _) =>
        {
            card.Background = hoverBg;
            card.BorderBrush = hoverBorder;
        };
        card.MouseLeave += (_, _) =>
        {
            card.Background = restBg;
            card.BorderBrush = restBorder;
        };
        card.MouseLeftButtonDown += (_, e) => e.Handled = true;
        card.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(); };
        return card;
    }

    private Border BuildWallpaperTintRow()
    {
        bool isOn = _controller.PinnedStore.Settings.WallpaperTintEnabled;
        var dock = new DockPanel { LastChildFill = true };

        var toggle = BuildTogglePill(isOn);
        DockPanel.SetDock(toggle, Dock.Right);
        dock.Children.Add(toggle);

        var swatches = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 0),
        };
        var wp = _controller.WallpaperPalette.Current;
        Color[] colors = wp.HasPalette
            ? (_isDark
                ? [wp.AccentDark, wp.Dominant, wp.SurfaceDarkBot]
                : [wp.AccentLight, wp.Dominant, wp.SurfaceLightBot])
            : [Color.FromRgb(96, 205, 255), Color.FromRgb(56, 189, 248), Color.FromRgb(99, 102, 241)];

        foreach (Color c in colors)
        {
            swatches.Children.Add(new Ellipse
            {
                Width = 12,
                Height = 12,
                Margin = new Thickness(0, 0, -4, 0),
                Fill = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B)),
                Stroke = new SolidColorBrush(_isDark ? Color.FromRgb(26, 28, 34) : Colors.White),
                StrokeThickness = 1.5,
            });
        }
        DockPanel.SetDock(swatches, Dock.Left);
        dock.Children.Add(swatches);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 12, 0) };
        text.Children.Add(new TextBlock
        {
            Text = Loc.T("settings.wallpaperTint.title"),
            FontFamily = UiFont,
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = PrimaryBrush(),
        });
        text.Children.Add(new TextBlock
        {
            Text = Loc.T("settings.wallpaperTint.desc"),
            FontFamily = UiFont,
            FontSize = 11.5,
            Foreground = SecondaryBrush(),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        dock.Children.Add(text);

        var row = new Border
        {
            Margin = new Thickness(0, 6, 0, 0),
            Padding = new Thickness(6, 10, 6, 10),
            CornerRadius = new CornerRadius(10),
            Background = Brushes.Transparent,
            Tag = "interactive",
            Cursor = Cursors.Hand,
            Child = dock,
        };
        row.MouseEnter += (_, _) => row.Background = SubtleFillBrush();
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonDown += (_, e) => e.Handled = true;
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _controller.SetWallpaperTintEnabled(!isOn);
            ApplyTheme();
            RenderStep(animateDir: 0, animateMorph: false);
        };
        return row;
    }

    private Border BuildFramelessToggleRow(string label, bool isOn, Action<bool> onToggle)
    {
        var dock = new DockPanel { LastChildFill = true };
        var toggle = BuildTogglePill(isOn);
        DockPanel.SetDock(toggle, Dock.Right);
        dock.Children.Add(toggle);

        dock.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = UiFont,
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = PrimaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var row = new Border
        {
            Height = 42,
            Padding = new Thickness(6, 0, 6, 0),
            CornerRadius = new CornerRadius(10),
            Background = Brushes.Transparent,
            Tag = "interactive",
            Cursor = Cursors.Hand,
            Child = dock,
        };
        row.MouseEnter += (_, _) => row.Background = SubtleFillBrush();
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonDown += (_, e) => e.Handled = true;
        row.MouseLeftButtonUp += (_, e) => { e.Handled = true; onToggle(!isOn); };
        return row;
    }

    private Border BuildTogglePill(bool isOn)
    {
        return new Border
        {
            Width = 38,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Background = isOn ? AccentBrush() : SubtleFillBrush(),
            BorderThickness = new Thickness(1),
            BorderBrush = isOn ? Brushes.Transparent : SubtleBorderBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            Child = new Ellipse
            {
                Width = 14,
                Height = 14,
                Fill = isOn
                    ? new SolidColorBrush(_isDark ? Color.FromRgb(10, 18, 26) : Colors.White)
                    : SecondaryBrush(),
                HorizontalAlignment = isOn ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Margin = new Thickness(3, 0, 3, 0),
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    // ─── Chrome & Navigation ─────────────────────────────────────────────────
    private void MarkCompletedOnce()
    {
        if (_completedSaved) return;
        _completedSaved = true;
        if (!_controller.PinnedStore.Settings.HasCompletedOnboarding)
        {
            _controller.PinnedStore.Settings.HasCompletedOnboarding = true;
            _controller.PinnedStore.SaveSettings();
        }
    }

    private void ShellSurface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (_langPopup?.IsOpen == true) return;

        DependencyObject? cur = e.OriginalSource as DependencyObject;
        while (cur != null && !ReferenceEquals(cur, ShellSurface))
        {
            if (cur is FrameworkElement fe && Equals(fe.Tag, "interactive"))
                return;
            cur = VisualTreeHelper.GetParent(cur);
        }

        try { DragMove(); } catch { }
    }

    private void Button_SwallowDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void CloseBtn_MouseEnter(object sender, MouseEventArgs e) =>
        CloseBtn.Background = new SolidColorBrush(Color.FromArgb(0x2E, 0xEF, 0x44, 0x44));

    private void CloseBtn_MouseLeave(object sender, MouseEventArgs e) =>
        CloseBtn.Background = Brushes.Transparent;

    private void LeftActionBtn_MouseEnter(object sender, MouseEventArgs e) =>
        LeftActionBtn.Background = SubtleHoverBrush();

    private void LeftActionBtn_MouseLeave(object sender, MouseEventArgs e) =>
        LeftActionBtn.Background = Brushes.Transparent;

    private void NextBtn_MouseEnter(object sender, MouseEventArgs e)
    {
        Color a = AccentColor();
        Color hover = _isDark
            ? Color.FromRgb(
                (byte)Math.Min(255, a.R + 22),
                (byte)Math.Min(255, a.G + 18),
                (byte)Math.Min(255, a.B + 12))
            : Color.FromRgb(
                (byte)Math.Max(0, a.R - 18),
                (byte)Math.Max(0, a.G - 18),
                (byte)Math.Max(0, a.B - 18));
        NextBtn.Background = new SolidColorBrush(hover);
    }

    private void NextBtn_MouseLeave(object sender, MouseEventArgs e)
    {
        NextBtn.Background = new SolidColorBrush(AccentColor());
    }

    private void CloseBtn_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        CloseWithAnimation();
    }

    private void LeftActionBtn_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_step == 0)
            CloseWithAnimation();
        else
            NavigateTo(_step - 1);
    }

    private void NextBtn_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_step < StepSizes.Length - 1)
            NavigateTo(_step + 1);
        else
            CloseWithAnimation();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_langPopup?.IsOpen == true)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseLangPopup();
            }
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseWithAnimation();
        }
        else if (e.Key == Key.Right || e.Key == Key.Enter)
        {
            e.Handled = true;
            if (_step < StepSizes.Length - 1)
                NavigateTo(_step + 1);
            else
                CloseWithAnimation();
        }
        else if (e.Key == Key.Left && _step > 0)
        {
            e.Handled = true;
            NavigateTo(_step - 1);
        }
    }
}
