using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using SertachUI.Services;
using Button = System.Windows.Controls.Button;
using Clipboard = System.Windows.Clipboard;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Windows;

public partial class SettingsWindow
{
    private sealed record SearchEntry(
        SettingsTab Tab,
        string CategoryLabel,
        string Title,
        string Description,
        string Keywords,
        Func<UIElement> RowFactory);

    // ─────────────────────────────────────────────────────────────────────────
    // TAB 1: GENERAL & STARTUP
    // ─────────────────────────────────────────────────────────────────────────
    private void BuildGeneralPage()
    {
        AddPageHeader(
            Loc.T("settings.tab.general"),
            Loc.T("settings.general.subtitle"));

        // Language
        AddSectionHeading(Loc.T("settings.lang.title"), isFirst: true);
        PageContentHost.Children.Add(CreateSettingsGroup(
            rowsHaveIcons: true,
            BuildLanguageDropdownRow(),
            BuildLanguageActionsRow()));

        // Startup & Taskbar
        AddSectionHeading(Loc.T("settings.tab.general"));
        PageContentHost.Children.Add(CreateSettingsGroup(
            rowsHaveIcons: true,
            BuildAutostartRow(),
            BuildTaskbarGuardRow(),
            BuildAltTabRow(),
            BuildLauncherRow(),
            BuildLauncherHotkeyRow(),
            BuildStartMenuRow(),
            BuildPhoneCompanionRow(),
            BuildClipboardHistoryRow(),
            BuildClipboardWinVRow(),
            BuildClipboardHotkeyRow()));

        // Emergency Recovery
        AddSectionHeading(Loc.T("settings.recovery.section"));
        PageContentHost.Children.Add(CreateSettingsGroup(
            rowsHaveIcons: true,
            BuildRecoveryRow()));
    }

    private FrameworkElement BuildLanguageDropdownRow()
    {
        string currentSetting = _controller.PinnedStore.Settings.Language ?? "auto";
        bool isAuto = currentSetting.Equals("auto", StringComparison.OrdinalIgnoreCase);
        var packs = Loc.AvailableLanguages;
        var currentPack = packs.FirstOrDefault(p => string.Equals(p.Code, Loc.CurrentCode, StringComparison.OrdinalIgnoreCase));
        string selectedLabel = isAuto
            ? Loc.GetSystemAutoDisplayName()
            : (currentPack?.NativeName ?? Loc.CurrentCode);

        var options = new List<DropdownOption>(packs.Count + 1)
        {
            new("auto", Loc.GetSystemAutoDisplayName()),
        };

        foreach (var pack in packs)
        {
            string? sub = pack.IsCustom
                ? $"{pack.Code} · JSON"
                : (!string.Equals(pack.NativeName, pack.EnglishName, StringComparison.OrdinalIgnoreCase) ? pack.EnglishName : null);
            options.Add(new DropdownOption(pack.Code, pack.NativeName, sub));
        }

        var dropdown = CreateDropdownButton(
            selectedLabel,
            options,
            isAuto ? "auto" : currentSetting,
            selectedKey =>
            {
                _controller.SetLanguage(selectedKey);
                RefreshView();
            });

        return CreateSettingRow(
            "\uE774",
            Loc.T("settings.lang.title"),
            Loc.T("settings.lang.subtitle"),
            dropdown);
    }

    private FrameworkElement BuildLanguageActionsRow()
    {
        var actions = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        actions.Children.Add(CreateButton(
            Loc.T("settings.lang.openFolder"),
            ButtonVariant.Secondary,
            () =>
            {
                try { Directory.CreateDirectory(Loc.UserLocalesDirectory); } catch { }
                OpenPathSafe(Loc.UserLocalesDirectory);
            },
            margin: new Thickness(0, 0, 8, 6)));

        actions.Children.Add(CreateButton(
            Loc.T("settings.lang.reload"),
            ButtonVariant.Secondary,
            () =>
            {
                int count = _controller.ReloadLanguagePacks();
                RefreshView();
                ShowToast(Loc.T("settings.lang.reloadedToast", count));
            },
            margin: new Thickness(0, 0, 8, 6)));

        actions.Children.Add(CreateButton(
            Loc.T("settings.lang.windowsLangBtn"),
            ButtonVariant.Subtle,
            () =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = "ms-settings:regionlanguage", UseShellExecute = true });
                }
                catch { }
            },
            margin: new Thickness(0, 0, 0, 6)));

        return CreateSettingRow(
            "\uE8B7",
            Loc.T("settings.lang.moreActions"),
            Loc.T("settings.lang.moreActionsDesc"),
            belowContent: actions,
            allowVerticalCenter: false);
    }

    private FrameworkElement BuildAutostartRow()
    {
        bool autostartOn = AutostartService.IsEnabled();
        string? exePath = AutostartService.GetCurrentExecutablePath();
        string? tag = autostartOn && !string.IsNullOrWhiteSpace(exePath)
            ? System.IO.Path.GetFileName(exePath)
            : null;

        return CreateSettingRow(
            "\uE7E8",
            Loc.T("settings.autostart.title"),
            autostartOn ? Loc.T("settings.autostart.subOn") : Loc.T("settings.autostart.subOff"),
            CreateToggleControl(autostartOn, nextVal =>
            {
                bool ok = AutostartService.SetEnabled(nextVal);
                ShowToast(ok
                    ? (nextVal ? Loc.T("settings.autostart.toastOn") : Loc.T("settings.autostart.toastOff"))
                    : Loc.T("settings.autostart.toastErr"));
            }),
            subtleTag: tag);
    }

    private FrameworkElement BuildTaskbarGuardRow()
    {
        bool taskbarHidden = _controller.TaskbarGuard.IsTaskbarHidden;
        return CreateSettingRow(
            "\uE75B",
            Loc.T("settings.taskbar.title"),
            Loc.T("settings.taskbar.subtitle"),
            CreateToggleControl(taskbarHidden, nextVal =>
            {
                _controller.SetWindowsTaskbarHidden(nextVal);
            }));
    }

    private FrameworkElement BuildAltTabRow()
    {
        bool altTabEnabled = _controller.PinnedStore.Settings.AltTabEnabled;
        return CreateSettingRow(
            "\uE8A9",
            Loc.T("settings.altTab.title"),
            Loc.T("settings.altTab.subtitle"),
            CreateToggleControl(altTabEnabled, nextVal =>
            {
                _controller.SetAltTabEnabled(nextVal);
            }));
    }

    private FrameworkElement BuildLauncherRow()
    {
        bool launcherEnabled = _controller.PinnedStore.Settings.LauncherEnabled;
        return CreateSettingRow(
            "\uE721",
            Loc.T("settings.launcher.title"),
            Loc.T("settings.launcher.subtitle"),
            CreateToggleControl(launcherEnabled, nextVal =>
            {
                _controller.SetLauncherEnabled(nextVal);
            }));
    }

    private FrameworkElement BuildStartMenuRow()
    {
        bool startEnabled = _controller.PinnedStore.Settings.CustomStartMenuEnabled;
        return CreateSettingRow(
            "\uE782",
            Loc.T("settings.startMenu.title"),
            Loc.T("settings.startMenu.subtitle"),
            CreateToggleControl(startEnabled, nextVal =>
            {
                _controller.SetCustomStartMenuEnabled(nextVal);
            }));
    }

    private FrameworkElement BuildPhoneCompanionRow()
    {
        bool showPhone = _controller.PinnedStore.Settings.ShowPhoneCompanion;
        return CreateSettingRow(
            "\uE8EA",
            Loc.T("settings.phoneCompanion.title"),
            Loc.T("settings.phoneCompanion.subtitle"),
            CreateToggleControl(showPhone, nextVal =>
            {
                _controller.SetShowPhoneCompanion(nextVal);
            }));
    }

    private FrameworkElement BuildClipboardHistoryRow()
    {
        bool enabled = _controller.PinnedStore.Settings.ClipboardHistoryEnabled;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var clearBtn = CreateButton(Loc.T("clipboard.clearUnpinned"), ButtonVariant.Secondary, () =>
        {
            _controller.ClipboardStash.ClearUnpinned();
        });
        clearBtn.Margin = new Thickness(0, 0, 10, 0);
        actions.Children.Add(clearBtn);
        actions.Children.Add(CreateToggleControl(enabled, nextVal =>
        {
            _controller.SetClipboardHistoryEnabled(nextVal);
        }));

        return CreateSettingRow(
            "\uE77F",
            Loc.T("settings.clipboard.historyTitle"),
            Loc.T("settings.clipboard.historySubtitle"),
            actions);
    }

    private FrameworkElement BuildClipboardWinVRow()
    {
        bool enabled = _controller.PinnedStore.Settings.ClipboardWinVEnabled;
        return CreateSettingRow(
            "\uE8C8",
            Loc.T("settings.clipboard.winVTitle"),
            Loc.T("settings.clipboard.winVSubtitle"),
            CreateToggleControl(enabled, nextVal =>
            {
                _controller.SetClipboardWinVEnabled(nextVal);
            }));
    }

    private FrameworkElement BuildLauncherHotkeyRow()
    {
        string current = _controller.PinnedStore.Settings.LauncherHotkey ?? "Alt+Space";
        var options = new List<DropdownOption>
        {
            new("Alt+Space", "Alt + Space"),
            new("Ctrl+Space", "Ctrl + Space"),
            new("Ctrl+Shift+Space", "Ctrl + Shift + Space"),
            new("Alt+Shift+Space", "Alt + Shift + Space"),
        };
        string label = options.FirstOrDefault(o => string.Equals(o.Key, current, StringComparison.OrdinalIgnoreCase))?.Label ?? "Alt + Space";
        var dropdown = CreateDropdownButton(label, options, current, key =>
        {
            _controller.SetLauncherHotkey(key);
            RefreshView();
        });
        return CreateSettingRow(
            "\uE765",
            Loc.T("settings.launcher.hotkeyTitle"),
            Loc.T("settings.launcher.hotkeyDesc"),
            dropdown);
    }

    private FrameworkElement BuildClipboardHotkeyRow()
    {
        string current = _controller.PinnedStore.Settings.ClipboardHotkey ?? "Win+V";
        var options = new List<DropdownOption>
        {
            new("Win+V", "Win + V"),
            new("Ctrl+Shift+V", "Ctrl + Shift + V"),
            new("Alt+V", "Alt + V"),
        };
        string label = options.FirstOrDefault(o => string.Equals(o.Key, current, StringComparison.OrdinalIgnoreCase))?.Label ?? "Win + V";
        var dropdown = CreateDropdownButton(label, options, current, key =>
        {
            _controller.SetClipboardHotkey(key);
            RefreshView();
        });
        return CreateSettingRow(
            "\uE765",
            Loc.T("settings.clipboard.hotkeyTitle"),
            Loc.T("settings.clipboard.hotkeyDesc"),
            dropdown);
    }

    private FrameworkElement BuildRecoveryRow()
    {
        var kbdPill = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(9, 4, 9, 4),
            Background = new SolidColorBrush(_isDark ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            BorderBrush = SurfaceBorderBrush(),
            Child = new TextBlock
            {
                Text = "Ctrl + Alt + Shift + R",
                FontFamily = MonoFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = PrimaryBrush(),
            },
        };

        var actions = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        actions.Children.Add(CreateButton(
            Loc.T("settings.recovery.restoreBtn"),
            ButtonVariant.Secondary,
            () =>
            {
                _controller.RestoreWindowsShellElements();
                ShowToast(Loc.T("settings.recovery.restoreToast"));
            },
            margin: new Thickness(0, 0, 8, 4)));

        actions.Children.Add(CreateButton(
            Loc.T("settings.recovery.exitBtn"),
            ButtonVariant.Danger,
            () =>
            {
                Close();
                _controller.RequestShutdown();
            },
            margin: new Thickness(0, 0, 0, 4)));

        return CreateSettingRow(
            "\uE7BA",
            Loc.T("settings.recovery.title"),
            Loc.T("settings.recovery.subtitle"),
            kbdPill,
            belowContent: actions,
            allowVerticalCenter: false);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // TAB 2: APPEARANCE & LAYOUT
    // ─────────────────────────────────────────────────────────────────────────
    private void BuildAppearancePage()
    {
        AddPageHeader(
            Loc.T("settings.tab.appearance"),
            Loc.T("settings.appearance.subtitle"));

        var settings = _controller.PinnedStore.Settings;

        // Target Monitor Arrangement
        AddSectionHeading(Loc.T("settings.monitor.section"), isFirst: true);
        string pref = settings.TargetMonitorDevice ?? MonitorService.PrimaryDeviceToken;
        bool isAutoPrimary = string.Equals(pref, MonitorService.PrimaryDeviceToken, StringComparison.OrdinalIgnoreCase);
        PageContentHost.Children.Add(CreateMonitorArrangementControl(
            _controller.Monitors.Monitors,
            pref,
            isAutoPrimary,
            selectedDevice =>
            {
                _controller.SetTargetMonitor(selectedDevice);
                RefreshView();
            }));
        PageContentHost.Children.Add(new Border { Height = 8 });
        PageContentHost.Children.Add(CreateSettingsGroup(
            rowsHaveIcons: true,
            BuildPopupsFollowCursorRow(),
            BuildHideSecondaryTaskbarsRow()));

        // Layout Mode (Standard vs Inverted wireframes)
        AddSectionHeading(Loc.T("settings.layout.section"));
        var layoutGrid = new Grid();
        layoutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layoutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        layoutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var standardCard = CreateLayoutPreviewCard(
            inverted: false,
            Loc.T("settings.layout.standardTitle"),
            Loc.T("settings.layout.standardDesc"),
            selected: !settings.InvertedLayout,
            () =>
            {
                _controller.SetInvertedLayout(false);
                RefreshView();
            });
        Grid.SetColumn(standardCard, 0);
        layoutGrid.Children.Add(standardCard);

        var invertedCard = CreateLayoutPreviewCard(
            inverted: true,
            Loc.T("settings.layout.invertedTitle"),
            Loc.T("settings.layout.invertedDesc"),
            selected: settings.InvertedLayout,
            () =>
            {
                _controller.SetInvertedLayout(true);
                RefreshView();
            });
        Grid.SetColumn(invertedCard, 2);
        layoutGrid.Children.Add(invertedCard);
        PageContentHost.Children.Add(layoutGrid);

        // Surface & Theme Mode (2x2 material swatches)
        AddSectionHeading(Loc.T("settings.theme.section"));
        string currentTheme = settings.Theme ?? "adaptive";
        var themeGrid = new Grid();
        themeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        themeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        themeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        themeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        themeGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
        themeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        (string Key, string Title, string Desc, int Row, int Col)[] themes =
        {
            ("adaptive", Loc.T("menu.themeAdaptive"), Loc.T("settings.theme.adaptiveDesc"), 0, 0),
            ("scrim", Loc.T("menu.themeScrim"), Loc.T("settings.theme.scrimDesc"), 0, 2),
            ("dark", Loc.T("menu.themeDark"), Loc.T("settings.theme.darkDesc"), 2, 0),
            ("light", Loc.T("menu.themeLight"), Loc.T("settings.theme.lightDesc"), 2, 2),
        };
        foreach (var t in themes)
        {
            string keyCopy = t.Key;
            var card = CreateThemePreviewCard(
                t.Key,
                t.Title,
                t.Desc,
                string.Equals(currentTheme, t.Key, StringComparison.OrdinalIgnoreCase),
                () =>
                {
                    _controller.SetThemeMode(keyCopy);
                    RefreshView();
                });
            Grid.SetRow(card, t.Row);
            Grid.SetColumn(card, t.Col);
            themeGrid.Children.Add(card);
        }
        PageContentHost.Children.Add(themeGrid);

        // Dock Icon Style + Magnification
        AddSectionHeading(Loc.T("settings.icons.section"));
        string currentIconStyle = settings.IconStyle ?? "original";
        var iconGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        iconGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        iconGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        iconGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        iconGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        iconGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        (string Key, string Title, int Col)[] iconStyles =
        {
            ("original", Loc.T("menu.iconOriginal"), 0),
            ("light-tile", Loc.T("menu.iconLightTile"), 2),
            ("dark-tile", Loc.T("menu.iconDarkTile"), 4),
        };
        foreach (var s in iconStyles)
        {
            string keyCopy = s.Key;
            var card = CreateIconStylePreviewCard(
                s.Key,
                s.Title,
                string.Equals(currentIconStyle, s.Key, StringComparison.OrdinalIgnoreCase),
                () =>
                {
                    _controller.SetIconStyle(keyCopy);
                    RefreshView();
                });
            Grid.SetColumn(card, s.Col);
            iconGrid.Children.Add(card);
        }
        PageContentHost.Children.Add(iconGrid);

        PageContentHost.Children.Add(CreateSettingsGroup(
            rowsHaveIcons: true,
            BuildMagnificationRow(),
            BuildWallpaperTintRow(),
            BuildAccentPresetsRow(),
            BuildGlassOpacityRow()));
    }

    private FrameworkElement BuildMagnificationRow()
    {
        return CreateSettingRow(
            "\uE8A3",
            Loc.T("settings.magnification.title"),
            Loc.T("settings.magnification.subtitle"),
            CreateToggleControl(_controller.PinnedStore.Settings.DockMagnification, nextVal =>
            {
                _controller.SetDockMagnification(nextVal);
            }));
    }

    private FrameworkElement BuildPopupsFollowCursorRow()
    {
        return CreateSettingRow(
            "\uE7F4",
            Loc.T("settings.monitor.followCursorTitle"),
            Loc.T("settings.monitor.followCursorDesc"),
            CreateToggleControl(_controller.PinnedStore.Settings.PopupsFollowCursorMonitor, nextVal =>
            {
                _controller.SetPopupsFollowCursorMonitor(nextVal);
            }));
    }

    private FrameworkElement BuildHideSecondaryTaskbarsRow()
    {
        return CreateSettingRow(
            "\uE7F8",
            Loc.T("settings.monitor.hideSecondaryTitle"),
            Loc.T("settings.monitor.hideSecondaryDesc"),
            CreateToggleControl(_controller.PinnedStore.Settings.HideSecondaryTaskbars, nextVal =>
            {
                _controller.SetHideSecondaryTaskbars(nextVal);
            }));
    }

    private FrameworkElement BuildAccentPresetsRow()
    {
        string currentHex = (_controller.PinnedStore.Settings.CustomAccentHex ?? string.Empty).Trim();
        var presets = new (string Hex, string Label)[]
        {
            (string.Empty, Loc.T("settings.accent.auto")),
            ("#38BDF8", "Sky"),
            ("#3B82F6", "Cobalt"),
            ("#8B5CF6", "Violet"),
            ("#EC4899", "Rose"),
            ("#F97316", "Amber"),
            ("#10B981", "Emerald"),
            ("#14B8A6", "Teal"),
        };

        var wrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var (hex, label) in presets)
        {
            string hexCopy = hex;
            bool selected = string.Equals(currentHex, hex, StringComparison.OrdinalIgnoreCase);
            var ring = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Margin = new Thickness(4, 0, 0, 0),
                Padding = new Thickness(2),
                BorderThickness = new Thickness(selected ? 1.8 : 1),
                BorderBrush = selected
                    ? PrimaryBrush()
                    : new SolidColorBrush(_isDark ? Color.FromArgb(42, 255, 255, 255) : Color.FromArgb(38, 0, 0, 0)),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = label,
            };

            if (string.IsNullOrEmpty(hex))
            {
                ring.Child = new Border
                {
                    CornerRadius = new CornerRadius(9),
                    Background = new LinearGradientBrush(
                        Color.FromRgb(56, 189, 248),
                        Color.FromRgb(139, 92, 246),
                        new System.Windows.Point(0, 0),
                        new System.Windows.Point(1, 1)),
                    Child = new TextBlock
                    {
                        Text = "A",
                        FontFamily = UiFont,
                        FontSize = 9.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = System.Windows.Media.Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                };
            }
            else
            {
                var col = (Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
                ring.Child = new Border
                {
                    CornerRadius = new CornerRadius(9),
                    Background = new SolidColorBrush(col),
                };
            }

            ring.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                _controller.SetCustomAccentHex(hexCopy);
                RefreshView();
            };
            wrap.Children.Add(ring);
        }

        return CreateSettingRow(
            "\uE790",
            Loc.T("settings.accent.title"),
            Loc.T("settings.accent.desc"),
            wrap);
    }

    private FrameworkElement BuildGlassOpacityRow()
    {
        int initial = Math.Clamp(_controller.PinnedStore.Settings.GlassOpacity, 70, 100);
        var host = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var valueLabel = new TextBlock
        {
            Text = $"{initial}%",
            FontFamily = MonoFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
            Width = 38,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        var slider = new Slider
        {
            Minimum = 70,
            Maximum = 100,
            Value = initial,
            TickFrequency = 5,
            IsSnapToTickEnabled = true,
            Width = 128,
            VerticalAlignment = VerticalAlignment.Center,
        };
        slider.ValueChanged += (_, e) =>
        {
            int val = (int)Math.Round(e.NewValue);
            valueLabel.Text = $"{val}%";
            _controller.SetGlassOpacity(val, save: false);
        };
        slider.LostMouseCapture += (_, _) => _controller.SetGlassOpacity((int)Math.Round(slider.Value), save: true);
        slider.KeyUp += (_, _) => _controller.SetGlassOpacity((int)Math.Round(slider.Value), save: true);

        host.Children.Add(valueLabel);
        host.Children.Add(slider);
        return CreateSettingRow(
            "\uE706",
            Loc.T("settings.glassOpacity.title"),
            Loc.T("settings.glassOpacity.desc"),
            host);
    }

    private FrameworkElement BuildWallpaperTintRow()
    {
        return CreateSettingRow(
            "\uE790",
            Loc.T("settings.wallpaperTint.title"),
            Loc.T("settings.wallpaperTint.desc"),
            CreateToggleControl(_controller.PinnedStore.Settings.WallpaperTintEnabled, nextVal =>
            {
                _controller.SetWallpaperTintEnabled(nextVal);
            }));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // TAB 3: DOCK & DESKTOP
    // ─────────────────────────────────────────────────────────────────────────
    private void BuildDockDesktopPage()
    {
        AddPageHeader(
            Loc.T("settings.tab.dockDesktop"),
            Loc.T("settings.dockDesktop.subtitle"));

        var settings = _controller.PinnedStore.Settings;
        string currentDockMode = settings.DockMode ?? "intellihide";

        // Dock Behavior radio group
        AddSectionHeading(Loc.T("settings.dockMode.section"), isFirst: true);
        PageContentHost.Children.Add(CreateSettingsGroup(
            rowsHaveIcons: true,
            CreateRadioRow(
                "\uE740",
                Loc.T("settings.dockMode.intelliTitle"),
                Loc.T("settings.dockMode.intelliDesc"),
                string.Equals(currentDockMode, "intellihide", StringComparison.OrdinalIgnoreCase),
                () =>
                {
                    _controller.SetDockMode("intellihide");
                    RefreshView();
                }),
            CreateRadioRow(
                "\uED1A",
                Loc.T("settings.dockMode.autoTitle"),
                Loc.T("settings.dockMode.autoDesc"),
                string.Equals(currentDockMode, "autohide", StringComparison.OrdinalIgnoreCase),
                () =>
                {
                    _controller.SetDockMode("autohide");
                    RefreshView();
                }),
            CreateRadioRow(
                "\uE718",
                Loc.T("settings.dockMode.alwaysTitle"),
                Loc.T("settings.dockMode.alwaysDesc"),
                string.Equals(currentDockMode, "always", StringComparison.OrdinalIgnoreCase),
                () =>
                {
                    _controller.SetDockMode("always");
                    RefreshView();
                })));

        // Bar & Dock Size
        AddSectionHeading(Loc.T("settings.size.section"));
        PageContentHost.Children.Add(CreateSettingsGroup(
            rowsHaveIcons: true,
            BuildTopBarSizeRow(),
            BuildDockSizeRow()));

        // Desktop Surface toggles
        AddSectionHeading(Loc.T("settings.desktop.section"));
        PageContentHost.Children.Add(CreateSettingsGroup(
            rowsHaveIcons: true,
            BuildDesktopIconsRow(),
            BuildDesktopWidgetsRow()));

        // Desktop Widgets (only when enabled)
        if (settings.ShowDesktopWidgets)
        {
            AddSectionHeading(Loc.T("settings.widgets.section"));
            PageContentHost.Children.Add(CreateSettingsGroup(
                rowsHaveIcons: true,
                BuildWidgetLibraryRow(),
                BuildWidgetTempUnitRow(),
                BuildWidgetPhotosRow(),
                BuildWidgetResetRow()));
        }

        // Icon Arrangement
        AddSectionHeading(Loc.T("settings.desktop.layoutTitle"));
        PageContentHost.Children.Add(CreateSettingsGroup(
            rowsHaveIcons: true,
            BuildDesktopArrangementRow()));
    }

    private FrameworkElement BuildTopBarSizeRow()
    {
        string current = AppBarManager.NormalizeSizePreset(_controller.PinnedStore.Settings.TopBarSize);
        return CreateSettingRow(
            "\uE75B",
            Loc.T("settings.size.topBarTitle"),
            Loc.T("settings.size.topBarDesc"),
            CreateSegmentedControl(
                new[]
                {
                    ("small", Loc.T("settings.size.small")),
                    ("medium", Loc.T("settings.size.medium")),
                    ("large", Loc.T("settings.size.large")),
                },
                current,
                next =>
                {
                    _controller.SetTopBarSize(next);
                    RefreshView();
                }));
    }

    private FrameworkElement BuildDockSizeRow()
    {
        string current = AppBarManager.NormalizeSizePreset(_controller.PinnedStore.Settings.DockSize);
        return CreateSettingRow(
            "\uE74C",
            Loc.T("settings.size.dockTitle"),
            Loc.T("settings.size.dockDesc"),
            CreateSegmentedControl(
                new[]
                {
                    ("small", Loc.T("settings.size.small")),
                    ("medium", Loc.T("settings.size.medium")),
                    ("large", Loc.T("settings.size.large")),
                },
                current,
                next =>
                {
                    _controller.SetDockSize(next);
                    RefreshView();
                }));
    }

    private FrameworkElement BuildDesktopIconsRow()
    {
        return CreateSettingRow(
            "\uE8B7",
            Loc.T("settings.desktop.iconsTitle"),
            Loc.T("settings.desktop.iconsDesc"),
            CreateToggleControl(_controller.PinnedStore.Settings.ShowDesktopIcons, nextVal =>
            {
                _controller.SetShowDesktopIcons(nextVal);
            }));
    }

    private FrameworkElement BuildDesktopWidgetsRow()
    {
        return CreateSettingRow(
            "\uE787",
            Loc.T("settings.desktop.widgetsTitle"),
            Loc.T("settings.desktop.widgetsDesc"),
            CreateToggleControl(_controller.PinnedStore.Settings.ShowDesktopWidgets, nextVal =>
            {
                _controller.SetShowDesktopWidgets(nextVal);
                RefreshView();
            }));
    }

    private FrameworkElement BuildWidgetLibraryRow()
    {
        int activeCount = _controller.PinnedStore.Settings.ActiveWidgets?.Count ?? 5;
        return CreateSettingRow(
            "\uE74C",
            Loc.T("settings.widgets.libraryTitle", activeCount, SertachUI.Widgets.WidgetLayoutEngine.AllCatalog.Count),
            Loc.T("settings.widgets.libraryDesc"),
            CreateButton(
                Loc.T("settings.widgets.openLibraryBtn"),
                ButtonVariant.Primary,
                () =>
                {
                    _controller.OpenWidgetGallery();
                    Close();
                }));
    }

    private FrameworkElement BuildWidgetTempUnitRow()
    {
        bool isFahrenheit = string.Equals(_controller.PinnedStore.Settings.WeatherUnit, "f", StringComparison.OrdinalIgnoreCase);
        return CreateSettingRow(
            "\uE9CA",
            Loc.T("settings.widgets.tempUnitTitle"),
            Loc.T("settings.widgets.tempUnitDesc"),
            CreateSegmentedControl(
                new[] { ("c", "°C"), ("f", "°F") },
                isFahrenheit ? "f" : "c",
                next =>
                {
                    _controller.UpdateWidgetSettings(s => s.WeatherUnit = next);
                    RefreshView();
                }));
    }

    private FrameworkElement BuildWidgetPhotosRow()
    {
        int photoCount = _controller.PinnedStore.Settings.WidgetPhotoPaths?.Count ?? 0;
        string? tag = photoCount > 0 ? Loc.T("settings.widgets.photosSelected", photoCount) : null;

        var actions = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        actions.Children.Add(CreateButton(
            Loc.T("settings.widgets.pickPhotosBtn"),
            ButtonVariant.Secondary,
            () => _controller.PickWidgetPhotos(),
            margin: new Thickness(0, 0, 8, 4)));

        actions.Children.Add(CreateButton(
            Loc.T("settings.widgets.pickFolderBtn"),
            ButtonVariant.Secondary,
            () => _controller.PickWidgetPhotoFolder(),
            margin: new Thickness(0, 0, 8, 4)));

        if (photoCount > 0)
        {
            actions.Children.Add(CreateButton(
                Loc.T("settings.widgets.clearPhotosBtn"),
                ButtonVariant.Subtle,
                () =>
                {
                    _controller.ClearWidgetPhotos();
                    RefreshView();
                },
                margin: new Thickness(0, 0, 0, 4)));
        }

        return CreateSettingRow(
            "\uEB9F",
            Loc.T("settings.widgets.photosTitle"),
            Loc.T("settings.widgets.photosDesc"),
            subtleTag: tag,
            belowContent: actions,
            allowVerticalCenter: false);
    }

    private FrameworkElement BuildWidgetResetRow()
    {
        return CreateSettingRow(
            "\uE72C",
            Loc.T("settings.widgets.resetPosBtn"),
            null,
            CreateButton(
                Loc.T("settings.desktop.resetBtn"),
                ButtonVariant.Secondary,
                () =>
                {
                    _controller.ResetWidgetPositions();
                    ShowToast(Loc.T("settings.widgets.resetToast"));
                }));
    }

    private FrameworkElement BuildDesktopArrangementRow()
    {
        var actions = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        actions.Children.Add(CreateButton(
            Loc.T("settings.desktop.resetBtn"),
            ButtonVariant.Secondary,
            () =>
            {
                _controller.DesktopItems.ResetLayout();
                ShowToast(Loc.T("settings.desktop.resetToast"));
            },
            margin: new Thickness(0, 0, 8, 4)));

        actions.Children.Add(CreateButton(
            Loc.T("settings.desktop.sortNameBtn"),
            ButtonVariant.Secondary,
            () =>
            {
                _controller.DesktopItems.SortDesktop("name");
                ShowToast(Loc.T("settings.desktop.sortNameToast"));
            },
            margin: new Thickness(0, 0, 8, 4)));

        actions.Children.Add(CreateButton(
            Loc.T("settings.desktop.sortKindBtn"),
            ButtonVariant.Secondary,
            () =>
            {
                _controller.DesktopItems.SortDesktop("kind");
                ShowToast(Loc.T("settings.desktop.sortKindToast"));
            },
            margin: new Thickness(0, 0, 8, 4)));

        actions.Children.Add(CreateButton(
            Loc.T("settings.desktop.sortDateBtn"),
            ButtonVariant.Secondary,
            () =>
            {
                _controller.DesktopItems.SortDesktop("date");
                ShowToast(Loc.T("settings.desktop.sortDateToast"));
            },
            margin: new Thickness(0, 0, 0, 4)));

        return CreateSettingRow(
            "\uE8CB",
            Loc.T("settings.desktop.layoutTitle"),
            Loc.T("settings.desktop.layoutDesc"),
            belowContent: actions,
            allowVerticalCenter: false);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // TAB 4: DYNAMIC ISLAND
    // ─────────────────────────────────────────────────────────────────────────
    private void BuildDynamicIslandPage()
    {
        AddPageHeader(
            Loc.T("settings.tab.dynamicIsland"),
            Loc.T("settings.dynamicIsland.subtitle"));

        var settings = _controller.PinnedStore.Settings;
        bool masterOn = settings.IslandHudEnabled;

        // System HUD Group
        AddSectionHeading(Loc.T("settings.hud.section"), isFirst: true);
        PageContentHost.Children.Add(CreateSettingsGroup(
            rowsHaveIcons: true,
            BuildIslandMasterRow(),
            BuildIslandSubRow("\uE767", Loc.T("settings.hud.volBrightTitle"), Loc.T("settings.hud.volBrightDesc"),
                settings.IslandHudVolumeBrightness, masterOn, v => _controller.UpdateIslandHudSettings(s => s.IslandHudVolumeBrightness = v)),
            BuildIslandSubRow("\uE83F", Loc.T("settings.hud.powerDevicesTitle"), Loc.T("settings.hud.powerDevicesDesc"),
                settings.IslandHudPowerDevices, masterOn, v => _controller.UpdateIslandHudSettings(s => s.IslandHudPowerDevices = v)),
            BuildIslandSubRow("\uE77F", Loc.T("settings.hud.clipboardTitle"), Loc.T("settings.hud.clipboardDesc"),
                settings.IslandHudClipboard, masterOn, v => _controller.UpdateIslandHudSettings(s => s.IslandHudClipboard = v)),
            BuildIslandSubRow("\uE765", Loc.T("settings.hud.capsTitle"), Loc.T("settings.hud.capsDesc"),
                settings.IslandHudCapsLock, masterOn, v => _controller.UpdateIslandHudSettings(s => s.IslandHudCapsLock = v))));

        // Live Activities Group
        AddSectionHeading(Loc.T("settings.live.section"));
        PageContentHost.Children.Add(CreateSettingsGroup(
            rowsHaveIcons: true,
            BuildIslandDownloadsRow(),
            BuildIslandTimerRow(),
            BuildIslandOtpRow(),
            BuildIslandScreenshotsRow()));
    }

    private FrameworkElement BuildIslandMasterRow()
    {
        return CreateSettingRow(
            "\uE95E",
            Loc.T("settings.hud.masterTitle"),
            Loc.T("settings.hud.masterDesc"),
            CreateToggleControl(_controller.PinnedStore.Settings.IslandHudEnabled, nextVal =>
            {
                _controller.UpdateIslandHudSettings(s => s.IslandHudEnabled = nextVal);
                RefreshView();
            }));
    }

    private FrameworkElement BuildIslandSubRow(
        string glyph,
        string title,
        string desc,
        bool value,
        bool enabled,
        Action<bool> onChanged)
    {
        return CreateSettingRow(glyph, title, desc, CreateToggleControl(value, onChanged), isEnabled: enabled);
    }

    private FrameworkElement BuildIslandDownloadsRow()
    {
        return CreateSettingRow(
            "\uE896",
            Loc.T("settings.live.downloadsTitle"),
            Loc.T("settings.live.downloadsDesc"),
            CreateToggleControl(_controller.PinnedStore.Settings.IslandLiveDownloads, nextVal =>
            {
                _controller.UpdateIslandHudSettings(s => s.IslandLiveDownloads = nextVal);
            }));
    }

    private FrameworkElement BuildIslandTimerRow()
    {
        return CreateSettingRow(
            "\uE916",
            Loc.T("settings.live.timerTitle"),
            Loc.T("settings.live.timerDesc"),
            CreateToggleControl(_controller.PinnedStore.Settings.IslandLiveTimer, nextVal =>
            {
                _controller.UpdateIslandHudSettings(s => s.IslandLiveTimer = nextVal);
            }));
    }

    private FrameworkElement BuildIslandScreenshotsRow()
    {
        return CreateSettingRow(
            "\uE722",
            Loc.T("settings.live.screenshotsTitle"),
            Loc.T("settings.live.screenshotsDesc"),
            CreateToggleControl(_controller.PinnedStore.Settings.IslandLiveScreenshots, nextVal =>
            {
                _controller.UpdateIslandHudSettings(s => s.IslandLiveScreenshots = nextVal);
            }));
    }

    private FrameworkElement BuildIslandOtpRow()
    {
        var shortcuts = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        shortcuts.Children.Add(CreateButton(
            Loc.T("otp.setupGmail"),
            ButtonVariant.Secondary,
            () => OpenShellTargetSafe("https://mail.google.com/mail/u/0/#settings/general"),
            margin: new Thickness(0, 0, 8, 4)));
        shortcuts.Children.Add(CreateButton(
            Loc.T("otp.setupWinNotif"),
            ButtonVariant.Secondary,
            () => OpenShellTargetSafe("ms-settings:notifications"),
            margin: new Thickness(0, 0, 8, 4)));
        shortcuts.Children.Add(CreateButton(
            Loc.T("otp.setupPhoneLink"),
            ButtonVariant.Secondary,
            () =>
            {
                if (!OpenShellTargetSafe("ms-phone:"))
                {
                    OpenShellTargetSafe("ms-settings:mobile-devices");
                }
            },
            margin: new Thickness(0, 0, 0, 4)));

        return CreateSettingRow(
            "\uE8D7",
            Loc.T("settings.live.otpTitle"),
            Loc.T("settings.live.otpDesc"),
            CreateToggleControl(_controller.PinnedStore.Settings.IslandLiveOtp, nextVal =>
            {
                _controller.UpdateIslandHudSettings(s => s.IslandLiveOtp = nextVal);
            }),
            belowContent: shortcuts,
            allowVerticalCenter: false);
    }

    private FrameworkElement BuildAutoUpdateRow()
    {
        return CreateSettingRow(
            "\uE895",
            Loc.T("settings.updates.autoTitle"),
            Loc.T("settings.updates.autoDesc"),
            CreateToggleControl(_controller.PinnedStore.Settings.AutoCheckUpdates, nextVal =>
            {
                _controller.SetAutoCheckUpdates(nextVal);
            }));
    }

    private FrameworkElement BuildUpdateStatusRow()
    {
        var updater = _controller.Updater;
        bool busy = updater.State is AppUpdateState.Checking or AppUpdateState.Downloading or AppUpdateState.Verifying or AppUpdateState.Applying;

        string statusDesc = updater.State switch
        {
            AppUpdateState.Checking => Loc.T("settings.updates.checking"),
            AppUpdateState.UpToDate => Loc.T("settings.updates.upToDate", AppUpdateService.CurrentVersion.ToString(3)),
            AppUpdateState.UpdateAvailable when updater.AvailableUpdate != null =>
                Loc.T("settings.updates.availableTitle", updater.AvailableUpdate.Version.ToString(3)),
            AppUpdateState.Downloading => Loc.T("settings.updates.downloading", updater.DownloadPercent),
            AppUpdateState.Verifying => Loc.T("settings.updates.verifying"),
            AppUpdateState.Applying => Loc.T("settings.updates.restarting"),
            AppUpdateState.Error => Loc.T(updater.ErrorMessageKey ?? "settings.updates.failed"),
            _ => AppUpdateService.CurrentVersionText,
        };

        var checkBtn = CreateButton(
            Loc.T("settings.updates.checkBtn"),
            ButtonVariant.Secondary,
            () => _ = updater.CheckForUpdatesAsync(manual: true));
        checkBtn.IsEnabled = !busy;
        checkBtn.Opacity = busy ? 0.55 : 1.0;

        StackPanel? below = null;
        var available = updater.AvailableUpdate;
        if (available != null && updater.State is AppUpdateState.UpdateAvailable or AppUpdateState.Error)
        {
            below = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            if (!string.IsNullOrWhiteSpace(available.ReleaseNotes))
            {
                string trimmedNotes = available.ReleaseNotes.Length > 1200
                    ? available.ReleaseNotes[..1200] + "…"
                    : available.ReleaseNotes;
                below.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 0, 0, 8),
                    Background = new SolidColorBrush(_isDark ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0)),
                    BorderThickness = new Thickness(1),
                    BorderBrush = SurfaceBorderBrush(),
                    Child = new ScrollViewer
                    {
                        MaxHeight = 120,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        Content = new TextBlock
                        {
                            Text = $"{Loc.T("settings.updates.releaseNotes")}\n\n{trimmedNotes}",
                            FontFamily = UiFont,
                            FontSize = 11.5,
                            TextWrapping = TextWrapping.Wrap,
                            Foreground = SecondaryBrush(),
                        },
                    },
                });
            }

            var actions = new WrapPanel();
            if (!string.IsNullOrWhiteSpace(available.DownloadUrl))
            {
                actions.Children.Add(CreateButton(
                    Loc.T("settings.updates.downloadInstallBtn"),
                    ButtonVariant.Primary,
                    () => _ = _controller.DownloadAndApplyUpdateAsync(),
                    margin: new Thickness(0, 0, 8, 0)));
            }
            if (!string.IsNullOrWhiteSpace(available.HtmlUrl))
            {
                actions.Children.Add(CreateButton(
                    "GitHub",
                    ButtonVariant.Secondary,
                    () => OpenShellTargetSafe(available.HtmlUrl)));
            }
            below.Children.Add(actions);
        }

        return CreateSettingRow(
            "\uE777",
            available != null
                ? Loc.T("settings.updates.availableTitle", available.Version.ToString(3))
                : Loc.T("settings.updates.section"),
            statusDesc,
            checkBtn,
            belowContent: below,
            allowVerticalCenter: below == null);
    }

    private static bool OpenShellTargetSafe(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = uri, UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // TAB 5: ABOUT & DIAGNOSTICS
    // ─────────────────────────────────────────────────────────────────────────
    private void BuildAboutPage()
    {
        AddPageHeader(
            Loc.T("settings.tab.about"),
            Loc.T("settings.about.subtitle"));

        // Refined App Identity Header
        var identityDock = new DockPanel { LastChildFill = true };

        var maintenanceActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };
        maintenanceActions.Children.Add(CreateButton(
            Loc.T("settings.about.restartBtn"),
            ButtonVariant.Primary,
            () =>
            {
                Close();
                _controller.RestartApplication();
            },
            margin: new Thickness(0, 0, 8, 0)));
        maintenanceActions.Children.Add(CreateButton(
            Loc.T("settings.about.exitBtn"),
            ButtonVariant.Danger,
            () =>
            {
                Close();
                _controller.RequestShutdown();
            }));
        DockPanel.SetDock(maintenanceActions, Dock.Right);
        identityDock.Children.Add(maintenanceActions);

        var leftIdentity = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (TitleIcon.Source != null)
        {
            var iconImg = new System.Windows.Controls.Image
            {
                Source = TitleIcon.Source,
                Width = 44,
                Height = 44,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 14, 0),
            };
            RenderOptions.SetBitmapScalingMode(iconImg, BitmapScalingMode.HighQuality);
            leftIdentity.Children.Add(iconImg);
        }

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = "Sertach UI",
            FontFamily = DisplayFont,
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = Loc.T("settings.about.heroSub", AppUpdateService.CurrentVersionText, RuntimeInformation.FrameworkDescription),
            FontFamily = UiFont,
            FontSize = 12,
            Foreground = SecondaryBrush(),
            Margin = new Thickness(0, 2, 0, 0),
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = $"{Loc.T("settings.about.architecture")}: {RuntimeInformation.OSArchitecture}",
            FontFamily = UiFont,
            FontSize = 11.5,
            Foreground = TertiaryBrush(),
            Margin = new Thickness(0, 1, 0, 0),
        });
        leftIdentity.Children.Add(titleStack);
        identityDock.Children.Add(leftIdentity);

        PageContentHost.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 16, 18, 16),
            Background = SurfaceBrush(),
            BorderThickness = new Thickness(1),
            BorderBrush = SurfaceBorderBrush(),
            Child = identityDock,
        });

        // In-app GitHub Releases updater (automatically hidden inside MSIX/Microsoft Store packages)
        if (!AppUpdateService.IsRunningAsPackagedMsix)
        {
            AddSectionHeading(Loc.T("settings.updates.section"));
            PageContentHost.Children.Add(CreateSettingsGroup(
                rowsHaveIcons: true,
                BuildAutoUpdateRow(),
                BuildUpdateStatusRow()));
        }

        // Quiet single-row tabular telemetry strip (no 4 separate AI metric cards)
        AddSectionHeading(Loc.T("settings.about.liveSection"));
        var stripGrid = new Grid();
        for (int i = 0; i < 4; i++)
        {
            if (i > 0) stripGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
            stripGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        void AddTelemetryCell(int visualIndex, string label, out TextBlock valueBlock)
        {
            int col = visualIndex * 2;
            if (visualIndex > 0)
            {
                var sep = new Border
                {
                    Width = 1,
                    Margin = new Thickness(0, 12, 0, 12),
                    Background = DividerBrush(),
                };
                Grid.SetColumn(sep, col - 1);
                stripGrid.Children.Add(sep);
            }

            valueBlock = new TextBlock
            {
                Text = "—",
                FontFamily = MonoFont,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = PrimaryBrush(),
            };
            var cell = new StackPanel
            {
                Margin = new Thickness(16, 12, 12, 12),
                VerticalAlignment = VerticalAlignment.Center,
            };
            cell.Children.Add(valueBlock);
            cell.Children.Add(new TextBlock
            {
                Text = label,
                FontFamily = UiFont,
                FontSize = 11.5,
                Foreground = SecondaryBrush(),
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(cell, col);
            stripGrid.Children.Add(cell);
        }

        AddTelemetryCell(0, Loc.T("settings.about.metricRam"), out _ramMetricText);
        AddTelemetryCell(1, Loc.T("settings.about.metricDock"), out _dockMetricText);
        AddTelemetryCell(2, Loc.T("settings.about.metricDesktop"), out _desktopMetricText);
        AddTelemetryCell(3, Loc.T("settings.about.metricUptime"), out _uptimeMetricText);

        PageContentHost.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = SurfaceBrush(),
            BorderThickness = new Thickness(1),
            BorderBrush = SurfaceBorderBrush(),
            Child = stripGrid,
        });

        // Files & Diagnostics group with one-click Copy + Open icon buttons
        AddSectionHeading(Loc.T("settings.about.filesSection"));
        PageContentHost.Children.Add(CreateSettingsGroup(
            rowsHaveIcons: true,
            BuildDiagnosticPathRow("\uE8B7", Loc.T("settings.about.configDir"), _controller.PinnedStore.DataDirectory),
            BuildDiagnosticPathRow("\uE774", Loc.T("settings.about.localesDir"), Loc.UserLocalesDirectory),
            BuildDiagnosticPathRow("\uE9F9", Loc.T("settings.about.logFile"), ShellLogger.LogFilePath),
            CreateSettingRow(
                "\uE894",
                Loc.T("settings.about.onboardingTitle"),
                Loc.T("settings.about.onboardingDesc"),
                CreateButton(
                    Loc.T("settings.about.onboardingBtn"),
                    ButtonVariant.Secondary,
                    () => _controller.OpenOnboardingWindow()))));
    }

    private FrameworkElement BuildDiagnosticPathRow(string glyph, string label, string path)
    {
        var btns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        btns.Children.Add(CreateIconButton("\uE8C8", Loc.T("settings.about.copyPath"), () =>
        {
            try
            {
                Clipboard.SetText(path);
                ShowToast(Loc.T("common.copied"));
            }
            catch { }
        }, margin: new Thickness(0, 0, 4, 0)));

        btns.Children.Add(CreateIconButton("\uE8A7", Loc.T("settings.about.openPath"), () =>
        {
            OpenPathSafe(path);
        }));

        var row = CreateSettingRow(glyph, label, path, btns);
        row.ToolTip = path;
        return row;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // LIVE INTERACTIVE SEARCH RESULTS
    // ─────────────────────────────────────────────────────────────────────────
    private void BuildSearchResultsPage(string query)
    {
        var settings = _controller.PinnedStore.Settings;
        var entries = new List<SearchEntry>
        {
            new(SettingsTab.General, Loc.T("settings.tab.general"), Loc.T("settings.lang.title"), Loc.T("settings.lang.subtitle"), "language dil locale json", BuildLanguageDropdownRow),
            new(SettingsTab.General, Loc.T("settings.tab.general"), Loc.T("settings.lang.moreActions"), Loc.T("settings.lang.moreActionsDesc"), "language folder reload windows", BuildLanguageActionsRow),
            new(SettingsTab.General, Loc.T("settings.tab.general"), Loc.T("settings.autostart.title"), Loc.T("settings.autostart.subOn"), "autostart startup boot windows başlat", BuildAutostartRow),
            new(SettingsTab.General, Loc.T("settings.tab.general"), Loc.T("settings.taskbar.title"), Loc.T("settings.taskbar.subtitle"), "taskbar görev çubuğu hide", BuildTaskbarGuardRow),
            new(SettingsTab.General, Loc.T("settings.tab.general"), Loc.T("settings.altTab.title"), Loc.T("settings.altTab.subtitle"), "alt tab switcher window pencere değiştirici", BuildAltTabRow),
            new(SettingsTab.General, Loc.T("settings.tab.general"), Loc.T("settings.launcher.title"), Loc.T("settings.launcher.subtitle"), "spotlight raycast search launcher arama alt space başlat", BuildLauncherRow),
            new(SettingsTab.General, Loc.T("settings.tab.general"), Loc.T("settings.launcher.hotkeyTitle"), Loc.T("settings.launcher.hotkeyDesc"), "launcher hotkey shortcut kısayol alt ctrl space", BuildLauncherHotkeyRow),
            new(SettingsTab.General, Loc.T("settings.tab.general"), Loc.T("settings.startMenu.title"), Loc.T("settings.startMenu.subtitle"), "start menu başlat menüsü windows win key", BuildStartMenuRow),
            new(SettingsTab.General, Loc.T("settings.tab.general"), Loc.T("settings.phoneCompanion.title"), Loc.T("settings.phoneCompanion.subtitle"), "phone link telefon bağlantısı android iphone companion", BuildPhoneCompanionRow),
            new(SettingsTab.General, Loc.T("settings.tab.general"), Loc.T("settings.clipboard.historyTitle"), Loc.T("settings.clipboard.historySubtitle"), "clipboard pano geçmiş history copy paste", BuildClipboardHistoryRow),
            new(SettingsTab.General, Loc.T("settings.tab.general"), Loc.T("settings.clipboard.winVTitle"), Loc.T("settings.clipboard.winVSubtitle"), "clipboard win+v win v pano shortcut", BuildClipboardWinVRow),
            new(SettingsTab.General, Loc.T("settings.tab.general"), Loc.T("settings.clipboard.hotkeyTitle"), Loc.T("settings.clipboard.hotkeyDesc"), "clipboard hotkey shortcut kısayol win+v ctrl+shift+v alt+v", BuildClipboardHotkeyRow),
            new(SettingsTab.General, Loc.T("settings.tab.general"), Loc.T("settings.recovery.title"), Loc.T("settings.recovery.subtitle"), "recovery exit restore kurtarma ctrl alt shift r", BuildRecoveryRow),

            new(SettingsTab.Appearance, Loc.T("settings.tab.appearance"), Loc.T("settings.monitor.title"), Loc.T("settings.monitor.subtitle"), "monitor display screen ekran dpi", () =>
            {
                string pref = settings.TargetMonitorDevice ?? MonitorService.PrimaryDeviceToken;
                bool isAuto = string.Equals(pref, MonitorService.PrimaryDeviceToken, StringComparison.OrdinalIgnoreCase);
                return CreateSettingRow("\uE7F4", Loc.T("settings.monitor.title"), Loc.T("settings.monitor.subtitle"),
                    CreateButton(Loc.T("common.open"), ButtonVariant.Secondary, () => SelectTab((int)SettingsTab.Appearance)));
            }),
            new(SettingsTab.Appearance, Loc.T("settings.tab.appearance"), Loc.T("settings.layout.section"), Loc.T("settings.layout.standardDesc"), "layout standard inverted ters yerleşim", () =>
                CreateSettingRow("\uE8A9", Loc.T("settings.layout.section"),
                    settings.InvertedLayout ? Loc.T("settings.layout.invertedTitle") : Loc.T("settings.layout.standardTitle"),
                    CreateSegmentedControl(
                        new[] { ("std", Loc.T("settings.layout.standardTitle")), ("inv", Loc.T("settings.layout.invertedTitle")) },
                        settings.InvertedLayout ? "inv" : "std",
                        v => { _controller.SetInvertedLayout(v == "inv"); RefreshView(); }))),
            new(SettingsTab.Appearance, Loc.T("settings.tab.appearance"), Loc.T("settings.theme.section"), Loc.T("settings.theme.adaptiveDesc"), "theme dark light adaptive scrim cam koyu açık", () =>
                CreateSettingRow("\uE790", Loc.T("settings.theme.section"), Loc.T("settings.appearance.subtitle"),
                    CreateButton(Loc.T("common.open"), ButtonVariant.Secondary, () => SelectTab((int)SettingsTab.Appearance)))),
            new(SettingsTab.Appearance, Loc.T("settings.tab.appearance"), Loc.T("settings.icons.section"), Loc.T("settings.appearance.subtitle"), "icon style tile ikon stil", () =>
                CreateSettingRow("\uE71D", Loc.T("settings.icons.section"), Loc.T("settings.appearance.subtitle"),
                    CreateButton(Loc.T("common.open"), ButtonVariant.Secondary, () => SelectTab((int)SettingsTab.Appearance)))),
            new(SettingsTab.Appearance, Loc.T("settings.tab.appearance"), Loc.T("settings.magnification.title"), Loc.T("settings.magnification.subtitle"), "magnification zoom büyütme dock", BuildMagnificationRow),
            new(SettingsTab.Appearance, Loc.T("settings.tab.appearance"), Loc.T("settings.wallpaperTint.title"), Loc.T("settings.wallpaperTint.desc"), "wallpaper palette tint color accent duvar kağıdı renk uyum", BuildWallpaperTintRow),
            new(SettingsTab.Appearance, Loc.T("settings.tab.appearance"), Loc.T("settings.accent.title"), Loc.T("settings.accent.desc"), "accent color preset vurgu renk sky cobalt violet rose amber emerald teal", BuildAccentPresetsRow),
            new(SettingsTab.Appearance, Loc.T("settings.tab.appearance"), Loc.T("settings.glassOpacity.title"), Loc.T("settings.glassOpacity.desc"), "glass opacity transparency cam saydamlık opaklık", BuildGlassOpacityRow),
            new(SettingsTab.Appearance, Loc.T("settings.tab.appearance"), Loc.T("settings.monitor.followCursorTitle"), Loc.T("settings.monitor.followCursorDesc"), "monitor cursor follow multi display ekran imleç takip", BuildPopupsFollowCursorRow),
            new(SettingsTab.Appearance, Loc.T("settings.tab.appearance"), Loc.T("settings.monitor.hideSecondaryTitle"), Loc.T("settings.monitor.hideSecondaryDesc"), "multi monitor secondary taskbar ikinci ekran görev çubuğu", BuildHideSecondaryTaskbarsRow),

            new(SettingsTab.DockDesktop, Loc.T("settings.tab.dockDesktop"), Loc.T("settings.dockMode.section"), Loc.T("settings.dockMode.intelliDesc"), "dock intellihide autohide always gizle", () =>
                CreateSettingRow("\uE740", Loc.T("settings.dockMode.section"), Loc.T("settings.dockDesktop.subtitle"),
                    CreateButton(Loc.T("common.open"), ButtonVariant.Secondary, () => SelectTab((int)SettingsTab.DockDesktop)))),
            new(SettingsTab.DockDesktop, Loc.T("settings.tab.dockDesktop"), Loc.T("settings.size.topBarTitle"), Loc.T("settings.size.topBarDesc"), "size boyut küçük orta büyük small medium large topbar status bar durum çubuğu", BuildTopBarSizeRow),
            new(SettingsTab.DockDesktop, Loc.T("settings.tab.dockDesktop"), Loc.T("settings.size.dockTitle"), Loc.T("settings.size.dockDesc"), "size boyut küçük orta büyük small medium large dock icon ikon", BuildDockSizeRow),
            new(SettingsTab.DockDesktop, Loc.T("settings.tab.dockDesktop"), Loc.T("settings.desktop.iconsTitle"), Loc.T("settings.desktop.iconsDesc"), "desktop icons masaüstü ikon", BuildDesktopIconsRow),
            new(SettingsTab.DockDesktop, Loc.T("settings.tab.dockDesktop"), Loc.T("settings.desktop.widgetsTitle"), Loc.T("settings.desktop.widgetsDesc"), "widgets masaüstü", BuildDesktopWidgetsRow),
            new(SettingsTab.DockDesktop, Loc.T("settings.tab.dockDesktop"), Loc.T("settings.widgets.openLibraryBtn"), Loc.T("settings.widgets.libraryDesc"), "widget gallery library kütüphane", BuildWidgetLibraryRow),
            new(SettingsTab.DockDesktop, Loc.T("settings.tab.dockDesktop"), Loc.T("settings.widgets.tempUnitTitle"), Loc.T("settings.widgets.tempUnitDesc"), "weather temperature celsius fahrenheit hava sıcaklık", BuildWidgetTempUnitRow),
            new(SettingsTab.DockDesktop, Loc.T("settings.tab.dockDesktop"), Loc.T("settings.widgets.photosTitle"), Loc.T("settings.widgets.photosDesc"), "photo frame folder fotoğraf çerçeve", BuildWidgetPhotosRow),
            new(SettingsTab.DockDesktop, Loc.T("settings.tab.dockDesktop"), Loc.T("settings.widgets.resetPosBtn"), Loc.T("settings.widgets.resetToast"), "widget reset konum sıfırla", BuildWidgetResetRow),
            new(SettingsTab.DockDesktop, Loc.T("settings.tab.dockDesktop"), Loc.T("settings.desktop.layoutTitle"), Loc.T("settings.desktop.layoutDesc"), "sort arrange name type date sırala düzen", BuildDesktopArrangementRow),

            new(SettingsTab.DynamicIsland, Loc.T("settings.tab.dynamicIsland"), Loc.T("settings.hud.masterTitle"), Loc.T("settings.hud.masterDesc"), "dynamic island hud dinamik ada", BuildIslandMasterRow),
            new(SettingsTab.DynamicIsland, Loc.T("settings.tab.dynamicIsland"), Loc.T("settings.hud.volBrightTitle"), Loc.T("settings.hud.volBrightDesc"), "volume brightness ses parlaklık", () =>
                BuildIslandSubRow("\uE767", Loc.T("settings.hud.volBrightTitle"), Loc.T("settings.hud.volBrightDesc"),
                    settings.IslandHudVolumeBrightness, settings.IslandHudEnabled, v => _controller.UpdateIslandHudSettings(s => s.IslandHudVolumeBrightness = v))),
            new(SettingsTab.DynamicIsland, Loc.T("settings.tab.dynamicIsland"), Loc.T("settings.hud.powerDevicesTitle"), Loc.T("settings.hud.powerDevicesDesc"), "battery audio usb wifi network pil cihaz ağ", () =>
                BuildIslandSubRow("\uE83F", Loc.T("settings.hud.powerDevicesTitle"), Loc.T("settings.hud.powerDevicesDesc"),
                    settings.IslandHudPowerDevices, settings.IslandHudEnabled, v => _controller.UpdateIslandHudSettings(s => s.IslandHudPowerDevices = v))),
            new(SettingsTab.DynamicIsland, Loc.T("settings.tab.dynamicIsland"), Loc.T("settings.hud.clipboardTitle"), Loc.T("settings.hud.clipboardDesc"), "clipboard screenshot pano ekran", () =>
                BuildIslandSubRow("\uE77F", Loc.T("settings.hud.clipboardTitle"), Loc.T("settings.hud.clipboardDesc"),
                    settings.IslandHudClipboard, settings.IslandHudEnabled, v => _controller.UpdateIslandHudSettings(s => s.IslandHudClipboard = v))),
            new(SettingsTab.DynamicIsland, Loc.T("settings.tab.dynamicIsland"), Loc.T("settings.hud.capsTitle"), Loc.T("settings.hud.capsDesc"), "caps lock", () =>
                BuildIslandSubRow("\uE765", Loc.T("settings.hud.capsTitle"), Loc.T("settings.hud.capsDesc"),
                    settings.IslandHudCapsLock, settings.IslandHudEnabled, v => _controller.UpdateIslandHudSettings(s => s.IslandHudCapsLock = v))),
            new(SettingsTab.DynamicIsland, Loc.T("settings.tab.dynamicIsland"), Loc.T("settings.live.downloadsTitle"), Loc.T("settings.live.downloadsDesc"), "download indirme live", BuildIslandDownloadsRow),
            new(SettingsTab.DynamicIsland, Loc.T("settings.tab.dynamicIsland"), Loc.T("settings.live.timerTitle"), Loc.T("settings.live.timerDesc"), "timer pomodoro zamanlayıcı sayaç", BuildIslandTimerRow),
            new(SettingsTab.DynamicIsland, Loc.T("settings.tab.dynamicIsland"), Loc.T("settings.live.otpTitle"), Loc.T("settings.live.otpDesc"), "otp 2fa login code doğrulama giriş kod", BuildIslandOtpRow),
            new(SettingsTab.DynamicIsland, Loc.T("settings.tab.dynamicIsland"), Loc.T("settings.live.screenshotsTitle"), Loc.T("settings.live.screenshotsDesc"), "screenshot snip markup annotate ekran görüntüsü çizim", BuildIslandScreenshotsRow),

            new(SettingsTab.About, Loc.T("settings.tab.about"), Loc.T("settings.about.configDir"), _controller.PinnedStore.DataDirectory, "config settings folder ayar klasör", () =>
                BuildDiagnosticPathRow("\uE8B7", Loc.T("settings.about.configDir"), _controller.PinnedStore.DataDirectory)),
            new(SettingsTab.About, Loc.T("settings.tab.about"), Loc.T("settings.about.localesDir"), Loc.UserLocalesDirectory, "locale language folder dil klasör", () =>
                BuildDiagnosticPathRow("\uE774", Loc.T("settings.about.localesDir"), Loc.UserLocalesDirectory)),
            new(SettingsTab.About, Loc.T("settings.tab.about"), Loc.T("settings.about.logFile"), ShellLogger.LogFilePath, "log file günlük diagnostics", () =>
                BuildDiagnosticPathRow("\uE9F9", Loc.T("settings.about.logFile"), ShellLogger.LogFilePath)),
        };
        if (!AppUpdateService.IsRunningAsPackagedMsix)
        {
            entries.Add(new(SettingsTab.About, Loc.T("settings.tab.about"), Loc.T("settings.updates.autoTitle"), Loc.T("settings.updates.autoDesc"), "update release github version güncelleme sürüm", BuildAutoUpdateRow));
        }

        var compare = Loc.Culture.CompareInfo;
        var matches = entries
            .Where(e =>
                compare.IndexOf(e.Title, query, CompareOptions.IgnoreCase) >= 0
                || compare.IndexOf(e.Description, query, CompareOptions.IgnoreCase) >= 0
                || compare.IndexOf(e.CategoryLabel, query, CompareOptions.IgnoreCase) >= 0
                || compare.IndexOf(e.Keywords, query, CompareOptions.IgnoreCase) >= 0)
            .ToList();

        AddPageHeader(
            Loc.T("settings.search.resultsTitle"),
            Loc.T("settings.search.resultsCount", matches.Count, query));

        if (matches.Count == 0)
        {
            var empty = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 48, 0, 0),
            };
            empty.Children.Add(new TextBlock
            {
                Text = "\uE721",
                FontFamily = FluentIconFont,
                FontSize = 28,
                Foreground = TertiaryBrush(),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 12),
            });
            empty.Children.Add(new TextBlock
            {
                Text = Loc.T("settings.search.emptyTitle"),
                FontFamily = UiFont,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = PrimaryBrush(),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            empty.Children.Add(new TextBlock
            {
                Text = Loc.T("settings.search.emptyDesc"),
                FontFamily = UiFont,
                FontSize = 12.5,
                Foreground = SecondaryBrush(),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 16),
            });
            empty.Children.Add(CreateButton(
                Loc.T("settings.search.clear"),
                ButtonVariant.Secondary,
                () => ClearSearchInternal(rebuild: true)));
            PageContentHost.Children.Add(empty);
            return;
        }

        bool firstGroup = true;
        foreach (var group in matches.GroupBy(m => m.Tab))
        {
            var first = group.First();
            var headingBtn = new Button
            {
                Style = _cleanButtonStyle,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(2, firstGroup ? 2 : 20, 0, 8),
                Content = new TextBlock
                {
                    Text = first.CategoryLabel,
                    FontFamily = UiFont,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = AccentBrush(),
                },
            };
            SettingsTab targetTab = first.Tab;
            headingBtn.Click += (_, _) => SelectTab((int)targetTab);
            PageContentHost.Children.Add(headingBtn);
            firstGroup = false;

            PageContentHost.Children.Add(CreateSettingsGroup(
                rowsHaveIcons: true,
                group.Select(m => m.RowFactory()).ToArray()));
        }
    }
}
