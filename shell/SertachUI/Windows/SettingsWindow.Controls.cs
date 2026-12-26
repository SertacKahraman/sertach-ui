using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using SertachUI.Services;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Windows;

public partial class SettingsWindow
{
    private enum ButtonVariant
    {
        Primary,
        Secondary,
        Subtle,
        Danger,
    }

    private sealed record DropdownOption(string Key, string Label, string? Subtitle = null);

    // ─────────────────────────────────────────────────────────────────────────
    // THEME TOKEN PALETTE (Restrained native WinUI 3 neutrals + system accent)
    // ─────────────────────────────────────────────────────────────────────────
    private SolidColorBrush PrimaryBrush() => new(_isDark ? Color.FromArgb(245, 255, 255, 255) : Color.FromRgb(26, 28, 33));
    private SolidColorBrush SecondaryBrush() => new(_isDark ? Color.FromArgb(182, 255, 255, 255) : Color.FromRgb(92, 97, 108));
    private SolidColorBrush TertiaryBrush() => new(_isDark ? Color.FromArgb(128, 255, 255, 255) : Color.FromRgb(126, 132, 145));
    private SolidColorBrush AccentBrush() => new(_accentColor);
    private SolidColorBrush AccentHoverBrush() => new(_accentHoverColor);
    private SolidColorBrush AccentInkBrush() => new(_accentInkColor);
    private SolidColorBrush SurfaceBrush() => new(_isDark ? Color.FromArgb(14, 255, 255, 255) : Color.FromArgb(236, 255, 255, 255));
    private SolidColorBrush SurfaceHoverBrush() => new(_isDark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(255, 255, 255, 255));
    private SolidColorBrush SurfaceBorderBrush() => new(_isDark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0));
    private SolidColorBrush DividerBrush() => new(_isDark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0));
    private SolidColorBrush ControlFillBrush() => new(_isDark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(245, 255, 255, 255));
    private SolidColorBrush ControlHoverBrush() => new(_isDark ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(255, 244, 246, 249));
    private SolidColorBrush DangerBrush() => new(Color.FromRgb(196, 43, 28));
    private SolidColorBrush DangerHoverBrush() => new(Color.FromRgb(172, 36, 22));

    // ─────────────────────────────────────────────────────────────────────────
    // STRUCTURAL BUILDERS
    // ─────────────────────────────────────────────────────────────────────────
    private void AddPageHeader(string title, string subtitle)
    {
        PageContentHost.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = DisplayFont,
            FontSize = 26,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
        });
        PageContentHost.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontFamily = UiFont,
            FontSize = 13,
            Foreground = SecondaryBrush(),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 20),
            LineHeight = 19,
        });
    }

    private void AddSectionHeading(string text, bool isFirst = false)
    {
        PageContentHost.Children.Add(new TextBlock
        {
            Text = text,
            FontFamily = UiFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
            Margin = new Thickness(2, isFirst ? 2 : 22, 0, 8),
        });
    }

    private Border CreateSettingsGroup(bool rowsHaveIcons, params UIElement[] rows)
    {
        var stack = new StackPanel();
        double dividerInset = rowsHaveIcons ? 48 : 16;

        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0)
            {
                stack.Children.Add(new Border
                {
                    Height = 1,
                    Background = DividerBrush(),
                    Margin = new Thickness(dividerInset, 0, 0, 0),
                });
            }
            stack.Children.Add(rows[i]);
        }

        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = SurfaceBrush(),
            BorderThickness = new Thickness(1),
            BorderBrush = SurfaceBorderBrush(),
            ClipToBounds = true,
            Child = stack,
        };
    }

    private FrameworkElement CreateSettingRow(
        string? glyph,
        string title,
        string? description,
        UIElement? rightControl = null,
        string? subtleTag = null,
        bool isEnabled = true,
        Action? onRowClick = null,
        UIElement? belowContent = null,
        bool allowVerticalCenter = true)
    {
        var rootStack = new StackPanel();
        var grid = new Grid
        {
            MinHeight = string.IsNullOrWhiteSpace(description) ? 48 : 58,
            Opacity = isEnabled ? 1.0 : 0.45,
            IsHitTestVisible = isEnabled,
        };

        bool hasIcon = !string.IsNullOrEmpty(glyph);
        if (hasIcon)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        }
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (rightControl != null)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        int col = 0;
        if (hasIcon)
        {
            var icon = new TextBlock
            {
                Text = glyph,
                FontFamily = FluentIconFont,
                FontSize = 15,
                Foreground = SecondaryBrush(),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = allowVerticalCenter ? VerticalAlignment.Center : VerticalAlignment.Top,
                Margin = new Thickness(0, allowVerticalCenter ? 0 : 2, 0, 0),
            };
            Grid.SetColumn(icon, col++);
            grid.Children.Add(icon);
        }

        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, rightControl != null ? 18 : 0, 0),
        };

        var titleLine = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleLine.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = UiFont,
            FontSize = 13.5,
            FontWeight = FontWeights.Medium,
            Foreground = PrimaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        if (!string.IsNullOrWhiteSpace(subtleTag))
        {
            titleLine.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(8, 0, 0, 0),
                Background = new SolidColorBrush(_isDark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(12, 0, 0, 0)),
                Child = new TextBlock
                {
                    Text = subtleTag,
                    FontFamily = MonoFont,
                    FontSize = 10.5,
                    Foreground = SecondaryBrush(),
                    VerticalAlignment = VerticalAlignment.Center,
                },
            });
        }
        textStack.Children.Add(titleLine);

        if (!string.IsNullOrWhiteSpace(description))
        {
            textStack.Children.Add(new TextBlock
            {
                Text = description,
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = SecondaryBrush(),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 16.5,
                Margin = new Thickness(0, 2, 0, 0),
            });
        }

        Grid.SetColumn(textStack, col++);
        grid.Children.Add(textStack);

        if (rightControl != null)
        {
            if (rightControl is FrameworkElement fe)
            {
                fe.VerticalAlignment = VerticalAlignment.Center;
            }
            Grid.SetColumn(rightControl, col);
            grid.Children.Add(rightControl);
        }

        rootStack.Children.Add(grid);

        if (belowContent != null)
        {
            var belowWrap = new Border
            {
                Margin = new Thickness(hasIcon ? 32 : 0, 10, 0, 2),
                IsHitTestVisible = isEnabled,
                Opacity = isEnabled ? 1.0 : 0.45,
                Child = belowContent,
            };
            rootStack.Children.Add(belowWrap);
        }

        var padBorder = new Border
        {
            Padding = new Thickness(16, 11, 16, 11),
            Background = Brushes.Transparent,
            Child = rootStack,
        };

        if (onRowClick != null && isEnabled)
        {
            var hover = new SolidColorBrush(_isDark ? Color.FromArgb(10, 255, 255, 255) : Color.FromArgb(8, 0, 0, 0));
            var btn = new Button
            {
                Content = padBorder,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Style = _cleanButtonStyle,
            };
            btn.MouseEnter += (_, _) => padBorder.Background = hover;
            btn.MouseLeave += (_, _) => padBorder.Background = Brushes.Transparent;
            btn.Click += (_, _) => onRowClick();
            return btn;
        }

        return padBorder;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // INTERACTIVE CONTROLS (in-place animated state, zero flicker)
    // ─────────────────────────────────────────────────────────────────────────
    private UIElement CreateToggleControl(
        bool initialState,
        Action<bool> onChanged,
        bool showStateLabel = true)
    {
        bool isOn = initialState;

        var wrap = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        TextBlock? label = null;
        if (showStateLabel)
        {
            label = new TextBlock
            {
                Text = isOn ? Loc.T("common.on") : Loc.T("common.off"),
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = SecondaryBrush(),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                MinWidth = 34,
                TextAlignment = TextAlignment.Right,
            };
            wrap.Children.Add(label);
        }

        var thumbTransform = new TranslateTransform(isOn ? 18 : 0, 0);
        var thumb = new Ellipse
        {
            Width = 12,
            Height = 12,
            Fill = GetToggleThumbBrush(isOn),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = thumbTransform,
        };

        var track = new Border
        {
            Width = 40,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Background = GetToggleTrackBrush(isOn),
            BorderThickness = new Thickness(1),
            BorderBrush = GetToggleBorderBrush(isOn),
            Padding = new Thickness(3, 0, 3, 0),
            Child = thumb,
        };

        var btn = new Button
        {
            Content = track,
            Style = _cleanButtonStyle,
            VerticalAlignment = VerticalAlignment.Center,
        };

        void ApplyVisual(bool state, bool animate)
        {
            track.Background = GetToggleTrackBrush(state);
            track.BorderBrush = GetToggleBorderBrush(state);
            thumb.Fill = GetToggleThumbBrush(state);
            if (label != null) label.Text = state ? Loc.T("common.on") : Loc.T("common.off");

            if (animate)
            {
                var anim = new DoubleAnimation(state ? 18 : 0, TimeSpan.FromMilliseconds(140)) { EasingFunction = EaseOut };
                thumbTransform.BeginAnimation(TranslateTransform.XProperty, anim);
            }
            else
            {
                thumbTransform.BeginAnimation(TranslateTransform.XProperty, null);
                thumbTransform.X = state ? 18 : 0;
            }
        }

        btn.MouseEnter += (_, _) =>
        {
            track.Background = isOn
                ? AccentHoverBrush()
                : new SolidColorBrush(_isDark ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0));
        };
        btn.MouseLeave += (_, _) => track.Background = GetToggleTrackBrush(isOn);

        btn.Click += (_, _) =>
        {
            isOn = !isOn;
            ApplyVisual(isOn, animate: true);
            onChanged(isOn);
        };

        wrap.Children.Add(btn);
        return wrap;
    }

    private SolidColorBrush GetToggleTrackBrush(bool isOn) => isOn
        ? AccentBrush()
        : new SolidColorBrush(Colors.Transparent);

    private SolidColorBrush GetToggleBorderBrush(bool isOn) => isOn
        ? AccentBrush()
        : new SolidColorBrush(_isDark ? Color.FromArgb(148, 255, 255, 255) : Color.FromArgb(142, 0, 0, 0));

    private SolidColorBrush GetToggleThumbBrush(bool isOn) => isOn
        ? AccentInkBrush()
        : new SolidColorBrush(_isDark ? Color.FromArgb(205, 255, 255, 255) : Color.FromArgb(175, 0, 0, 0));

    private UIElement CreateSegmentedControl(
        (string Key, string Label)[] options,
        string selectedKey,
        Action<string> onSelect)
    {
        var track = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(3),
            Background = new SolidColorBrush(_isDark ? Color.FromArgb(20, 0, 0, 0) : Color.FromArgb(14, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            BorderBrush = SurfaceBorderBrush(),
        };

        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var opt in options)
        {
            bool active = string.Equals(opt.Key, selectedKey, StringComparison.OrdinalIgnoreCase);
            var pill = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(12, 4, 12, 4),
                Background = active
                    ? new SolidColorBrush(_isDark ? Color.FromArgb(46, 255, 255, 255) : Colors.White)
                    : Brushes.Transparent,
                BorderThickness = new Thickness(active ? 1 : 0),
                BorderBrush = active ? SurfaceBorderBrush() : Brushes.Transparent,
                Child = new TextBlock
                {
                    Text = opt.Label,
                    FontFamily = UiFont,
                    FontSize = 12,
                    FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = active ? PrimaryBrush() : SecondaryBrush(),
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };

            var btn = new Button { Content = pill, Style = _cleanButtonStyle };
            string keyCopy = opt.Key;
            btn.MouseEnter += (_, _) =>
            {
                if (!active) pill.Background = new SolidColorBrush(_isDark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0));
            };
            btn.MouseLeave += (_, _) =>
            {
                if (!active) pill.Background = Brushes.Transparent;
            };
            btn.Click += (_, _) =>
            {
                if (!active) onSelect(keyCopy);
            };
            panel.Children.Add(btn);
        }

        track.Child = panel;
        return track;
    }

    private UIElement CreateDropdownButton(
        string selectedLabel,
        IReadOnlyList<DropdownOption> options,
        string selectedKey,
        Action<string> onSelect)
    {
        var popup = new Popup
        {
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            Placement = PlacementMode.Bottom,
            VerticalOffset = 4,
            HorizontalOffset = 0,
        };

        var triggerBorder = new Border
        {
            Height = 32,
            MinWidth = 178,
            MaxWidth = 260,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 0, 10, 0),
            Background = ControlFillBrush(),
            BorderThickness = new Thickness(1),
            BorderBrush = SurfaceBorderBrush(),
        };

        var triggerDock = new DockPanel { LastChildFill = true };
        var chevron = new TextBlock
        {
            Text = "\uE70D",
            FontFamily = FluentIconFont,
            FontSize = 10,
            Foreground = SecondaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 1, 0, 0),
        };
        DockPanel.SetDock(chevron, Dock.Right);
        triggerDock.Children.Add(chevron);
        triggerDock.Children.Add(new TextBlock
        {
            Text = selectedLabel,
            FontFamily = UiFont,
            FontSize = 12.5,
            Foreground = PrimaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        triggerBorder.Child = triggerDock;

        var triggerBtn = new Button
        {
            Content = triggerBorder,
            Style = _cleanButtonStyle,
        };
        popup.PlacementTarget = triggerBtn;

        triggerBtn.MouseEnter += (_, _) => triggerBorder.Background = ControlHoverBrush();
        triggerBtn.MouseLeave += (_, _) => triggerBorder.Background = ControlFillBrush();

        // Popup menu surface
        var listPanel = new StackPanel { Margin = new Thickness(4) };
        foreach (var opt in options)
        {
            bool active = string.Equals(opt.Key, selectedKey, StringComparison.OrdinalIgnoreCase);
            var itemIdle = active
                ? new SolidColorBrush(_isDark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0))
                : Brushes.Transparent;
            var itemHover = new SolidColorBrush(_isDark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0));

            var itemGrid = new Grid { MinHeight = 32 };
            itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            if (active)
            {
                var check = new Border
                {
                    Width = 3,
                    Height = 14,
                    CornerRadius = new CornerRadius(1.5),
                    Background = AccentBrush(),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(-4, 0, 0, 0),
                };
                itemGrid.Children.Add(check);

                var checkGlyph = new TextBlock
                {
                    Text = "\uE73E",
                    FontFamily = FluentIconFont,
                    FontSize = 11,
                    Foreground = AccentBrush(),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(checkGlyph, 0);
                itemGrid.Children.Add(checkGlyph);
            }

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 4, 8, 4) };
            textStack.Children.Add(new TextBlock
            {
                Text = opt.Label,
                FontFamily = UiFont,
                FontSize = 12.5,
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = PrimaryBrush(),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            if (!string.IsNullOrWhiteSpace(opt.Subtitle))
            {
                textStack.Children.Add(new TextBlock
                {
                    Text = opt.Subtitle,
                    FontFamily = UiFont,
                    FontSize = 11,
                    Foreground = TertiaryBrush(),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            }
            Grid.SetColumn(textStack, 1);
            itemGrid.Children.Add(textStack);

            var itemBorder = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 1, 8, 1),
                Margin = new Thickness(0, 1, 0, 1),
                Background = itemIdle,
                Child = itemGrid,
            };

            var itemBtn = new Button
            {
                Content = itemBorder,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Style = _cleanButtonStyle,
            };
            string keyCopy = opt.Key;
            itemBtn.MouseEnter += (_, _) => itemBorder.Background = itemHover;
            itemBtn.MouseLeave += (_, _) => itemBorder.Background = itemIdle;
            itemBtn.Click += (_, _) =>
            {
                popup.IsOpen = false;
                onSelect(keyCopy);
            };
            listPanel.Children.Add(itemBtn);
        }

        var scroll = new ScrollViewer
        {
            MaxHeight = 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = listPanel,
        };

        var menuBg = new SolidColorBrush(_isDark ? Color.FromArgb(248, 42, 44, 51) : Color.FromArgb(252, 255, 255, 255));
        var menuShadow = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = menuBg,
            IsHitTestVisible = false,
            Effect = new DropShadowEffect
            {
                BlurRadius = 18,
                ShadowDepth = 6,
                Direction = 270,
                Opacity = _isDark ? 0.42 : 0.16,
                Color = Colors.Black,
            },
        };

        var menuSurface = new Border
        {
            MinWidth = 216,
            MaxWidth = 280,
            CornerRadius = new CornerRadius(8),
            Background = menuBg,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(32, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0)),
            Child = scroll,
        };
        RenderOptions.SetClearTypeHint(menuSurface, ClearTypeHint.Enabled);

        var menuWrapper = new Grid
        {
            FlowDirection = FlowDirection,
            Margin = new Thickness(0, 0, 12, 12),
        };
        menuWrapper.Children.Add(menuShadow);
        menuWrapper.Children.Add(menuSurface);
        popup.Child = menuWrapper;

        triggerBtn.Click += (_, _) => popup.IsOpen = !popup.IsOpen;
        return triggerBtn;
    }

    private FrameworkElement CreateRadioRow(
        string glyph,
        string title,
        string description,
        bool selected,
        Action onSelect)
    {
        var ring = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(selected ? 5 : 1.5),
            BorderBrush = selected
                ? AccentBrush()
                : new SolidColorBrush(_isDark ? Color.FromArgb(140, 255, 255, 255) : Color.FromArgb(124, 0, 0, 0)),
            Background = selected ? AccentInkBrush() : Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
        };

        return CreateSettingRow(glyph, title, description, ring, onRowClick: onSelect);
    }

    private Button CreateButton(
        string text,
        ButtonVariant variant,
        Action onClick,
        string? glyph = null,
        Thickness? margin = null)
    {
        SolidColorBrush idleBg;
        SolidColorBrush hoverBg;
        SolidColorBrush borderBrush;
        SolidColorBrush fg;
        FontWeight weight = FontWeights.Normal;

        switch (variant)
        {
            case ButtonVariant.Primary:
                idleBg = AccentBrush();
                hoverBg = AccentHoverBrush();
                borderBrush = new SolidColorBrush(Colors.Transparent);
                fg = AccentInkBrush();
                weight = FontWeights.SemiBold;
                break;
            case ButtonVariant.Danger:
                idleBg = DangerBrush();
                hoverBg = DangerHoverBrush();
                borderBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
                fg = Brushes.White;
                weight = FontWeights.SemiBold;
                break;
            case ButtonVariant.Subtle:
                idleBg = new SolidColorBrush(Colors.Transparent);
                hoverBg = new SolidColorBrush(_isDark ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0));
                borderBrush = new SolidColorBrush(Colors.Transparent);
                fg = PrimaryBrush();
                break;
            default: // Secondary
                idleBg = ControlFillBrush();
                hoverBg = ControlHoverBrush();
                borderBrush = SurfaceBorderBrush();
                fg = PrimaryBrush();
                break;
        }

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        if (!string.IsNullOrEmpty(glyph))
        {
            row.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = FluentIconFont,
                FontSize = 12.5,
                Foreground = fg,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0),
            });
        }
        row.Children.Add(new TextBlock
        {
            Text = text,
            FontFamily = UiFont,
            FontSize = 12.5,
            FontWeight = weight,
            Foreground = fg,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var border = new Border
        {
            Height = 32,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 0, 14, 0),
            Background = idleBg,
            BorderThickness = new Thickness(1),
            BorderBrush = borderBrush,
            Child = row,
        };

        var btn = new Button
        {
            Content = border,
            Margin = margin ?? new Thickness(0),
            Style = _cleanButtonStyle,
        };
        btn.MouseEnter += (_, _) => border.Background = hoverBg;
        btn.MouseLeave += (_, _) => border.Background = idleBg;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private Button CreateIconButton(string glyph, string tooltip, Action onClick, Thickness? margin = null)
    {
        var idleBg = new SolidColorBrush(Colors.Transparent);
        var hoverBg = new SolidColorBrush(_isDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0));

        var border = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(6),
            Background = idleBg,
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = FluentIconFont,
                FontSize = 13,
                Foreground = SecondaryBrush(),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        var btn = new Button
        {
            Content = border,
            ToolTip = tooltip,
            Margin = margin ?? new Thickness(0),
            Style = _cleanButtonStyle,
        };
        btn.MouseEnter += (_, _) => border.Background = hoverBg;
        btn.MouseLeave += (_, _) => border.Background = idleBg;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // HIGH-CRAFT VISUAL PREVIEWS (Layout, Material Swatches, Icon Styles, Displays)
    // ─────────────────────────────────────────────────────────────────────────
    private UIElement CreateLayoutPreviewCard(
        bool inverted,
        string title,
        string desc,
        bool selected,
        Action onSelect)
    {
        var wallBrush = new LinearGradientBrush(
            _isDark ? Color.FromRgb(26, 38, 62) : Color.FromRgb(186, 208, 238),
            _isDark ? Color.FromRgb(38, 28, 56) : Color.FromRgb(220, 214, 238),
            new System.Windows.Point(0, 0),
            new System.Windows.Point(1, 1));

        var screen = new Border
        {
            Height = 104,
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0, 0, 0, 12),
            Background = wallBrush,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0)),
            ClipToBounds = true,
        };

        var scene = new Grid();

        // Subtle wallpaper glow shape for depth
        scene.Children.Add(new Ellipse
        {
            Width = 110,
            Height = 76,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = inverted ? VerticalAlignment.Bottom : VerticalAlignment.Top,
            Margin = new Thickness(0, inverted ? 0 : -14, -18, inverted ? -16 : 0),
            Fill = new SolidColorBrush(_isDark ? Color.FromArgb(38, 120, 170, 255) : Color.FromArgb(72, 255, 255, 255)),
        });

        // Subtle desktop window silhouette
        var windowSilhouette = new Border
        {
            Width = 108,
            Height = 46,
            CornerRadius = new CornerRadius(5),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, inverted ? 12 : -6, 0, inverted ? -6 : 12),
            Background = new SolidColorBrush(_isDark ? Color.FromArgb(140, 26, 28, 36) : Color.FromArgb(185, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0)),
        };
        var winDots = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(7, 6, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        for (int i = 0; i < 3; i++)
        {
            winDots.Children.Add(new Ellipse
            {
                Width = 4,
                Height = 4,
                Margin = new Thickness(0, 0, 3, 0),
                Fill = new SolidColorBrush(_isDark ? Color.FromArgb(90, 255, 255, 255) : Color.FromArgb(65, 0, 0, 0)),
            });
        }
        windowSilhouette.Child = winDots;
        scene.Children.Add(windowSilhouette);

        // Mini status bar
        var statusBar = new Border
        {
            Height = 11,
            VerticalAlignment = inverted ? VerticalAlignment.Bottom : VerticalAlignment.Top,
            Background = new SolidColorBrush(_isDark ? Color.FromArgb(110, 14, 15, 20) : Color.FromArgb(140, 255, 255, 255)),
        };
        var barGrid = new Grid { Margin = new Thickness(7, 0, 7, 0) };
        barGrid.Children.Add(new Border
        {
            Width = 18,
            Height = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = new SolidColorBrush(_isDark ? Color.FromArgb(150, 255, 255, 255) : Color.FromArgb(130, 0, 0, 0)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        });
        barGrid.Children.Add(new Border
        {
            Width = 24,
            Height = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = new SolidColorBrush(_isDark ? Color.FromArgb(130, 255, 255, 255) : Color.FromArgb(110, 0, 0, 0)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        });
        statusBar.Child = barGrid;
        scene.Children.Add(statusBar);

        // Dynamic Island pill
        var island = new Border
        {
            Width = 42,
            Height = 9,
            CornerRadius = new CornerRadius(4.5),
            Background = new SolidColorBrush(Color.FromRgb(14, 14, 16)),
            VerticalAlignment = inverted ? VerticalAlignment.Bottom : VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, inverted ? 0 : 2.5, 0, inverted ? 2.5 : 0),
        };
        island.Child = new Ellipse
        {
            Width = 3,
            Height = 3,
            Fill = new SolidColorBrush(Color.FromRgb(82, 198, 255)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 3.5, 0),
        };
        scene.Children.Add(island);

        // Floating Dock with mini colored app squares
        var dockRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        Color[] tileColors =
        {
            Color.FromRgb(96, 165, 250),
            Color.FromRgb(52, 211, 153),
            Color.FromRgb(251, 191, 36),
            Color.FromRgb(167, 139, 250),
            Color.FromRgb(248, 113, 113),
        };
        foreach (var tc in tileColors)
        {
            dockRow.Children.Add(new Border
            {
                Width = 9,
                Height = 9,
                CornerRadius = new CornerRadius(2.5),
                Margin = new Thickness(2.2, 0, 2.2, 0),
                Background = new SolidColorBrush(tc),
            });
        }
        var dockPill = new Border
        {
            Height = 16,
            Padding = new Thickness(5, 0, 5, 0),
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(_isDark ? Color.FromArgb(185, 34, 36, 44) : Color.FromArgb(225, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0)),
            VerticalAlignment = inverted ? VerticalAlignment.Top : VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, inverted ? 6 : 0, 0, inverted ? 0 : 6),
            Child = dockRow,
        };
        scene.Children.Add(dockPill);
        screen.Child = scene;

        var content = new StackPanel();
        content.Children.Add(screen);

        var titleRow = new DockPanel();
        if (selected)
        {
            var check = new TextBlock
            {
                Text = "\uE73E",
                FontFamily = FluentIconFont,
                FontSize = 12.5,
                Foreground = AccentBrush(),
                VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(check, Dock.Right);
            titleRow.Children.Add(check);
        }
        titleRow.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = UiFont,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
        });
        content.Children.Add(titleRow);

        content.Children.Add(new TextBlock
        {
            Text = desc,
            FontFamily = UiFont,
            FontSize = 12,
            Foreground = SecondaryBrush(),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0),
            LineHeight = 16.5,
        });

        return CreateSelectableCard(content, selected, onSelect, new Thickness(12));
    }

    private UIElement CreateThemePreviewCard(
        string themeKey,
        string title,
        string desc,
        bool selected,
        Action onSelect)
    {
        // Mini dual-tone wallpaper strip with the actual surface treatment overlaid
        var swatch = new Border
        {
            Height = 48,
            CornerRadius = new CornerRadius(5),
            Margin = new Thickness(0, 0, 0, 10),
            ClipToBounds = true,
            Background = new LinearGradientBrush(
                Color.FromRgb(49, 88, 146),
                Color.FromRgb(120, 74, 134),
                new System.Windows.Point(0, 0),
                new System.Windows.Point(1, 1)),
            BorderThickness = new Thickness(1),
            BorderBrush = SurfaceBorderBrush(),
        };

        var overlay = new Grid();
        var miniIcons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Color[] swatchDots =
        {
            Color.FromRgb(96, 165, 250),
            Color.FromRgb(52, 211, 153),
            Color.FromRgb(251, 191, 36),
            Color.FromRgb(248, 113, 113),
        };
        foreach (var dot in swatchDots)
        {
            miniIcons.Children.Add(new Border
            {
                Width = 9,
                Height = 9,
                CornerRadius = new CornerRadius(2.5),
                Margin = new Thickness(2.2, 0, 2.2, 0),
                Background = new SolidColorBrush(dot),
            });
        }

        Border miniPill = themeKey switch
        {
            "adaptive" => new Border
            {
                Height = 20,
                Padding = new Thickness(6, 0, 6, 0),
                CornerRadius = new CornerRadius(10),
                Background = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 7),
                Child = miniIcons,
            },
            "scrim" => new Border
            {
                Height = 20,
                Padding = new Thickness(7, 0, 7, 0),
                CornerRadius = new CornerRadius(10),
                Background = new LinearGradientBrush(
                    Color.FromArgb(118, 16, 20, 30),
                    Color.FromArgb(164, 10, 13, 22),
                    new System.Windows.Point(0, 0),
                    new System.Windows.Point(0, 1)),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 7),
                Child = miniIcons,
            },
            "dark" => new Border
            {
                Height = 20,
                Padding = new Thickness(7, 0, 7, 0),
                CornerRadius = new CornerRadius(10),
                Background = new LinearGradientBrush(
                    Color.FromArgb(222, 36, 38, 46),
                    Color.FromArgb(236, 20, 22, 28),
                    new System.Windows.Point(0, 0),
                    new System.Windows.Point(0, 1)),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 7),
                Child = miniIcons,
            },
            _ => new Border
            {
                Height = 20,
                Padding = new Thickness(7, 0, 7, 0),
                CornerRadius = new CornerRadius(10),
                Background = new LinearGradientBrush(
                    Color.FromArgb(228, 252, 253, 255),
                    Color.FromArgb(216, 235, 239, 248),
                    new System.Windows.Point(0, 0),
                    new System.Windows.Point(0, 1)),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(32, 15, 23, 42)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 7),
                Child = miniIcons,
            },
        };
        overlay.Children.Add(miniPill);
        swatch.Child = overlay;

        var content = new StackPanel();
        content.Children.Add(swatch);

        var titleDock = new DockPanel();
        if (selected)
        {
            var check = new TextBlock
            {
                Text = "\uE73E",
                FontFamily = FluentIconFont,
                FontSize = 12,
                Foreground = AccentBrush(),
                VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(check, Dock.Right);
            titleDock.Children.Add(check);
        }
        titleDock.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = UiFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
        });
        content.Children.Add(titleDock);

        content.Children.Add(new TextBlock
        {
            Text = desc,
            FontFamily = UiFont,
            FontSize = 11.5,
            Foreground = SecondaryBrush(),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0),
        });

        return CreateSelectableCard(content, selected, onSelect, new Thickness(11));
    }

    private UIElement CreateIconStylePreviewCard(
        string styleKey,
        string title,
        bool selected,
        Action onSelect)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 9),
        };

        Color[] glyphColors =
        {
            Color.FromRgb(56, 189, 248),
            Color.FromRgb(251, 146, 60),
            Color.FromRgb(52, 211, 153),
        };
        string[] glyphs = { "\uE8B7", "\uE774", "\uE713" };

        for (int i = 0; i < 3; i++)
        {
            bool useLightTile = styleKey == "light-tile";
            bool useDarkTile = styleKey == "dark-tile";

            var tile = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(7),
                Margin = new Thickness(3, 0, 3, 0),
                Background = useLightTile
                    ? new SolidColorBrush(Color.FromArgb(240, 244, 246, 250))
                    : useDarkTile
                        ? new SolidColorBrush(Color.FromArgb(240, 32, 34, 42))
                        : Brushes.Transparent,
                BorderThickness = new Thickness((useLightTile || useDarkTile) ? 1 : 0),
                BorderBrush = useLightTile
                    ? new SolidColorBrush(Color.FromArgb(30, 0, 0, 0))
                    : new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
                Child = new TextBlock
                {
                    Text = glyphs[i],
                    FontFamily = FluentIconFont,
                    FontSize = 14,
                    Foreground = new SolidColorBrush(glyphColors[i]),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            row.Children.Add(tile);
        }

        var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(row);

        var labelRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        if (selected)
        {
            labelRow.Children.Add(new TextBlock
            {
                Text = "\uE73E",
                FontFamily = FluentIconFont,
                FontSize = 11,
                Foreground = AccentBrush(),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0),
            });
        }
        labelRow.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = UiFont,
            FontSize = 12,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = PrimaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        content.Children.Add(labelRow);

        return CreateSelectableCard(content, selected, onSelect, new Thickness(10, 12, 10, 10));
    }

    private UIElement CreateSelectableCard(
        UIElement child,
        bool selected,
        Action onSelect,
        Thickness padding)
    {
        var idleBg = SurfaceBrush();
        var hoverBg = SurfaceHoverBrush();
        var borderBrush = selected ? AccentBrush() : SurfaceBorderBrush();

        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = padding,
            Background = idleBg,
            BorderThickness = new Thickness(selected ? 2 : 1),
            BorderBrush = borderBrush,
            Child = child,
        };

        var btn = new Button
        {
            Content = border,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Style = _cleanButtonStyle,
        };
        btn.MouseEnter += (_, _) => border.Background = hoverBg;
        btn.MouseLeave += (_, _) => border.Background = idleBg;
        btn.Click += (_, _) => onSelect();
        return btn;
    }

    private UIElement CreateMonitorArrangementControl(
        IReadOnlyList<MonitorInfo> monitors,
        string preferredToken,
        bool isAutoPrimary,
        Action<string> onSelectDevice)
    {
        var wrapper = new StackPanel();

        // Proportional display diagram
        var canvasHost = new Border
        {
            Height = 132,
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(16, 4, 16, 12),
            Background = new SolidColorBrush(_isDark ? Color.FromArgb(40, 0, 0, 0) : Color.FromArgb(12, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            BorderBrush = DividerBrush(),
            Padding = new Thickness(16, 14, 16, 14),
        };

        if (monitors.Count > 0)
        {
            double minX = monitors.Min(m => m.Bounds.Left);
            double minY = monitors.Min(m => m.Bounds.Top);
            double maxX = monitors.Max(m => m.Bounds.Right);
            double maxY = monitors.Max(m => m.Bounds.Bottom);
            double totalW = Math.Max(1, maxX - minX);
            double totalH = Math.Max(1, maxY - minY);

            double availW = 580;
            double availH = 98;
            double scale = Math.Min(availW / totalW, availH / totalH);

            double diagramW = totalW * scale;
            double diagramH = totalH * scale;

            var canvas = new Canvas
            {
                Width = diagramW,
                Height = diagramH,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            foreach (var mon in monitors)
            {
                bool active = isAutoPrimary
                    ? mon.IsPrimary
                    : string.Equals(preferredToken, mon.DeviceName, StringComparison.OrdinalIgnoreCase);

                double x = (mon.Bounds.Left - minX) * scale + 2;
                double y = (mon.Bounds.Top - minY) * scale + 2;
                double w = Math.Max(68, mon.Bounds.Width * scale - 4);
                double h = Math.Max(46, mon.Bounds.Height * scale - 4);

                var idleBg = active
                    ? AccentBrush()
                    : new SolidColorBrush(_isDark ? Color.FromRgb(54, 57, 66) : Color.FromRgb(220, 224, 232));
                var hoverBg = active
                    ? AccentHoverBrush()
                    : new SolidColorBrush(_isDark ? Color.FromRgb(68, 72, 84) : Color.FromRgb(204, 210, 220));
                var textFg = active
                    ? AccentInkBrush()
                    : PrimaryBrush();

                var inner = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                inner.Children.Add(new TextBlock
                {
                    Text = mon.Index.ToString(),
                    FontFamily = DisplayFont,
                    FontSize = Math.Min(22, Math.Max(14, h * 0.28)),
                    FontWeight = FontWeights.SemiBold,
                    Foreground = textFg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
                if (h >= 54 && w >= 100)
                {
                    inner.Children.Add(new TextBlock
                    {
                        Text = $"{mon.Bounds.Width}×{mon.Bounds.Height} · {mon.ScalePercent}%",
                        FontFamily = MonoFont,
                        FontSize = 9.5,
                        Foreground = textFg,
                        Opacity = 0.85,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 2, 0, 0),
                    });
                }

                var rectBorder = new Border
                {
                    Width = w,
                    Height = h,
                    CornerRadius = new CornerRadius(6),
                    Background = idleBg,
                    BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0)),
                    Child = inner,
                };

                string deviceToken = mon.DeviceName;
                string tooltip = string.IsNullOrWhiteSpace(mon.FriendlyName)
                    ? $"{Loc.T("settings.monitor.displayN", mon.Index)} — {mon.Bounds.Width}×{mon.Bounds.Height} · {mon.ScalePercent}%"
                    : $"{Loc.T("settings.monitor.displayN", mon.Index)} — {mon.FriendlyName} ({mon.Bounds.Width}×{mon.Bounds.Height} · {mon.ScalePercent}%)";

                var btn = new Button
                {
                    Content = rectBorder,
                    ToolTip = tooltip,
                    Style = _cleanButtonStyle,
                };
                btn.MouseEnter += (_, _) => rectBorder.Background = hoverBg;
                btn.MouseLeave += (_, _) => rectBorder.Background = idleBg;
                btn.Click += (_, _) => onSelectDevice(deviceToken);

                Canvas.SetLeft(btn, x);
                Canvas.SetTop(btn, y);
                canvas.Children.Add(btn);
            }

            canvasHost.Child = canvas;
        }

        // Top info row + Primary Auto segmented control + Windows Display Settings button
        var activeMon = isAutoPrimary
            ? (monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors.FirstOrDefault())
            : (monitors.FirstOrDefault(m => string.Equals(m.DeviceName, preferredToken, StringComparison.OrdinalIgnoreCase)) ?? monitors.FirstOrDefault());

        string activeSummary = activeMon != null
            ? (string.IsNullOrWhiteSpace(activeMon.FriendlyName)
                ? $"{Loc.T("settings.monitor.displayN", activeMon.Index)}  ·  {activeMon.Bounds.Width}×{activeMon.Bounds.Height} ({activeMon.ScalePercent}%)"
                : $"{Loc.T("settings.monitor.displayN", activeMon.Index)} — {activeMon.FriendlyName}  ·  {activeMon.Bounds.Width}×{activeMon.Bounds.Height} ({activeMon.ScalePercent}%)")
            : Loc.T("settings.monitor.primaryAuto");

        var controlsWrap = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        controlsWrap.Children.Add(CreateToggleControl(
            isAutoPrimary,
            nextAuto =>
            {
                if (nextAuto)
                {
                    onSelectDevice(MonitorService.PrimaryDeviceToken);
                }
                else
                {
                    var fallback = monitors.FirstOrDefault(m => !m.IsPrimary) ?? monitors.FirstOrDefault();
                    if (fallback != null) onSelectDevice(fallback.DeviceName);
                }
            },
            showStateLabel: false));

        var autoLabel = new TextBlock
        {
            Text = Loc.T("settings.monitor.primaryBadge"),
            FontFamily = UiFont,
            FontSize = 12,
            Foreground = SecondaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 12, 0),
        };
        controlsWrap.Children.Add(autoLabel);

        controlsWrap.Children.Add(CreateButton(
            Loc.T("settings.monitor.windowsDisplayBtn"),
            ButtonVariant.Secondary,
            () =>
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "ms-settings:display",
                        UseShellExecute = true,
                    });
                }
                catch { }
            }));

        wrapper.Children.Add(CreateSettingRow(
            "\uE7F4",
            Loc.T("settings.monitor.title"),
            activeSummary,
            controlsWrap));

        wrapper.Children.Add(canvasHost);

        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = SurfaceBrush(),
            BorderThickness = new Thickness(1),
            BorderBrush = SurfaceBorderBrush(),
            Child = wrapper,
        };
    }
}
