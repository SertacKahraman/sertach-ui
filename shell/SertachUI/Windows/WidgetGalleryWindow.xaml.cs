using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SertachUI.Native;
using SertachUI.Services;
using SertachUI.Widgets;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Windows;

public partial class WidgetGalleryWindow : Window
{
    private const double PreviewScale = 0.78;
    private const double CardCornerRadius = 22.0;
    private const double CategoryStride = 39.0;
    private const double FilterSegmentWidth = 74.0;

    private static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");

    private static readonly (string Id, string Key, string Glyph)[] Categories =
    {
        ("all", "widgetLib.cat.all", "\uE80A"),
        ("time", "widgetLib.cat.time", "\uE916"),
        ("calendar", "widgetLib.cat.calendar", "\uE787"),
        ("system", "widgetLib.cat.system", "\uE950"),
        ("productivity", "widgetLib.cat.productivity", "\uE734"),
        ("media", "widgetLib.cat.media", "\uE91B"),
    };

    private readonly ShellController _controller;
    private readonly Func<string, bool> _canFitWidget;
    private readonly List<IWidgetView> _previews = new();
    private readonly DispatcherTimer _warningTimer;

    private string _category = "all";
    private bool _onlyAdded;
    private bool _isDark = true;
    private Color _accentColor = Color.FromRgb(96, 205, 255);
    private bool _disposed;
    private bool _isClosing;
    private bool _categoryPillInitialized;
    private bool _filterPillInitialized;
    private int _lastCategoryIndex;

    public bool IsClosing => _isClosing;

    internal WidgetGalleryWindow(ShellController controller, Func<string, bool> canFitWidget)
    {
        InitializeComponent();
        _controller = controller;
        _canFitWidget = canFitWidget;

        _warningTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(2600),
        };
        _warningTimer.Tick += (_, _) =>
        {
            _warningTimer.Stop();
            HideFullWarning();
        };

        var mon = MonitorService.GetTargetMonitor();
        Left = mon.DipLeft + Math.Max(0, (mon.DipWidth - Width) / 2.0);
        Top = mon.DipTop + Math.Max(0, (mon.DipHeight - Height) / 2.0);

        FlowDirection = Loc.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
        _isDark = ResolveDarkTheme();
        _accentColor = ResolveAccentColor(_isDark);

        SidebarTitleText.Text = Loc.T("widgetLib.modalTitle");
        SearchPlaceholder.Text = Loc.T("widgetLib.searchPlaceholder");
        SearchClearBtn.ToolTip = Loc.T("settings.search.clear");
        FilterAllText.Text = Loc.T("widgetLib.cat.all");
        FilterAddedText.Text = Loc.T("widgetLib.added");
        EmptyStateText.Text = Loc.T("flyout.searchNoResults");
        FullWarningText.Text = Loc.T("widgetLib.desktopFull");

        ApplyTheme();
        BuildResetButton();
        BuildCloseButton();

        SearchClearBtn.MouseEnter += (_, _) =>
            SearchClearBg.Background = new SolidColorBrush(_isDark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0));
        SearchClearBtn.MouseLeave += (_, _) =>
            SearchClearBg.Background = Brushes.Transparent;

        SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            long ex = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
            Win32Native.SetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(ex | Win32Native.WS_EX_TOOLWINDOW));
        };

        ContentRendered += (_, _) => PlayOpenAnimation();
        PreviewKeyDown += HandlePreviewKeyDown;
        Deactivated += (_, _) => RequestClose();
        Closing += (_, _) =>
        {
            _disposed = true;
            _warningTimer.Stop();
            SpringMotion.CancelByOwner(this);
            DisposePreviews();
        };

        RenderCategories();
        UpdateFilterVisuals(animate: false);
        RenderWidgets(animateSlideDir: 0);
    }

    private void PlayOpenAnimation()
    {
        GalleryFrame.CacheMode = new BitmapCache { EnableClearType = true, RenderAtScale = 1.0 };

        SpringMotion.AnimateFrom(this, "gal.scale", 0.94, 1.0, SpringPreset.Snappy with { Precision = 0.002 }, v =>
        {
            GalleryScale.ScaleX = v;
            GalleryScale.ScaleY = v;
        });
        SpringMotion.AnimateFrom(this, "gal.y", 16.0, 0.0, SpringPreset.Snappy, v => GallerySlide.Y = v);
        SpringMotion.AnimateFrom(this, "gal.op", 0.0, 1.0, SpringPreset.Snappy with { Precision = 0.004 }, v => GalleryFrame.Opacity = Math.Clamp(v, 0.0, 1.0), () =>
        {
            if (!_isClosing && !_disposed)
            {
                GalleryFrame.CacheMode = null;
            }
        });
    }

    internal void RequestClose()
    {
        if (_isClosing || _disposed) return;
        _isClosing = true;
        _warningTimer.Stop();
        SpringMotion.Cancel(this, "gal.scale");
        SpringMotion.Cancel(this, "gal.y");
        SpringMotion.Cancel(this, "gal.op");

        GalleryFrame.CacheMode = new BitmapCache { EnableClearType = true, RenderAtScale = 1.0 };

        SpringMotion.Animate(this, "gal.scale", GalleryScale.ScaleX, 0.94, SpringPreset.Dismiss with { Precision = 0.002 }, v =>
        {
            GalleryScale.ScaleX = v;
            GalleryScale.ScaleY = v;
        });
        SpringMotion.Animate(this, "gal.y", GallerySlide.Y, 16.0, SpringPreset.Dismiss, v => GallerySlide.Y = v, initialVelocity: 50.0);
        SpringMotion.Animate(this, "gal.op", GalleryFrame.Opacity, 0.0, SpringPreset.Dismiss with { Precision = 0.015 }, v => GalleryFrame.Opacity = Math.Clamp(v, 0.0, 1.0), () =>
        {
            if (!_disposed)
            {
                Close();
            }
        }, initialVelocity: -1.8);
    }

    private void GalleryShell_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = Math.Max(0, GalleryShell.ActualWidth - 2);
        double h = Math.Max(0, GalleryShell.ActualHeight - 2);
        if (w <= 0 || h <= 0) return;
        double r = CardCornerRadius - 1;
        var clip = new RectangleGeometry(new Rect(0, 0, w, h), r, r);
        clip.Freeze();
        ShellClipHost.Clip = clip;
    }

    private void HeaderDragArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void HandlePreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            SearchBox.Focus();
            SearchBox.SelectAll();
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (!string.IsNullOrEmpty(SearchBox.Text))
            {
                SearchBox.Text = string.Empty;
                Focus();
            }
            else
            {
                RequestClose();
            }
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool empty = string.IsNullOrEmpty(SearchBox.Text);
        SearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        SearchClearBtn.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        RenderWidgets(animateSlideDir: 0);
    }

    private void SearchBox_FocusChanged(object sender, RoutedEventArgs e) => UpdateSearchBoxVisuals();

    private void SearchClearBtn_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        SearchBox.Focus();
    }

    private void FilterAllBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!_onlyAdded) return;
        _onlyAdded = false;
        UpdateFilterVisuals(animate: true);
        ShowcaseScroll.ScrollToTop();
        RenderWidgets(animateSlideDir: -1);
    }

    private void FilterAddedBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_onlyAdded) return;
        _onlyAdded = true;
        UpdateFilterVisuals(animate: true);
        ShowcaseScroll.ScrollToTop();
        RenderWidgets(animateSlideDir: 1);
    }

    private void UpdateFilterVisuals(bool animate)
    {
        double targetX = _onlyAdded ? FilterSegmentWidth : 0.0;
        if (!animate || !_filterPillInitialized)
        {
            FilterPillTranslate.X = targetX;
            _filterPillInitialized = true;
        }
        else
        {
            SpringMotion.Animate(this, "filter.pill.x", FilterPillTranslate.X, targetX, SpringPreset.Smooth, v => FilterPillTranslate.X = v);
        }

        FilterAllText.Foreground = !_onlyAdded ? PrimaryBrush() : MutedBrush();
        FilterAddedText.Foreground = _onlyAdded ? PrimaryBrush() : MutedBrush();
    }

    private void BuildResetButton()
    {
        var fg = SecondaryBrush();
        var resetContent = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        resetContent.Children.Add(WidgetVisualHelper.MakeFluentGlyph("\uE72C", 11.5, fg));
        resetContent.Children.Add(new TextBlock
        {
            Text = Loc.T("widgetLib.resetBtn"),
            FontFamily = UiFont,
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            Foreground = fg,
            Margin = new Thickness(7, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var resetBtn = WidgetVisualHelper.CreatePlainButton(
            resetContent,
            () => _controller.ResetWidgetPositions(),
            bg: new SolidColorBrush(_isDark ? Color.FromArgb(16, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0)),
            hoverBg: new SolidColorBrush(_isDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0)),
            borderBrush: new SolidColorBrush(_isDark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0)),
            borderThickness: 1,
            radius: new CornerRadius(10),
            height: 34);
        resetBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        ResetHost.Child = resetBtn;
    }

    private void BuildCloseButton()
    {
        CloseBtnHost.Child = WidgetVisualHelper.CreatePlainButton(
            WidgetVisualHelper.MakeFluentGlyph("\uE711", 10.5, SecondaryBrush()),
            RequestClose,
            bg: new SolidColorBrush(_isDark ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0)),
            hoverBg: new SolidColorBrush(_isDark ? Color.FromArgb(38, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0)),
            radius: new CornerRadius(15),
            width: 30,
            height: 30,
            toolTip: Loc.T("common.close"));
    }

    private void RenderCategories()
    {
        CategoryList.Children.Clear();
        int selectedIdx = 0;
        var cleanStyle = (Style)FindResource("CleanButtonStyle");
        var hoverBg = new SolidColorBrush(_isDark ? Color.FromArgb(14, 255, 255, 255) : Color.FromArgb(12, 0, 0, 0));

        for (int i = 0; i < Categories.Length; i++)
        {
            var cat = Categories[i];
            int catIndex = i;
            string catId = cat.Id;
            bool selected = string.Equals(_category, catId, StringComparison.OrdinalIgnoreCase);
            if (selected) selectedIdx = i;

            int count = catId == "all"
                ? WidgetLayoutEngine.Catalog.Length
                : WidgetLayoutEngine.Catalog.Count(w => w.Category == catId);

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var lt = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 6, 0),
            };
            lt.Children.Add(WidgetVisualHelper.MakeFluentGlyph(cat.Glyph, 13, selected ? PrimaryBrush() : SecondaryBrush()));
            lt.Children.Add(new TextBlock
            {
                Text = Loc.T(cat.Key),
                FontFamily = UiFont,
                FontSize = 12.2,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = selected ? PrimaryBrush() : SecondaryBrush(),
                Margin = new Thickness(9, 0, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });
            Grid.SetColumn(lt, 0);
            row.Children.Add(lt);

            var countText = new TextBlock
            {
                Text = count.ToString(),
                FontFamily = UiFont,
                FontSize = 10.6,
                Foreground = TertiaryBrush(),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(countText, 1);
            row.Children.Add(countText);

            var container = new Border
            {
                Height = 36,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 0, 10, 0),
                Background = Brushes.Transparent,
                Child = row,
            };

            var btn = new Button
            {
                Content = container,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 3),
                Style = cleanStyle,
            };
            btn.MouseEnter += (_, _) => { if (!selected) container.Background = hoverBg; };
            btn.MouseLeave += (_, _) => container.Background = Brushes.Transparent;
            btn.Click += (_, _) =>
            {
                if (string.Equals(_category, catId, StringComparison.OrdinalIgnoreCase)) return;
                int dir = catIndex >= _lastCategoryIndex ? 1 : -1;
                _lastCategoryIndex = catIndex;
                _category = catId;
                ShowcaseScroll.ScrollToTop();
                RenderCategories();
                RenderWidgets(animateSlideDir: dir);
            };
            CategoryList.Children.Add(btn);
        }

        double targetPillY = selectedIdx * CategoryStride;
        double targetAccentY = targetPillY + 10.0;
        if (!_categoryPillInitialized)
        {
            CategoryPillTranslate.Y = targetPillY;
            CategoryAccentTranslate.Y = targetAccentY;
            CategoryAccentScale.ScaleY = 1.0;
            _categoryPillInitialized = true;
        }
        else
        {
            double prevY = CategoryPillTranslate.Y;
            SpringMotion.Animate(this, "cat.pill.y", prevY, targetPillY, SpringPreset.Smooth, v => CategoryPillTranslate.Y = v);
            SpringMotion.Animate(this, "cat.accent.y", CategoryAccentTranslate.Y, targetAccentY, SpringPreset.Smooth, v => CategoryAccentTranslate.Y = v);
            if (Math.Abs(prevY - targetPillY) > 1.0)
            {
                SpringMotion.AnimateFrom(this, "cat.accent.sy", 1.3, 1.0, SpringPreset.Snappy with { Precision = 0.005 }, v => CategoryAccentScale.ScaleY = v);
            }
        }
    }

    private HashSet<string> GetActiveWidgetSet() =>
        new(_controller.PinnedStore.Settings.ActiveWidgets ?? WidgetLayoutEngine.DefaultActiveWidgets.ToList(), StringComparer.OrdinalIgnoreCase);

    private void UpdateActiveCounts(int activeCount)
    {
        CountBadgeText.Text = $"{activeCount} / {WidgetLayoutEngine.Catalog.Length}";
    }

    private void RenderWidgets(int animateSlideDir)
    {
        if (_disposed) return;
        DisposePreviews();
        SmallGrid.Children.Clear();
        WideGrid.Children.Clear();

        var activeSet = GetActiveWidgetSet();
        UpdateActiveCounts(activeSet.Count);

        var catTuple = Categories.FirstOrDefault(c => c.Id == _category);
        HeadingText.Text = Loc.T(string.IsNullOrEmpty(catTuple.Key) ? "widgetLib.modalTitle" : catTuple.Key);

        string query = SearchBox.Text.Trim();
        var filtered = WidgetLayoutEngine.Catalog.Where(w =>
        {
            if (_onlyAdded && !activeSet.Contains(w.Id)) return false;
            if (_category != "all" && w.Category != _category) return false;
            if (string.IsNullOrEmpty(query)) return true;
            return Loc.T(w.TitleKey).Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || Loc.T(w.DescKey).Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || w.Id.Contains(query, StringComparison.OrdinalIgnoreCase);
        }).ToList();

        foreach (var meta in filtered)
        {
            var card = BuildGalleryCard(meta, activeSet.Contains(meta.Id));
            if (meta.SizeTag == "1×1") SmallGrid.Children.Add(card);
            else WideGrid.Children.Add(card);
        }

        bool hasSmall = SmallGrid.Children.Count > 0;
        bool hasWide = WideGrid.Children.Count > 0;
        SmallGrid.Visibility = hasSmall ? Visibility.Visible : Visibility.Collapsed;
        WideGrid.Visibility = hasWide ? Visibility.Visible : Visibility.Collapsed;
        WideGrid.Margin = hasSmall ? new Thickness(0, 14, 0, 0) : new Thickness(0);
        EmptyStatePanel.Visibility = (!hasSmall && !hasWide) ? Visibility.Visible : Visibility.Collapsed;
        EmptyStateGlyph.Text = _onlyAdded && string.IsNullOrEmpty(query) ? "\uE74C" : "\uE721";

        if (animateSlideDir != 0)
        {
            SpringMotion.AnimateFrom(this, "show.y", animateSlideDir * 12.0, 0.0, SpringPreset.Smooth, v => ShowcaseSlide.Y = v);
            SpringMotion.AnimateFrom(this, "show.op", 0.0, 1.0, SpringPreset.Smooth with { Precision = 0.005 }, v => ShowcaseHost.Opacity = Math.Clamp(v, 0.0, 1.0));
        }
    }

    private FrameworkElement BuildGalleryCard(WidgetMeta meta, bool initialAdded)
    {
        bool isAdded = initialAdded;
        bool isHovered = false;

        var view = WidgetFactory.Create(meta.Id, _controller, isPreview: true);
        _previews.Add(view);

        double scaledW = Math.Round(meta.Width * PreviewScale);
        double scaledH = Math.Round(meta.Height * PreviewScale);
        double cardPadX = 14.0;
        double cardWidth = Math.Max(scaledW + cardPadX * 2, meta.SizeTag == "1×1" ? 196.0 : 300.0);

        var previewHost = new Border
        {
            Width = scaledW,
            Height = scaledH,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            CacheMode = new BitmapCache { RenderAtScale = 1.0 },
            Child = new Viewbox
            {
                Width = scaledW,
                Height = scaledH,
                Stretch = Stretch.Uniform,
                Child = view.Root,
            },
        };

        var stageScale = new ScaleTransform(1.0, 1.0);
        var stage = new Grid
        {
            Width = scaledW,
            Height = scaledH,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = stageScale,
        };
        stage.Children.Add(previewHost);

        // Unclipped circular status badge in top-right corner of the card tile
        var badgeGlyph = WidgetVisualHelper.MakeFluentGlyph(isAdded ? "\uE73E" : "\uE710", 10.5, Brushes.White);
        var badge = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1.5),
            BorderBrush = new SolidColorBrush(_isDark ? Color.FromRgb(24, 25, 31) : Color.FromRgb(245, 246, 249)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 8, 0),
            Child = badgeGlyph,
        };

        var titleText = new TextBlock
        {
            Text = Loc.T(meta.TitleKey),
            FontFamily = UiFont,
            FontSize = 12.2,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryBrush(),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var sizeTag = new Border
        {
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(_isDark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0)),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = meta.SizeTag,
                FontFamily = UiFont,
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TertiaryBrush(),
            },
        };

        var titleRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(sizeTag, Dock.Right);
        titleRow.Children.Add(sizeTag);
        titleRow.Children.Add(titleText);

        string descStr = Loc.T(meta.DescKey);
        var descText = new TextBlock
        {
            Text = descStr,
            FontFamily = UiFont,
            FontSize = 10.8,
            Foreground = MutedBrush(),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 3, 0, 0),
        };

        var inner = new StackPanel { Margin = new Thickness(cardPadX, 16, cardPadX, 12) };
        inner.Children.Add(stage);
        inner.Children.Add(titleRow);
        inner.Children.Add(descText);

        var cardGrid = new Grid();
        cardGrid.Children.Add(inner);
        cardGrid.Children.Add(badge);

        var cardScale = new ScaleTransform(1.0, 1.0);
        var card = new Border
        {
            Width = cardWidth,
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 12, 12),
            Cursor = Cursors.Hand,
            ToolTip = descStr,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = cardScale,
            Child = cardGrid,
        };

        string cardKey = $"card.{meta.Id}";

        void SyncCardVisuals(bool animateBadge)
        {
            var bgColor = isHovered
                ? (_isDark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(245, 255, 255, 255))
                : (isAdded
                    ? (_isDark ? Color.FromArgb(20, 48, 209, 88) : Color.FromArgb(22, 22, 163, 74))
                    : (_isDark ? Color.FromArgb(14, 255, 255, 255) : Color.FromArgb(215, 255, 255, 255)));

            var borderColor = isHovered
                ? (isAdded
                    ? Color.FromArgb(150, 244, 63, 94)
                    : Color.FromArgb(140, _accentColor.R, _accentColor.G, _accentColor.B))
                : (isAdded
                    ? Color.FromArgb(95, 48, 209, 88)
                    : (_isDark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0)));

            card.Background = new SolidColorBrush(bgColor);
            card.BorderBrush = new SolidColorBrush(borderColor);
            titleText.Foreground = isHovered ? PrimaryBrush() : PrimaryBrush();

            double targetBadgeOpacity = (isAdded || isHovered) ? 1.0 : 0.0;
            if (isAdded && isHovered)
            {
                badge.Background = WidgetVisualHelper.Solid("#F43F5E");
                badgeGlyph.Text = "\uE711";
                badgeGlyph.Foreground = Brushes.White;
                card.ToolTip = $"{Loc.T("widgetLib.remove")} — {descStr}";
            }
            else if (isAdded)
            {
                badge.Background = WidgetVisualHelper.Solid("#30D158");
                badgeGlyph.Text = "\uE73E";
                badgeGlyph.Foreground = WidgetVisualHelper.Solid("#09090B");
                card.ToolTip = $"{Loc.T("widgetLib.added")} — {descStr}";
            }
            else
            {
                badge.Background = new SolidColorBrush(_accentColor);
                badgeGlyph.Text = "\uE710";
                badgeGlyph.Foreground = _isDark ? WidgetVisualHelper.Solid("#101218") : Brushes.White;
                card.ToolTip = $"{Loc.T("widgetLib.add")} — {descStr}";
            }

            if (animateBadge)
            {
                SpringMotion.Animate(this, $"{cardKey}.badge", badge.Opacity, targetBadgeOpacity, SpringPreset.Snappy with { Precision = 0.005 }, v => badge.Opacity = Math.Clamp(v, 0.0, 1.0));
            }
            else
            {
                badge.Opacity = targetBadgeOpacity;
            }
        }

        SyncCardVisuals(animateBadge: false);

        card.MouseEnter += (_, _) =>
        {
            isHovered = true;
            SyncCardVisuals(animateBadge: true);
            SpringMotion.Animate(this, $"{cardKey}.stage", stageScale.ScaleX, 1.04, SpringPreset.Snappy with { Precision = 0.002 }, v =>
            {
                stageScale.ScaleX = v;
                stageScale.ScaleY = v;
            });
        };

        card.MouseLeave += (_, _) =>
        {
            isHovered = false;
            SyncCardVisuals(animateBadge: true);
            SpringMotion.Animate(this, $"{cardKey}.stage", stageScale.ScaleX, 1.0, SpringPreset.Snappy with { Precision = 0.002 }, v =>
            {
                stageScale.ScaleX = v;
                stageScale.ScaleY = v;
            });
        };

        card.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (!isAdded && !_canFitWidget(meta.Id))
            {
                ShowFullWarning();
                return;
            }

            HideFullWarning();
            _controller.ToggleWidgetActive(meta.Id);
            isAdded = !isAdded;
            UpdateActiveCounts(GetActiveWidgetSet().Count);

            if (_onlyAdded && !isAdded)
            {
                RenderWidgets(animateSlideDir: 0);
                return;
            }

            SyncCardVisuals(animateBadge: true);
            SpringMotion.AnimateFrom(this, $"{cardKey}.pulse", 0.965, 1.0, SpringPreset.Snappy with { Precision = 0.002 }, v =>
            {
                cardScale.ScaleX = v;
                cardScale.ScaleY = v;
            });
        };

        return card;
    }

    private void ShowFullWarning()
    {
        FullWarningBadge.Visibility = Visibility.Visible;
        SpringMotion.Animate(this, "warn.y", WarningSlide.Y, 0.0, SpringPreset.Snappy, v => WarningSlide.Y = v);
        SpringMotion.Animate(this, "warn.op", FullWarningBadge.Opacity, 1.0, SpringPreset.Snappy with { Precision = 0.005 }, v => FullWarningBadge.Opacity = Math.Clamp(v, 0.0, 1.0));
        _warningTimer.Stop();
        _warningTimer.Start();
    }

    private void HideFullWarning()
    {
        _warningTimer.Stop();
        if (FullWarningBadge.Visibility != Visibility.Visible) return;
        SpringMotion.Animate(this, "warn.y", WarningSlide.Y, 16.0, SpringPreset.QuickExit, v => WarningSlide.Y = v);
        SpringMotion.Animate(this, "warn.op", FullWarningBadge.Opacity, 0.0, SpringPreset.QuickExit with { Precision = 0.02 }, v => FullWarningBadge.Opacity = Math.Clamp(v, 0.0, 1.0), () =>
        {
            if (!_warningTimer.IsEnabled)
            {
                FullWarningBadge.Visibility = Visibility.Collapsed;
            }
        });
    }

    private void ApplyTheme()
    {
        if (_isDark)
        {
            var shellBg = new SolidColorBrush(Color.FromArgb(242, 20, 21, 26));
            GalleryShell.Background = shellBg;
            GalleryShadow.Background = shellBg;
            GalleryShell.BorderBrush = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255));
            GalleryShadowEffect.Opacity = 0.56;
            GlassSheenOverlay.Opacity = 1.0;

            SidebarPane.Background = new SolidColorBrush(Color.FromArgb(168, 14, 15, 20));
            SidebarPane.BorderBrush = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255));

            CountBadgeBorder.Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255));

            CategoryHighlightPill.Background = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255));
            CategoryAccentBar.Background = new SolidColorBrush(_accentColor);

            FilterTrack.Background = new SolidColorBrush(Color.FromArgb(16, 255, 255, 255));
            FilterTrack.BorderBrush = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255));
            FilterPill.Background = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255));

            Resources["ScrollThumbIdle"] = new SolidColorBrush(Color.FromArgb(64, 255, 255, 255));
            Resources["ScrollThumbHover"] = new SolidColorBrush(Color.FromArgb(118, 255, 255, 255));
            Resources["ScrollThumbDrag"] = new SolidColorBrush(Color.FromArgb(162, 255, 255, 255));
        }
        else
        {
            var shellBg = new SolidColorBrush(Color.FromArgb(246, 243, 244, 247));
            GalleryShell.Background = shellBg;
            GalleryShadow.Background = shellBg;
            GalleryShell.BorderBrush = new SolidColorBrush(Color.FromArgb(30, 0, 0, 0));
            GalleryShadowEffect.Opacity = 0.24;
            GlassSheenOverlay.Opacity = 0.35;

            SidebarPane.Background = new SolidColorBrush(Color.FromArgb(220, 234, 236, 241));
            SidebarPane.BorderBrush = new SolidColorBrush(Color.FromArgb(20, 0, 0, 0));

            CountBadgeBorder.Background = new SolidColorBrush(Color.FromArgb(16, 0, 0, 0));

            CategoryHighlightPill.Background = new SolidColorBrush(Color.FromArgb(20, 0, 0, 0));
            CategoryAccentBar.Background = new SolidColorBrush(_accentColor);

            FilterTrack.Background = new SolidColorBrush(Color.FromArgb(14, 0, 0, 0));
            FilterTrack.BorderBrush = new SolidColorBrush(Color.FromArgb(18, 0, 0, 0));
            FilterPill.Background = Brushes.White;

            Resources["ScrollThumbIdle"] = new SolidColorBrush(Color.FromArgb(56, 0, 0, 0));
            Resources["ScrollThumbHover"] = new SolidColorBrush(Color.FromArgb(108, 0, 0, 0));
            Resources["ScrollThumbDrag"] = new SolidColorBrush(Color.FromArgb(148, 0, 0, 0));
        }

        SidebarTitleText.Foreground = PrimaryBrush();
        HeadingText.Foreground = PrimaryBrush();
        CountBadgeText.Foreground = SecondaryBrush();
        EmptyStateGlyph.Foreground = TertiaryBrush();
        EmptyStateText.Foreground = MutedBrush();
        UpdateSearchBoxVisuals();
    }

    private void UpdateSearchBoxVisuals()
    {
        bool focused = SearchBox.IsKeyboardFocused;
        SearchBorder.Background = new SolidColorBrush(_isDark
            ? Color.FromArgb(focused ? (byte)30 : (byte)16, 255, 255, 255)
            : Color.FromArgb(focused ? (byte)255 : (byte)215, 255, 255, 255));
        SearchBorder.BorderBrush = new SolidColorBrush(_isDark
            ? Color.FromArgb(focused ? (byte)54 : (byte)24, 255, 255, 255)
            : Color.FromArgb(focused ? (byte)44 : (byte)24, 0, 0, 0));
        SearchFocusLine.Background = new SolidColorBrush(_accentColor);
        SearchFocusLine.Visibility = focused ? Visibility.Visible : Visibility.Collapsed;
        SearchIconGlyph.Foreground = focused ? new SolidColorBrush(_accentColor) : TertiaryBrush();
        SearchBox.Foreground = PrimaryBrush();
        SearchBox.CaretBrush = PrimaryBrush();
        SearchPlaceholder.Foreground = TertiaryBrush();
        SearchClearGlyph.Foreground = SecondaryBrush();
    }

    private bool ResolveDarkTheme()
    {
        string theme = _controller.PinnedStore.Settings.Theme ?? "adaptive";
        if (theme.Equals("light", StringComparison.OrdinalIgnoreCase)) return false;
        if (theme.Equals("dark", StringComparison.OrdinalIgnoreCase)) return true;
        return !SystemStatusService.ReadSystemUsesLightTheme();
    }

    private static Color ResolveAccentColor(bool isDark)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (key?.GetValue("AccentColor") is int rawInt)
            {
                uint abgr = unchecked((uint)rawInt);
                byte r = (byte)(abgr & 0xFF);
                byte g = (byte)((abgr >> 8) & 0xFF);
                byte b = (byte)((abgr >> 16) & 0xFF);
                if (isDark)
                {
                    return Color.FromRgb(
                        (byte)Math.Clamp((int)(r * 0.72 + 72), 80, 255),
                        (byte)Math.Clamp((int)(g * 0.72 + 72), 80, 255),
                        (byte)Math.Clamp((int)(b * 0.72 + 72), 80, 255));
                }
                return Color.FromRgb(r, g, b);
            }
        }
        catch { }

        return isDark ? Color.FromRgb(96, 205, 255) : Color.FromRgb(0, 103, 192);
    }

    private SolidColorBrush PrimaryBrush() =>
        new(_isDark ? Color.FromArgb(245, 255, 255, 255) : Color.FromArgb(238, 22, 24, 28));

    private SolidColorBrush SecondaryBrush() =>
        new(_isDark ? Color.FromArgb(182, 255, 255, 255) : Color.FromArgb(172, 30, 34, 42));

    private SolidColorBrush MutedBrush() =>
        new(_isDark ? Color.FromArgb(138, 255, 255, 255) : Color.FromArgb(130, 42, 46, 56));

    private SolidColorBrush TertiaryBrush() =>
        new(_isDark ? Color.FromArgb(108, 255, 255, 255) : Color.FromArgb(102, 56, 60, 72));

    private void DisposePreviews()
    {
        foreach (var p in _previews)
        {
            try { p.Dispose(); } catch { }
        }
        _previews.Clear();
    }
}
