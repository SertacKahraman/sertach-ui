using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SertachUI.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;
using DragDrop = System.Windows.DragDrop;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Windows;

/// <summary>
/// Dynamic Island Dropover / Temporary File Shelf (Faz 3).
/// Drag any file or image onto the Dynamic Island to stash it, then drag individual items
/// or all items out into any app (Explorer, Desktop, Discord, WhatsApp, etc.).
/// </summary>
public partial class DynamicIslandWindow
{
    private const double StashDropWidth = 326;
    private const double StashDropHeight = 76;
    private const double StashExpandedWidth = 348;
    private const double StashExpandedHeight = 136;

    private static readonly Color StashSky = Color.FromRgb(56, 189, 248);

    private List<StashFileEntry> _stashItems = new();
    private bool _isStashDragHover;
    private bool _isStashDraggingOut;
    private DispatcherTimer? _stashDragLeaveTimer;
    private Func<string, ImageSource?>? _stashIconResolver;
    private Point _stashDragStart;
    private string[]? _stashDragPaths;

    public event Action<string[]>? StashFilesDropped;
    public event Action<string>? StashRemoveRequested;
    public event Action? StashClearRequested;

    private void InitializeStash()
    {
        _stashDragLeaveTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(140),
        };
        _stashDragLeaveTimer.Tick += (_, _) =>
        {
            _stashDragLeaveTimer.Stop();
            if (!_isStashDragHover) return;
            _isStashDragHover = false;
            if (_stashItems.Count > 0)
            {
                if (_isExpanded && _activeExpandedMode == LiveActivityMode.Stash)
                {
                    BuildLiveExpandedCard(LiveActivityMode.Stash);
                }
                else
                {
                    SyncRestingActivityVisual(animated: true);
                }
            }
            else if (_isExpanded && _activeExpandedMode == LiveActivityMode.Stash)
            {
                Collapse();
            }
        };
    }

    public void SetStashIconResolver(Func<string, ImageSource?> resolver)
    {
        _stashIconResolver = resolver;
    }

    internal void UpdateStashItems(IReadOnlyList<StashFileEntry> items, bool autoReveal = false)
    {
        _stashItems = items.ToList();
        SyncMergedMediaStashDock();

        if (_stashItems.Count == 0)
        {
            if (_isExpanded && _activeExpandedMode == LiveActivityMode.Stash && !_isStashDragHover)
            {
                Collapse();
            }
            else if (!_hudActive && !_otpActive && !_shotActive && !_isExpanded)
            {
                SyncRestingActivityVisual(animated: true);
            }
            return;
        }

        if (_isExpanded && _activeExpandedMode == LiveActivityMode.Stash)
        {
            BuildLiveExpandedCard(LiveActivityMode.Stash);
            return;
        }

        if (autoReveal && !_isFullscreenHidden && !_hudActive && !_otpActive && !_shotActive)
        {
            if (_hasMedia && !_isExpanded)
            {
                // Merge seamlessly onto the right side of the playing Media pill
                SyncRestingActivityVisual(animated: true);
                return;
            }
            Expand(LiveActivityMode.Stash);
            return;
        }

        if (!_hudActive && !_otpActive && !_shotActive && !_isExpanded)
        {
            SyncRestingActivityVisual(animated: true);
        }
    }

    private double GetMediaCompactWidth()
    {
        if (_stashItems.Count == 0) return CompactWidth;
        return CompactWidth + (_stashItems.Count == 1 ? 48 : (_stashItems.Count == 2 ? 60 : 72));
    }

    private void SyncMergedMediaStashDock()
    {
        if (_stashItems.Count == 0)
        {
            CompactStashIconsHost.Children.Clear();
            ExpandedStashSwitchIcons.Children.Clear();
            CompactStashDock.Visibility = Visibility.Collapsed;
            ExpandedStashSwitchBtn.Visibility = Visibility.Collapsed;
            return;
        }

        PopulateStackedStashIcons(CompactStashIconsHost, maxCount: 3);
        CompactStashCountText.Text = $"{_stashItems.Count}";
        CompactStashDock.Visibility = Visibility.Visible;

        PopulateStackedStashIcons(ExpandedStashSwitchIcons, maxCount: 2);
        ExpandedStashSwitchCount.Text = $"{_stashItems.Count}";
        ExpandedStashSwitchBtn.Visibility = Visibility.Visible;
    }

    private void OnCompactStashHover(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isExpanded && _stashItems.Count > 0 && !_hudActive && !_otpActive && !_shotActive)
        {
            e.Handled = true;
            Expand(LiveActivityMode.Stash);
        }
    }

    private void OnCompactStashClick(object sender, MouseButtonEventArgs e)
    {
        if (!_isExpanded && _stashItems.Count > 0 && !_hudActive && !_otpActive && !_shotActive)
        {
            e.Handled = true;
            Expand(LiveActivityMode.Stash);
        }
    }

    private void OnExpandedStashSwitchClick(object sender, MouseButtonEventArgs e)
    {
        if (_stashItems.Count > 0)
        {
            e.Handled = true;
            Expand(LiveActivityMode.Stash);
        }
    }

    // ─── OLE Drag-In onto Dynamic Island ─────────────────────────────────────

    private void OnIslandDragEnter(object sender, DragEventArgs e)
    {
        if (_isStashDraggingOut || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        _stashDragLeaveTimer?.Stop();

        if (!_isStashDragHover)
        {
            _isStashDragHover = true;
            if (_isExpanded && _activeExpandedMode == LiveActivityMode.Stash)
            {
                BuildLiveExpandedCard(LiveActivityMode.Stash);
            }
            else
            {
                Expand(LiveActivityMode.Stash);
            }
        }
    }

    private void OnIslandDragOver(object sender, DragEventArgs e)
    {
        if (_isStashDraggingOut || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        _stashDragLeaveTimer?.Stop();
    }

    private void OnIslandDragLeave(object sender, DragEventArgs e)
    {
        if (!_isStashDragHover) return;
        _stashDragLeaveTimer?.Stop();
        _stashDragLeaveTimer?.Start();
    }

    private void OnIslandDrop(object sender, DragEventArgs e)
    {
        _stashDragLeaveTimer?.Stop();
        if (_isStashDraggingOut || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;

        e.Handled = true;
        _isStashDragHover = false;

        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            StashFilesDropped?.Invoke(files);
        }
        else if (_stashItems.Count > 0)
        {
            BuildLiveExpandedCard(LiveActivityMode.Stash);
        }
        else
        {
            Collapse();
        }
    }

    // ─── Compact Pill (ultra-compact text-free stacked icons + count) ───────

    private void BuildStashCompactPill()
    {
        LiveCompactIconHost.Children.Clear();
        LiveCompactIconHost.Width = double.NaN;
        LiveCompactIconHost.ClipToBounds = false;

        if (_stashItems.Count == 0)
        {
            LiveCompactTitleText.Text = string.Empty;
            LiveCompactMetaText.Text = string.Empty;
            return;
        }

        var stack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        PopulateStackedStashIcons(stack, maxCount: 3);

        LiveCompactIconHost.Children.Add(stack);
        LiveCompactTitleText.Text = string.Empty;
        LiveCompactMetaBadge.MinWidth = 17;
        LiveCompactMetaBadge.Height = 17;
        LiveCompactMetaBadge.Padding = new Thickness(4, 0, 4, 0);
        LiveCompactMetaBadge.Background = new SolidColorBrush(IslandGlass(0x2A, 0x1A));
        LiveCompactMetaText.FontSize = 10.5;
        LiveCompactMetaText.Foreground = new SolidColorBrush(IslandInk(0xE8, 0xE6));
        LiveCompactMetaText.Text = $"{_stashItems.Count}";
    }

    private void PopulateStackedStashIcons(System.Windows.Controls.Panel host, int maxCount)
    {
        host.Children.Clear();
        var cutoutBrush = new SolidColorBrush(IslandCutoutColor);
        int take = Math.Min(maxCount, _stashItems.Count);
        for (int i = 0; i < take; i++)
        {
            var entry = _stashItems[i];
            UIElement inner;
            if (entry.IsImage)
            {
                var bmp = ClipboardStashService.LoadThumbnailBitmap(entry.Path, decodeWidth: 48);
                inner = bmp != null
                    ? new Image { Source = bmp, Width = 16, Height = 16, Stretch = Stretch.UniformToFill }
                    : CreateCompactStashGlyph(entry.Path);
            }
            else
            {
                var resolved = _stashIconResolver?.Invoke(entry.Path);
                if (resolved != null)
                {
                    var img = new Image
                    {
                        Source = resolved,
                        Width = 16,
                        Height = 16,
                        Stretch = Stretch.Uniform,
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Center,
                    };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    inner = img;
                }
                else
                {
                    inner = CreateCompactStashGlyph(entry.Path);
                }
            }

            var chip = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(5.5),
                BorderThickness = new Thickness(1),
                BorderBrush = cutoutBrush,
                Background = entry.IsImage ? cutoutBrush : new SolidColorBrush(IslandGlass(0x18, 0x10)),
                ClipToBounds = true,
                Margin = i > 0 ? new Thickness(-5, 0, 0, 0) : new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = inner,
            };
            System.Windows.Controls.Panel.SetZIndex(chip, take - i);
            host.Children.Add(chip);
        }
    }

    private UIElement CreateCompactStashGlyph(string path)
    {
        bool isDir = Directory.Exists(path);
        return new TextBlock
        {
            Text = isDir ? "\uE8B7" : "\uE8A5",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 12,
            Foreground = new SolidColorBrush(IslandAccentSky),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    // ─── Expanded Shelf / Drop Zone ──────────────────────────────────────────

    private void BuildStashExpandedCard()
    {
        LiveExpandedContent.Children.Clear();

        if (_isStashDragHover)
        {
            _currentExpandedWidth = StashDropWidth;
            _currentExpandedHeight = StashDropHeight;
            LiveExpandedContent.Children.Add(BuildStashDropZoneVisual());
            return;
        }

        _currentExpandedWidth = StashExpandedWidth;
        _currentExpandedHeight = StashExpandedHeight;

        var root = new Grid
        {
            Margin = new Thickness(0, 10, 0, 8),
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Minimal header
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(2, 0, 0, 8) };

        var rightActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        if (_hasMedia)
        {
            rightActions.Children.Add(BuildIslandPillButton(
                "♪",
                IslandGlass(0x20, 0x16),
                IslandGlass(0x38, 0x26),
                IslandInk(0xFF, 0xF0),
                () => Expand(LiveActivityMode.Media),
                width: 24,
                height: 24,
                fontSize: 11.5,
                margin: new Thickness(0, 0, 6, 0)));
        }

        if (_stashItems.Count > 1)
        {
            var dragAllBtn = new Border
            {
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(10, 3.5, 10, 3.5),
                Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(IslandGlass(0x20, 0x14)),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(IslandGlass(0x26, 0x1C)),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = Loc.T("stash.dragAll"),
                    FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                    FontSize = 11,
                    FontWeight = FontWeights.Medium,
                    Foreground = new SolidColorBrush(IslandInk(0xEC, 0xE6)),
                },
            };
            dragAllBtn.MouseEnter += (_, _) => dragAllBtn.Background = new SolidColorBrush(IslandGlass(0x32, 0x24));
            dragAllBtn.MouseLeave += (_, _) => dragAllBtn.Background = new SolidColorBrush(IslandGlass(0x20, 0x14));
            AttachDragSource(
                dragAllBtn,
                () => _stashItems.Select(s => s.Path).Where(p => File.Exists(p) || Directory.Exists(p)).ToArray(),
                () => StashClearRequested?.Invoke());
            rightActions.Children.Add(dragAllBtn);
        }

        var clearGlyph = new TextBlock
        {
            Text = "\uE74D",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 11.5,
            Foreground = new SolidColorBrush(IslandInk(0x98, 0x90)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var clearBox = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(7),
            Background = Brushes.Transparent,
            Child = clearGlyph,
        };
        var clearBtn = CreatePlainIslandButton(clearBox, Loc.T("stash.clear"), () => StashClearRequested?.Invoke());
        clearBtn.MouseEnter += (_, _) =>
        {
            clearBox.Background = new SolidColorBrush(IslandGlass(0x22, 0x16));
            clearGlyph.Foreground = new SolidColorBrush(IslandInk(0xF0, 0xEC));
        };
        clearBtn.MouseLeave += (_, _) =>
        {
            clearBox.Background = Brushes.Transparent;
            clearGlyph.Foreground = new SolidColorBrush(IslandInk(0x98, 0x90));
        };
        rightActions.Children.Add(clearBtn);

        DockPanel.SetDock(rightActions, Dock.Right);
        header.Children.Add(rightActions);

        var leftHeader = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftHeader.Children.Add(new TextBlock
        {
            Text = Loc.T("stash.title"),
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(IslandInk(0xD8, 0xEC)),
            VerticalAlignment = VerticalAlignment.Center,
        });
        leftHeader.Children.Add(new Border
        {
            Margin = new Thickness(7, 0, 0, 0),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(5.5, 1, 5.5, 1),
            Background = new SolidColorBrush(IslandGlass(0x1C, 0x14)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = $"{_stashItems.Count}",
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(IslandInk(0xB8, 0xB0)),
            },
        });
        header.Children.Add(leftHeader);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        // Horizontal shelf strip
        var strip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var item in _stashItems)
        {
            strip.Children.Add(BuildStashTile(item));
        }

        var scroller = new ScrollViewer
        {
            Content = strip,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 0, 2),
        };
        Grid.SetRow(scroller, 1);
        root.Children.Add(scroller);

        LiveExpandedContent.Children.Add(root);
    }

    private UIElement BuildStashDropZoneVisual()
    {
        var iconTranslate = new TranslateTransform(0, 0);
        var floatAnim = new DoubleAnimation(-2.2, 2.2, TimeSpan.FromMilliseconds(920))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        iconTranslate.BeginAnimation(TranslateTransform.YProperty, floatAnim);
        _liveExpandedCleanup.Add(() => iconTranslate.BeginAnimation(TranslateTransform.YProperty, null));

        var iconCircle = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(18),
            Background = new SolidColorBrush(Color.FromArgb(0x1E, IslandAccentSky.R, IslandAccentSky.G, IslandAccentSky.B)),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, IslandAccentSky.R, IslandAccentSky.G, IslandAccentSky.B)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 13, 0),
            RenderTransform = iconTranslate,
            Child = new TextBlock
            {
                Text = "\uE896",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 15.5,
                Foreground = new SolidColorBrush(IslandAccentSky),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = Loc.T("stash.dropHere"),
                    FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(IslandInk(0xF5, 0xF0)),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
                new TextBlock
                {
                    Text = Loc.T("stash.dropHint"),
                    Margin = new Thickness(0, 1.5, 0, 0),
                    FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                    FontSize = 11.2,
                    Foreground = new SolidColorBrush(IslandInk(0x9A, 0x90)),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            },
        };

        var content = new DockPanel
        {
            Margin = new Thickness(2, 0, 2, 0),
            VerticalAlignment = VerticalAlignment.Center,
            LastChildFill = true,
        };
        DockPanel.SetDock(iconCircle, Dock.Left);
        content.Children.Add(iconCircle);
        content.Children.Add(textStack);

        var root = new Grid
        {
            Background = Brushes.Transparent,
        };
        root.Children.Add(content);
        return root;
    }

    private UIElement BuildStashTile(StashFileEntry item)
    {
        UIElement iconEl;
        if (item.IsImage)
        {
            var bmp = ClipboardStashService.LoadThumbnailBitmap(item.Path, decodeWidth: 128);
            if (bmp != null)
            {
                var img = new Image { Source = bmp, Stretch = Stretch.UniformToFill };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                iconEl = new Border
                {
                    Width = 44,
                    Height = 44,
                    CornerRadius = new CornerRadius(10),
                    BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(IslandGlass(0x24, 0x1A)),
                    ClipToBounds = true,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Child = img,
                };
            }
            else
            {
                iconEl = CreateStashFallbackGlyph(item.Path);
            }
        }
        else
        {
            var resolved = _stashIconResolver?.Invoke(item.Path);
            if (resolved != null)
            {
                var img = new Image
                {
                    Source = resolved,
                    Width = 44,
                    Height = 44,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                iconEl = new Grid { Width = 44, Height = 44, HorizontalAlignment = HorizontalAlignment.Center, Children = { img } };
            }
            else
            {
                iconEl = CreateStashFallbackGlyph(item.Path);
            }
        }

        var content = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(4, 5, 4, 4),
            Children =
            {
                iconEl,
                new TextBlock
                {
                    Text = item.Name,
                    Margin = new Thickness(0, 6, 0, 0),
                    FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                    FontSize = 11,
                    Foreground = new SolidColorBrush(IslandInk(0xE8, 0xE6)),
                    MaxWidth = 66,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                },
            },
        };

        var closeBadge = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 2, 0),
            Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x20, 0x22, 0x28)),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
            Opacity = 0.0,
            Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = "\uE711",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 7.5,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        closeBadge.MouseLeftButtonDown += (_, e) => e.Handled = true;
        closeBadge.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            StashRemoveRequested?.Invoke(item.Id);
        };

        var tileGrid = new Grid();
        tileGrid.Children.Add(content);
        tileGrid.Children.Add(closeBadge);

        var tile = new Border
        {
            Width = 74,
            Height = 82,
            Margin = new Thickness(0, 0, 6, 0),
            CornerRadius = new CornerRadius(12),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            ToolTip = item.Path,
            Cursor = Cursors.Hand,
            Child = tileGrid,
        };

        tile.MouseEnter += (_, _) =>
        {
            tile.Background = new SolidColorBrush(IslandGlass(0x1A, 0x14));
            closeBadge.Opacity = 1.0;
        };
        tile.MouseLeave += (_, _) =>
        {
            tile.Background = Brushes.Transparent;
            closeBadge.Opacity = 0.0;
        };

        AttachDragSource(
            tile,
            () => (File.Exists(item.Path) || Directory.Exists(item.Path)) ? new[] { item.Path } : Array.Empty<string>(),
            () => StashRemoveRequested?.Invoke(item.Id));
        return tile;
    }

    private void AttachDragSource(FrameworkElement element, Func<string[]> getPaths, Action? onDroppedSuccess = null)
    {
        element.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _stashDragStart = e.GetPosition(element);
            _stashDragPaths = getPaths();
        };
        element.PreviewMouseMove += (_, e) =>
        {
            if (_stashDragPaths == null || _stashDragPaths.Length == 0 || e.LeftButton != MouseButtonState.Pressed) return;
            var pos = e.GetPosition(element);
            if (Math.Abs(pos.X - _stashDragStart.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(pos.Y - _stashDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            string[] paths = _stashDragPaths;
            _stashDragPaths = null;

            _isStashDraggingOut = true;
            DragDropEffects result = DragDropEffects.None;
            try
            {
                var data = new DataObject(DataFormats.FileDrop, paths);
                result = DragDrop.DoDragDrop(element, data, DragDropEffects.Copy);
            }
            catch { }
            finally
            {
                _isStashDraggingOut = false;
            }

            if (result != DragDropEffects.None && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                onDroppedSuccess?.Invoke();
            }
        };
        element.PreviewMouseLeftButtonUp += (_, _) => _stashDragPaths = null;
    }

    private UIElement CreateStashFallbackGlyph(string path)
    {
        bool isDir = Directory.Exists(path);
        return new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(IslandGlass(0x22, 0x16)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock
            {
                Text = isDir ? "\uE8B7" : "\uE8A5",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 20,
                Foreground = new SolidColorBrush(IslandInk(0xE0, 0xDC)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    private static Button CreatePlainIslandButton(UIElement content, string tooltip, Action onClick)
    {
        var btn = new Button
        {
            Content = content,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
            FocusVisualStyle = null,
        };
        var template = new ControlTemplate(typeof(Button));
        template.VisualTree = new FrameworkElementFactory(typeof(ContentPresenter));
        btn.Template = template;
        btn.Click += (_, _) => onClick();
        return btn;
    }
}
