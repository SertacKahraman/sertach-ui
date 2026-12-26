using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SertachUI.Native;
using SertachUI.Services;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;

namespace SertachUI.Windows;

/// <summary>
/// Native frameless glass Clipboard History window triggered by Win+V (Faz 2).
/// Lazy-initialized on first use; frees decoded preview bitmaps on hide and triggers idle trim.
/// </summary>
public partial class ClipboardWindow : Window
{
    private enum ClipFilter { All, Pinned, Images }

    private sealed record RowVisual(Border Card, StackPanel ActionsHost, ClipboardEntry Entry);

    private readonly ShellController _controller;
    private readonly List<RowVisual> _rows = new();
    private readonly List<ClipboardEntry> _filtered = new();

    private IntPtr _hwnd;
    private IntPtr _previousForegroundHwnd;
    private ClipFilter _activeFilter = ClipFilter.All;
    private int _selectedIndex;
    private bool _isOpen;
    private bool _isClosing;
    private bool _isDraggingOut;
    private bool _isDark = true;
    private Color _accentColor = Color.FromRgb(96, 205, 255);
    private DateTime _closedByDeactivateUtc = DateTime.MinValue;
    private int _animSeq;
    private bool _hasRenderedOnce;
    private Point _dragStartPoint;
    private ClipboardEntry? _dragCandidate;

    private static readonly System.Windows.Media.FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly System.Windows.Media.FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");
    private static readonly System.Windows.Media.FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    internal ClipboardWindow(ShellController controller)
    {
        _controller = controller;
        InitializeComponent();

        _controller.ClipboardStash.HistoryChanged += OnHistoryChanged;

        ClearBtnBox.MouseEnter += (_, _) => ClearBtnBox.Background = HoverStrongBrush();
        ClearBtnBox.MouseLeave += (_, _) => ClearBtnBox.Background = Brushes.Transparent;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = Win32Native.GetWindowLongPtr(_hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
            Win32Native.SetWindowLongPtr(_hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(ex | Win32Native.WS_EX_TOOLWINDOW));
        };

        Deactivated += (_, _) =>
        {
            if (_isOpen && !_isClosing && !_isDraggingOut)
            {
                _closedByDeactivateUtc = DateTime.UtcNow;
                CloseAnimated();
            }
        };

        Closed += (_, _) =>
        {
            _controller.ClipboardStash.HistoryChanged -= OnHistoryChanged;
            SpringMotion.CancelByOwner(this);
            ItemsPanel.Children.Clear();
            _rows.Clear();
        };
    }

    private void OnHistoryChanged()
    {
        if (!_isOpen || _isClosing) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isOpen && !_isClosing) RebuildList();
        }, DispatcherPriority.Background);
    }

    public void Toggle(bool fromBarClick = false, double? anchorScreenX = null)
    {
        if (_isOpen && !_isClosing)
        {
            CloseAnimated();
            return;
        }
        if (fromBarClick && (DateTime.UtcNow - _closedByDeactivateUtc).TotalMilliseconds < 280)
        {
            return;
        }
        OpenPanel(anchorScreenX);
    }

    public void ForceHideImmediate()
    {
        _animSeq++;
        _isOpen = false;
        _isClosing = false;
        _isDraggingOut = false;
        SpringMotion.CancelByOwner(this);
        ReleaseVisualResources();
        if (IsVisible) Hide();
    }

    private void OpenPanel(double? anchorScreenX)
    {
        int openSeq = ++_animSeq;
        _isClosing = false;
        _isOpen = true;
        _isDraggingOut = false;
        SpringMotion.CancelByOwner(this);

        // Capture external window before activating our panel so Enter pastes right back where user was typing
        IntPtr fg = Win32Native.GetForegroundWindow();
        if (fg != IntPtr.Zero)
        {
            Win32Native.GetWindowThreadProcessId(fg, out uint fgPid);
            if (fgPid != (uint)Environment.ProcessId)
            {
                _previousForegroundHwnd = fg;
            }
            else
            {
                _previousForegroundHwnd = _controller.WindowTracker.LastExternalForegroundWindow;
            }
        }
        else
        {
            _previousForegroundHwnd = _controller.WindowTracker.LastExternalForegroundWindow;
        }

        ApplyTheme();
        SearchBox.Text = string.Empty;
        SearchPlaceholder.Visibility = Visibility.Visible;
        _selectedIndex = 0;
        BuildFilterPills();
        BuildFooterHints();
        RebuildList();

        var mon = _controller.Monitors.ResolvePopupMonitor(_controller.PinnedStore.Settings.PopupsFollowCursorMonitor);
        double sx = mon.DpiScaleX > 0 ? mon.DpiScaleX : 1.0;
        double sy = mon.DpiScaleY > 0 ? mon.DpiScaleY : 1.0;
        bool inverted = _controller.PinnedStore.Settings.InvertedLayout;

        double targetX;
        double targetY;
        if (anchorScreenX.HasValue)
        {
            targetX = anchorScreenX.Value - Width * 0.5;
            targetY = inverted
                ? mon.DipBottom - Height - 36
                : mon.DipTop + 36;
        }
        else if (Win32Native.GetCursorPos(out var pt))
        {
            targetX = pt.X / sx - Width * 0.5;
            targetY = pt.Y / sy - 42;
        }
        else
        {
            targetX = mon.DipLeft + (mon.DipWidth - Width) * 0.5;
            targetY = mon.DipTop + (mon.DipHeight - Height) * 0.42;
        }

        double padTop = inverted ? 46 : 8;
        double padBot = inverted ? 10 : 62;
        double maxX = Math.Max(mon.DipLeft + 8, mon.DipRight - Width - 8);
        double maxY = Math.Max(mon.DipTop + padTop, mon.DipBottom - Height - padBot);

        Left = Math.Round(Math.Clamp(targetX, mon.DipLeft + 8, maxX) * sx) / sx;
        Top = Math.Round(Math.Clamp(targetY, mon.DipTop + padTop, maxY) * sy) / sy;

        double slideFrom = anchorScreenX.HasValue ? (inverted ? 12.0 : -12.0) : 12.0;
        ClipFrame.Opacity = 0.0;
        CardScale.ScaleX = 0.93;
        CardScale.ScaleY = 0.93;
        CardSlide.Y = slideFrom;

        if (!IsVisible) Show();
        Activate();
        SearchBox.Focus();

        void StartEntranceSprings()
        {
            SpringMotion.Animate(this, "clip.op", ClipFrame.Opacity, 1.0, SpringPreset.SmoothFadeIn, v =>
            {
                ClipFrame.Opacity = Math.Clamp(v, 0.0, 1.0);
            });
            SpringMotion.Animate(this, "clip.scale", CardScale.ScaleX, 1.0, SpringPreset.SmoothPanelOpen with { Precision = 0.002 }, v =>
            {
                CardScale.ScaleX = v;
                CardScale.ScaleY = v;
            });
            SpringMotion.Animate(this, "clip.y", CardSlide.Y, 0.0, SpringPreset.SmoothPanelOpen with { Precision = 0.08 }, v =>
            {
                CardSlide.Y = v;
            });
        }

        if (!_hasRenderedOnce)
        {
            UpdateLayout();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!_isOpen || _isClosing || openSeq != _animSeq) return;
                _hasRenderedOnce = true;
                StartEntranceSprings();
            }));
        }
        else
        {
            StartEntranceSprings();
        }
    }

    private void CloseAnimated(Action? afterClose = null)
    {
        if (!_isOpen || _isClosing) return;
        _isClosing = true;
        _isOpen = false;
        int seq = ++_animSeq;

        SpringMotion.Animate(this, "clip.scale", CardScale.ScaleX, 0.94, SpringPreset.SmoothPanelRetreat with { Precision = 0.002 }, v =>
        {
            CardScale.ScaleX = v;
            CardScale.ScaleY = v;
        });
        SpringMotion.Animate(this, "clip.y", CardSlide.Y, 10.0, SpringPreset.SmoothPanelRetreat, v => CardSlide.Y = v);
        SpringMotion.Animate(this, "clip.op", ClipFrame.Opacity, 0.0, SpringPreset.SmoothFadeOut, v =>
        {
            ClipFrame.Opacity = Math.Clamp(v, 0.0, 1.0);
        }, () =>
        {
            if (seq != _animSeq) return;
            _isClosing = false;
            Hide();
            ReleaseVisualResources();
            _controller.ScheduleIdleMemoryTrim(2000);
            afterClose?.Invoke();
        });
    }

    private readonly Dictionary<string, BitmapSource> _thumbCache = new(StringComparer.OrdinalIgnoreCase);

    private void ReleaseVisualResources()
    {
        ItemsPanel.Children.Clear();
        _rows.Clear();
        _filtered.Clear();
        _thumbCache.Clear();
        _dragCandidate = null;
    }

    public void RefreshTheme()
    {
        ApplyTheme();
        if (_isOpen && !_isClosing) RebuildList();
    }

    private void ApplyTheme()
    {
        _isDark = _controller.ResolveEffectiveDarkTheme();

        _accentColor = _controller.TryGetWallpaperAccent(_isDark, out var wpAcc)
            ? wpAcc
            : ReadWindowsAccentColor(_isDark);

        // Exact StartMenuWindow & LauncherWindow vertical gradient theme (tinted by wallpaper palette when enabled)
        if (_controller.TryGetWallpaperShellGradient(_isDark, out var wpGrad))
        {
            GlassSurface.Background = wpGrad;
        }
        else
        {
            var shellGrad = new LinearGradientBrush(
                _isDark
                    ? new GradientStopCollection
                    {
                        new(Color.FromArgb(0xFC, 0x18, 0x19, 0x1D), 0.00),
                        new(Color.FromArgb(0xFA, 0x1F, 0x20, 0x24), 0.55),
                        new(Color.FromArgb(0xF6, 0x29, 0x2A, 0x30), 1.00),
                    }
                    : new GradientStopCollection
                    {
                        new(Color.FromArgb(0xFC, 0xF4, 0xF5, 0xF8), 0.00),
                        new(Color.FromArgb(0xFA, 0xEC, 0xEE, 0xF2), 0.55),
                        new(Color.FromArgb(0xF7, 0xE3, 0xE6, 0xEC), 1.00),
                    },
                new Point(0, 0),
                new Point(0, 1));
            shellGrad.Freeze();
            GlassSurface.Background = shellGrad;
        }
        GlassSurface.BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x22, 0x00, 0x00, 0x00));

        TitleText.Text = Loc.T("clipboard.title");
        TitleText.Foreground = PrimaryBrush();
        ClearBtn.ToolTip = Loc.T("clipboard.clearUnpinned");
        ClearGlyph.Foreground = MutedBrush();

        SearchBorder.Background = new SolidColorBrush(_isDark ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x10, 0x00, 0x00, 0x00));
        SearchBorder.BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x18, 0x00, 0x00, 0x00));
        SearchGlyph.Foreground = MutedBrush();
        SearchPlaceholder.Text = Loc.T("clipboard.searchPlaceholder");
        SearchPlaceholder.Foreground = MutedBrush();
        SearchBox.Foreground = PrimaryBrush();
        SearchBox.CaretBrush = PrimaryBrush();

        FooterBorder.BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x16, 0x00, 0x00, 0x00));
        FooterBorder.Background = new SolidColorBrush(_isDark ? Color.FromArgb(0x26, 0x00, 0x00, 0x00) : Color.FromArgb(0x0E, 0x00, 0x00, 0x00));
    }

    private static Color ReadWindowsAccentColor(bool isDark) =>
        isDark ? Color.FromRgb(96, 205, 255) : Color.FromRgb(0, 103, 192);

    private void BuildFilterPills()
    {
        FilterPillsPanel.Children.Clear();
        AddFilterPill(ClipFilter.All, Loc.T("clipboard.filterAll"));
        AddFilterPill(ClipFilter.Pinned, Loc.T("clipboard.filterPinned"));
        AddFilterPill(ClipFilter.Images, Loc.T("clipboard.filterImages"));
    }

    private void AddFilterPill(ClipFilter filter, string label)
    {
        bool active = _activeFilter == filter;
        var bd = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(11, 4, 11, 4),
            Margin = new Thickness(0, 0, 6, 0),
            Background = active
                ? new SolidColorBrush(Color.FromArgb(_isDark ? (byte)48 : (byte)28, _accentColor.R, _accentColor.G, _accentColor.B))
                : new SolidColorBrush(_isDark ? Color.FromArgb(16, 255, 255, 255) : Color.FromArgb(12, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            BorderBrush = active
                ? new SolidColorBrush(Color.FromArgb(120, _accentColor.R, _accentColor.G, _accentColor.B))
                : Brushes.Transparent,
            Child = new TextBlock
            {
                Text = label,
                FontFamily = UiFont,
                FontSize = 11.5,
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = active ? new SolidColorBrush(_accentColor) : MutedBrush(),
            },
        };
        var btn = new Button
        {
            Style = (Style)Resources["ClipCleanBtn"],
            Content = bd,
        };
        btn.Click += (_, _) =>
        {
            if (_activeFilter == filter) return;
            _activeFilter = filter;
            _selectedIndex = 0;
            BuildFilterPills();
            RebuildList();
            SearchBox.Focus();
        };
        FilterPillsPanel.Children.Add(btn);
    }

    private void BuildFooterHints()
    {
        HintsPanel.Children.Clear();
        AddHint("↵", Loc.T("clipboard.pasteHint"), 14);
        AddHint("Ctrl+↵", Loc.T("clipboard.copyOnlyHint"), 14);
        AddHint("Ctrl+P", Loc.T("clipboard.pin"), 0);
    }

    private void AddHint(string keycap, string text, double rightMargin)
    {
        HintsPanel.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(0, 0, 5, 0),
            Background = new SolidColorBrush(_isDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0)),
            Child = new TextBlock
            {
                Text = keycap,
                FontFamily = UiFont,
                FontSize = 10.2,
                FontWeight = FontWeights.Medium,
                Foreground = MutedBrush(),
            },
        });
        HintsPanel.Children.Add(new TextBlock
        {
            Text = text,
            FontFamily = UiFont,
            FontSize = 11,
            Foreground = MutedBrush(),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, rightMargin, 0),
        });
    }

    private void RebuildList()
    {
        ItemsPanel.Children.Clear();
        _rows.Clear();
        _filtered.Clear();

        string query = (SearchBox.Text ?? string.Empty).Trim();
        var all = _controller.ClipboardStash.GetItems();

        foreach (var item in all)
        {
            if (_activeFilter == ClipFilter.Pinned && !item.IsPinned) continue;
            if (_activeFilter == ClipFilter.Images && item.Kind != ClipboardItemKind.Image) continue;

            if (!string.IsNullOrEmpty(query))
            {
                bool matches = (item.Text != null && item.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
                    || (item.ColorHex != null && item.ColorHex.Contains(query, StringComparison.OrdinalIgnoreCase))
                    || (item.FilePaths != null && item.FilePaths.Any(p => p.Contains(query, StringComparison.OrdinalIgnoreCase)));
                if (!matches) continue;
            }
            _filtered.Add(item);
        }

        if (_filtered.Count == 0)
        {
            ItemsPanel.Children.Add(new StackPanel
            {
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                Margin = new Thickness(0, 80, 0, 0),
                Children =
                {
                    new TextBlock
                    {
                        Text = "\uE77F",
                        FontFamily = IconFont,
                        FontSize = 28,
                        Foreground = MutedBrush(),
                        Opacity = 0.45,
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                        Margin = new Thickness(0, 0, 0, 10),
                    },
                    new TextBlock
                    {
                        Text = string.IsNullOrEmpty(query) ? Loc.T("clipboard.empty") : Loc.T("clipboard.emptySearch"),
                        FontFamily = UiFont,
                        FontSize = 12.5,
                        Foreground = MutedBrush(),
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    },
                },
            });
            return;
        }

        _selectedIndex = Math.Clamp(_selectedIndex, 0, _filtered.Count - 1);
        for (int i = 0; i < _filtered.Count; i++)
        {
            var entry = _filtered[i];
            int idx = i;
            var visual = BuildItemCard(entry, idx);
            _rows.Add(visual);
            ItemsPanel.Children.Add(visual.Card);
        }

        UpdateSelectionVisuals(scrollToSelected: false);
    }

    private RowVisual BuildItemCard(ClipboardEntry entry, int index)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var content = BuildEntryContent(entry);
        Grid.SetColumn(content, 0);
        grid.Children.Add(content);

        // Inline Quick Copy, Pin & Delete actions (subtly visible at rest, full on hover/selection)
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8, 0, 0, 0),
            Opacity = entry.IsPinned ? 0.95 : 0.72,
        };

        actions.Children.Add(BuildCopyIconAction(entry));

        actions.Children.Add(BuildMiniIconAction(
            entry.IsPinned ? "\uE77A" : "\uE718",
            entry.IsPinned ? Loc.T("clipboard.unpin") : Loc.T("clipboard.pin"),
            entry.IsPinned ? new SolidColorBrush(_accentColor) : MutedBrush(),
            () => _controller.ClipboardStash.TogglePin(entry.Id)));

        actions.Children.Add(BuildMiniIconAction(
            "\uE74D",
            Loc.T("clipboard.delete"),
            MutedBrush(),
            () => _controller.ClipboardStash.RemoveItem(entry.Id)));

        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(11, 9, 8, 9),
            Margin = new Thickness(0, 0, 0, 5),
            Background = IdleCardBrush(),
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Child = grid,
        };

        card.MouseEnter += (_, _) =>
        {
            if (_selectedIndex != index)
            {
                _selectedIndex = index;
                UpdateSelectionVisuals(scrollToSelected: false);
            }
            actions.Opacity = 1.0;
        };
        card.MouseLeave += (_, _) =>
        {
            if (!entry.IsPinned && _selectedIndex != index) actions.Opacity = 0.72;
        };
        card.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && IsInsideButton(d)) return;
            _dragStartPoint = e.GetPosition(card);
            _dragCandidate = entry;
        };
        card.PreviewMouseMove += (_, e) =>
        {
            if (_dragCandidate == null || e.LeftButton != MouseButtonState.Pressed) return;
            var pos = e.GetPosition(card);
            if (Math.Abs(pos.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(pos.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            var itemToDrag = _dragCandidate;
            _dragCandidate = null;
            var data = ClipboardStashService.CreateDragDataObject(itemToDrag);
            if (data == null) return;

            _isDraggingOut = true;
            try
            {
                DragDrop.DoDragDrop(card, data, System.Windows.DragDropEffects.Copy);
            }
            catch { }
            finally
            {
                _isDraggingOut = false;
            }
        };
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && IsInsideButton(d)) return;
            if (_dragCandidate == null) return;
            _dragCandidate = null;
            bool copyOnly = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            CommitEntry(entry, copyOnly);
        };

        return new RowVisual(card, actions, entry);
    }

    private UIElement BuildEntryContent(ClipboardEntry entry)
    {
        var stack = new StackPanel();
        string timeLabel = FormatRelativeTime(entry.UpdatedUtc);

        switch (entry.Kind)
        {
            case ClipboardItemKind.Image:
            {
                BitmapSource? bmp = null;
                if (!string.IsNullOrWhiteSpace(entry.ImagePath))
                {
                    if (!_thumbCache.TryGetValue(entry.ImagePath, out bmp))
                    {
                        bmp = ClipboardStashService.LoadThumbnailBitmap(entry.ImagePath, 340);
                        if (bmp != null)
                        {
                            if (_thumbCache.Count > 40) _thumbCache.Clear();
                            _thumbCache[entry.ImagePath] = bmp;
                        }
                    }
                }
                if (bmp != null)
                {
                    var imgBorder = new Border
                    {
                        CornerRadius = new CornerRadius(7),
                        ClipToBounds = true,
                        MaxHeight = 132,
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                        Background = new SolidColorBrush(_isDark ? Color.FromArgb(40, 0, 0, 0) : Color.FromArgb(16, 0, 0, 0)),
                        Child = new System.Windows.Controls.Image
                        {
                            Source = bmp,
                            Stretch = Stretch.Uniform,
                            MaxHeight = 132,
                        },
                    };
                    stack.Children.Add(imgBorder);
                }
                stack.Children.Add(new TextBlock
                {
                    Text = $"{entry.ImageWidth} × {entry.ImageHeight}  ·  {timeLabel}",
                    FontFamily = UiFont,
                    FontSize = 10.8,
                    Foreground = MutedBrush(),
                    Margin = new Thickness(0, 5, 0, 0),
                });
                break;
            }

            case ClipboardItemKind.Color:
            {
                Color parsed = Colors.Transparent;
                try { parsed = (Color)System.Windows.Media.ColorConverter.ConvertFromString(entry.ColorHex ?? "#000000"); } catch { }
                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(new Border
                {
                    Width = 28,
                    Height = 28,
                    CornerRadius = new CornerRadius(7),
                    Margin = new Thickness(0, 0, 10, 0),
                    Background = new SolidColorBrush(parsed),
                    BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(_isDark ? Color.FromArgb(48, 255, 255, 255) : Color.FromArgb(42, 0, 0, 0)),
                });
                row.Children.Add(new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = entry.ColorHex ?? entry.Text ?? string.Empty,
                            FontFamily = MonoFont,
                            FontSize = 13,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = PrimaryBrush(),
                        },
                        new TextBlock
                        {
                            Text = timeLabel,
                            FontFamily = UiFont,
                            FontSize = 10.5,
                            Foreground = MutedBrush(),
                        },
                    },
                });
                stack.Children.Add(row);
                break;
            }

            case ClipboardItemKind.Link:
            {
                var row = new DockPanel();
                var glyph = new TextBlock
                {
                    Text = "\uE774",
                    FontFamily = IconFont,
                    FontSize = 14,
                    Foreground = new SolidColorBrush(_accentColor),
                    Margin = new Thickness(0, 2, 10, 0),
                    VerticalAlignment = VerticalAlignment.Top,
                };
                DockPanel.SetDock(glyph, Dock.Left);
                row.Children.Add(glyph);
                row.Children.Add(new StackPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = CollapseSingleLine(entry.Text, 180),
                            FontFamily = UiFont,
                            FontSize = 12.2,
                            Foreground = new SolidColorBrush(_accentColor),
                            TextWrapping = TextWrapping.Wrap,
                            MaxHeight = 36,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                        },
                        new TextBlock
                        {
                            Text = timeLabel,
                            FontFamily = UiFont,
                            FontSize = 10.5,
                            Foreground = MutedBrush(),
                            Margin = new Thickness(0, 3, 0, 0),
                        },
                    },
                });
                stack.Children.Add(row);
                break;
            }

            case ClipboardItemKind.Files:
            {
                var files = entry.FilePaths ?? new List<string>();
                string first = files.Count > 0 ? files[0] : string.Empty;
                string name = Path.GetFileName(first.TrimEnd('\\', '/'));
                string dir = string.Empty;
                try { dir = Path.GetDirectoryName(first) ?? string.Empty; } catch { }
                string title = files.Count > 1 ? $"{name}  +{files.Count - 1}" : name;

                var row = new DockPanel();
                var glyph = new TextBlock
                {
                    Text = Directory.Exists(first) ? "\uE8B7" : "\uE8A5",
                    FontFamily = IconFont,
                    FontSize = 15,
                    Foreground = PrimaryBrush(),
                    Margin = new Thickness(0, 2, 10, 0),
                    VerticalAlignment = VerticalAlignment.Top,
                };
                DockPanel.SetDock(glyph, Dock.Left);
                row.Children.Add(glyph);
                row.Children.Add(new StackPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = title,
                            FontFamily = UiFont,
                            FontSize = 12.5,
                            FontWeight = FontWeights.Medium,
                            Foreground = PrimaryBrush(),
                            TextTrimming = TextTrimming.CharacterEllipsis,
                        },
                        new TextBlock
                        {
                            Text = string.IsNullOrEmpty(dir) ? timeLabel : $"{dir}  ·  {timeLabel}",
                            FontFamily = UiFont,
                            FontSize = 10.5,
                            Foreground = MutedBrush(),
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            Margin = new Thickness(0, 2, 0, 0),
                        },
                    },
                });
                stack.Children.Add(row);
                break;
            }

            default:
            {
                stack.Children.Add(new TextBlock
                {
                    Text = CollapsePreview(entry.Text, 240),
                    FontFamily = UiFont,
                    FontSize = 12.3,
                    Foreground = PrimaryBrush(),
                    TextWrapping = TextWrapping.Wrap,
                    MaxHeight = 52,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                stack.Children.Add(new TextBlock
                {
                    Text = timeLabel,
                    FontFamily = UiFont,
                    FontSize = 10.5,
                    Foreground = MutedBrush(),
                    Margin = new Thickness(0, 4, 0, 0),
                });
                break;
            }
        }

        return stack;
    }

    private UIElement BuildCopyIconAction(ClipboardEntry entry)
    {
        var glyphBlock = new TextBlock
        {
            Text = "\uE8C8",
            FontFamily = IconFont,
            FontSize = 11.5,
            Foreground = MutedBrush(),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var bd = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            Margin = new Thickness(2, 0, 0, 0),
            Child = glyphBlock,
        };
        var btn = new Button
        {
            Style = (Style)Resources["ClipCleanBtn"],
            ToolTip = Loc.T("clipboard.copyOnlyHint"),
            Content = bd,
        };
        btn.MouseEnter += (_, _) => bd.Background = HoverStrongBrush();
        btn.MouseLeave += (_, _) => bd.Background = Brushes.Transparent;
        btn.Click += async (_, _) =>
        {
            if (!_controller.ClipboardStash.CopyToClipboard(entry)) return;
            glyphBlock.Text = "\uE73E";
            glyphBlock.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
            await Task.Delay(900);
            if (!IsLoaded) return;
            glyphBlock.Text = "\uE8C8";
            glyphBlock.Foreground = MutedBrush();
        };
        return btn;
    }

    private UIElement BuildMiniIconAction(string glyph, string tooltip, System.Windows.Media.Brush fg, Action onClick)
    {
        var bd = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            Margin = new Thickness(2, 0, 0, 0),
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = IconFont,
                FontSize = 11.5,
                Foreground = fg,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var btn = new Button
        {
            Style = (Style)Resources["ClipCleanBtn"],
            ToolTip = tooltip,
            Content = bd,
        };
        btn.MouseEnter += (_, _) => bd.Background = HoverStrongBrush();
        btn.MouseLeave += (_, _) => bd.Background = Brushes.Transparent;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void UpdateSelectionVisuals(bool scrollToSelected)
    {
        var selectedBg = new SolidColorBrush(_isDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0));
        var selectedBrd = new SolidColorBrush(Color.FromArgb(95, _accentColor.R, _accentColor.G, _accentColor.B));
        var idleBg = IdleCardBrush();

        for (int i = 0; i < _rows.Count; i++)
        {
            bool selected = i == _selectedIndex;
            _rows[i].Card.Background = selected ? selectedBg : idleBg;
            _rows[i].Card.BorderBrush = selected ? selectedBrd : Brushes.Transparent;
            _rows[i].ActionsHost.Opacity = (selected || _rows[i].Entry.IsPinned) ? 1.0 : 0.72;
        }

        if (scrollToSelected && _selectedIndex >= 0 && _selectedIndex < _rows.Count)
        {
            _rows[_selectedIndex].Card.BringIntoView();
        }
    }

    private void CommitEntry(ClipboardEntry entry, bool copyOnly)
    {
        IntPtr target = _previousForegroundHwnd;
        if (copyOnly)
        {
            _controller.ClipboardStash.CopyToClipboard(entry);
            CloseAnimated();
            return;
        }

        CloseAnimated(() =>
        {
            _ = _controller.ClipboardStash.PasteItemAsync(entry, target, _controller.WindowTracker);
        });
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        _selectedIndex = 0;
        RebuildList();
    }

    private void ClearBtn_Click(object sender, RoutedEventArgs e)
    {
        _controller.ClipboardStash.ClearUnpinned();
        SearchBox.Focus();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_isOpen || _isClosing) return;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (!string.IsNullOrEmpty(SearchBox.Text))
            {
                SearchBox.Text = string.Empty;
            }
            else
            {
                CloseAnimated();
            }
            return;
        }

        if (_filtered.Count == 0) return;

        if (e.Key == Key.Down)
        {
            e.Handled = true;
            _selectedIndex = (_selectedIndex + 1) % _filtered.Count;
            UpdateSelectionVisuals(scrollToSelected: true);
            return;
        }

        if (e.Key == Key.Up)
        {
            e.Handled = true;
            _selectedIndex = (_selectedIndex - 1 + _filtered.Count) % _filtered.Count;
            UpdateSelectionVisuals(scrollToSelected: true);
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            CommitEntry(_filtered[_selectedIndex], copyOnly: ctrl);
            return;
        }

        if (ctrl && e.Key == Key.P)
        {
            e.Handled = true;
            _controller.ClipboardStash.TogglePin(_filtered[_selectedIndex].Id);
            return;
        }

        if (e.Key == Key.Delete && string.IsNullOrEmpty(SearchBox.Text))
        {
            e.Handled = true;
            _controller.ClipboardStash.RemoveItem(_filtered[_selectedIndex].Id);
        }
    }

    private static bool IsInsideButton(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is Button) return true;
            d = VisualTreeHelper.GetParent(d);
        }
        return false;
    }

    private static string CollapseSingleLine(string? text, int max)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        string s = text.Trim().Replace("\r", " ").Replace("\n", " ");
        return s.Length > max ? s[..max] + "…" : s;
    }

    private static string CollapsePreview(string? text, int max)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        string s = text.Trim();
        return s.Length > max ? s[..max] + "…" : s;
    }

    private static string FormatRelativeTime(DateTime utc)
    {
        var diff = DateTime.UtcNow - utc;
        if (diff.TotalSeconds < 45) return Loc.T("clipboard.justNow");
        if (diff.TotalMinutes < 60) return $"{Math.Max(1, (int)diff.TotalMinutes)}m";
        if (diff.TotalHours < 24) return $"{Math.Max(1, (int)diff.TotalHours)}h";
        return utc.ToLocalTime().ToString("d MMM", Loc.Culture);
    }

    private System.Windows.Media.Brush PrimaryBrush() => new SolidColorBrush(_isDark ? Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF) : Color.FromRgb(17, 24, 39));
    private System.Windows.Media.Brush MutedBrush() => new SolidColorBrush(_isDark ? Color.FromArgb(0x8E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x8E, 0x0F, 0x17, 0x2A));
    private System.Windows.Media.Brush IdleCardBrush() => new SolidColorBrush(_isDark ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x10, 0x00, 0x00, 0x00));
    private System.Windows.Media.Brush HoverStrongBrush() => new SolidColorBrush(_isDark ? Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x18, 0x00, 0x00, 0x00));
}
