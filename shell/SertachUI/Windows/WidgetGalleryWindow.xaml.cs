using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
    private const double ThumbPadX = 16.0;
    private const double ThumbPadTop = 10.0;
    private const double ThumbPadBottom = 20.0;
    private const double ThumbDpiScale = 1.5;
    private const double CardCornerRadius = 22.0;
    private const double CategoryStride = 39.0;
    private const double FilterSegmentWidth = 74.0;

    private sealed record CachedThumb(BitmapSource Bitmap, string Epoch);
    private sealed record PendingHydration(WidgetMeta Meta, Border Host, double EffScale, string Epoch);

    private static readonly Dictionary<string, CachedThumb> ThumbCache = new(StringComparer.OrdinalIgnoreCase);
    private static int _customRevision;

    internal static void InvalidateThumbnail(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        ThumbCache.Remove(id);
        if (id.StartsWith("custom:", StringComparison.OrdinalIgnoreCase)) _customRevision++;
    }

    internal static void InvalidateCustomThumbnails()
    {
        _customRevision++;
        var keys = ThumbCache.Keys.Where(k => k.StartsWith("custom:", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var k in keys) ThumbCache.Remove(k);
    }

    private static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");

    private static readonly (string Id, string Key, string Glyph)[] Categories =
    {
        ("all", "widgetLib.cat.all", "\uE80A"),
        ("time", "widgetLib.cat.time", "\uE916"),
        ("calendar", "widgetLib.cat.calendar", "\uE787"),
        ("system", "widgetLib.cat.system", "\uE950"),
        ("productivity", "widgetLib.cat.productivity", "\uE734"),
        ("media", "widgetLib.cat.media", "\uE91B"),
        ("custom", "widgetLib.cat.custom", "\uE943"),
    };

    private readonly ShellController _controller;
    private readonly Func<string, bool> _canFitWidget;
    private readonly DispatcherTimer _warningTimer;

    private string _category = "all";
    private bool _onlyAdded;
    private bool _isDark = true;
    private Color _accentColor = Color.FromRgb(96, 205, 255);
    private bool _disposed;
    private bool _isClosing;
    private bool _hasShownOnce;
    private bool _allowRealClose;
    private bool _suppressSearchChanged;
    private bool _categoryPillInitialized;
    private bool _filterPillInitialized;
    private int _lastCategoryIndex;
    private int _renderBatchSeq;
    private bool _suppressDeactivateClose;
    private List<PendingHydration>? _pendingHydrations;
    private int _pendingHydrationSeq;

    public bool IsClosing => _isClosing;
    public event Action? Hidden;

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
        _accentColor = _controller.TryGetWallpaperAccent(_isDark, out var wpAcc)
            ? wpAcc
            : ResolveAccentColor(_isDark);

        Title = Loc.T("widgetLib.modalTitle");
        SidebarTitleText.Text = Loc.T("widgetLib.modalTitle");
        SearchPlaceholder.Text = Loc.T("widgetLib.searchPlaceholder");
        SearchClearBtn.ToolTip = Loc.T("settings.search.clear");
        FilterAllText.Text = Loc.T("widgetLib.cat.all");
        FilterAddedText.Text = Loc.T("widgetLib.added");
        EmptyStateText.Text = Loc.T("flyout.searchNoResults");
        FullWarningText.Text = Loc.T("widgetLib.desktopFull");

        ApplyTheme();
        BuildResetButton();
        BuildCreateButtons();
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

        ContentRendered += (_, _) =>
        {
            _hasShownOnce = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (_disposed || _isClosing || !IsVisible) return;
                PlayOpenAnimation(StartPendingHydration);
            }));
        };
        PreviewKeyDown += HandlePreviewKeyDown;
        Deactivated += (_, _) =>
        {
            if (!_suppressDeactivateClose && IsVisible) RequestClose();
        };
        _controller.WallpaperThemeRefreshed += OnWallpaperThemeRefreshed;
        Closing += (_, e) =>
        {
            if (!_allowRealClose)
            {
                e.Cancel = true;
                RequestClose();
                return;
            }
            _disposed = true;
            _renderBatchSeq++;
            _controller.WallpaperThemeRefreshed -= OnWallpaperThemeRefreshed;
            _warningTimer.Stop();
            SpringMotion.CancelByOwner(this);
        };

        RenderCategories();
        UpdateFilterVisuals(animate: false);
        UpdateActiveCounts(GetActiveWidgetSet().Count);
        HeadingText.Text = Loc.T("widgetLib.cat.all");
    }

    internal void ShowGallery()
    {
        if (_disposed) return;
        _isClosing = false;
        _pendingHydrations = null;
        SpringMotion.CancelByOwner(this);
        _warningTimer.Stop();
        FullWarningBadge.Visibility = Visibility.Collapsed;

        var mon = _controller.Monitors.ResolvePopupMonitor(_controller.PinnedStore.Settings.PopupsFollowCursorMonitor);
        Left = mon.DipLeft + Math.Max(0, (mon.DipWidth - Width) / 2.0);
        Top = mon.DipTop + Math.Max(0, (mon.DipHeight - Height) / 2.0);

        FlowDirection = Loc.IsRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
        _isDark = ResolveDarkTheme();
        _accentColor = _controller.TryGetWallpaperAccent(_isDark, out var wpAcc)
            ? wpAcc
            : ResolveAccentColor(_isDark);

        Title = Loc.T("widgetLib.modalTitle");
        SidebarTitleText.Text = Loc.T("widgetLib.modalTitle");
        SearchPlaceholder.Text = Loc.T("widgetLib.searchPlaceholder");
        SearchClearBtn.ToolTip = Loc.T("settings.search.clear");
        FilterAllText.Text = Loc.T("widgetLib.cat.all");
        FilterAddedText.Text = Loc.T("widgetLib.added");
        EmptyStateText.Text = Loc.T("flyout.searchNoResults");
        FullWarningText.Text = Loc.T("widgetLib.desktopFull");

        ApplyTheme();
        BuildResetButton();
        BuildCreateButtons();
        BuildCloseButton();

        if (!string.IsNullOrEmpty(SearchBox.Text))
        {
            _suppressSearchChanged = true;
            SearchBox.Text = string.Empty;
            SearchPlaceholder.Visibility = Visibility.Visible;
            SearchClearBtn.Visibility = Visibility.Collapsed;
            _suppressSearchChanged = false;
        }

        ShowcaseScroll.ScrollToTop();
        RenderCategories();
        UpdateFilterVisuals(animate: false);
        RenderWidgets(animateSlideDir: 0, deferHydration: true);

        GalleryFrame.Opacity = 0.0;
        GalleryScale.ScaleX = 0.93;
        GalleryScale.ScaleY = 0.93;
        GallerySlide.Y = 14.0;

        if (!_hasShownOnce)
        {
            Show();
            Activate();
        }
        else
        {
            Show();
            Activate();
            UpdateLayout();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (_disposed || _isClosing || !IsVisible) return;
                PlayOpenAnimation(StartPendingHydration);
            }));
        }
    }

    internal void ForceCloseForShutdown()
    {
        _allowRealClose = true;
        try { Close(); } catch { }
    }

    private void PlayOpenAnimation(Action? onComplete = null)
    {
        GalleryFrame.RenderTransformOrigin = new Point(0.5, 0.5);
        bool completed = false;
        void Finish()
        {
            if (completed) return;
            completed = true;
            onComplete?.Invoke();
        }

        SpringMotion.AnimateFrom(this, "gal.scale", 0.93, 1.0, SpringPreset.SmoothPanelOpen with { Precision = 0.0015 }, v =>
        {
            GalleryScale.ScaleX = v;
            GalleryScale.ScaleY = v;
        });
        SpringMotion.AnimateFrom(this, "gal.y", 14.0, 0.0, SpringPreset.SmoothPanelOpen, v => GallerySlide.Y = v);
        SpringMotion.AnimateFrom(this, "gal.op", 0.0, 1.0, SpringPreset.SmoothFadeIn, v => GalleryFrame.Opacity = Math.Clamp(v, 0.0, 1.0), Finish);
    }

    internal void RequestClose()
    {
        if (_isClosing || _disposed || !IsVisible) return;
        _isClosing = true;
        _renderBatchSeq++;
        _pendingHydrations = null;
        _warningTimer.Stop();

        SpringMotion.Animate(this, "gal.scale", GalleryScale.ScaleX, 0.96, SpringPreset.SmoothPanelRetreat with { Precision = 0.002 }, v =>
        {
            GalleryScale.ScaleX = v;
            GalleryScale.ScaleY = v;
        });
        SpringMotion.Animate(this, "gal.y", GallerySlide.Y, 10.0, SpringPreset.SmoothPanelRetreat, v => GallerySlide.Y = v);
        SpringMotion.Animate(this, "gal.op", GalleryFrame.Opacity, 0.0, SpringPreset.SmoothFadeOut, v => GalleryFrame.Opacity = Math.Clamp(v, 0.0, 1.0), () =>
        {
            if (_disposed) return;
            if (_allowRealClose)
            {
                Close();
            }
            else
            {
                _isClosing = false;
                Hide();
                Hidden?.Invoke();
            }
        });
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
        if (_suppressSearchChanged) return;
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

    private void BuildCreateButtons()
    {
        var fg = new SolidColorBrush(_isDark ? Color.FromRgb(10, 18, 26) : Colors.White);
        var bg = new SolidColorBrush(_accentColor);
        var hover = new SolidColorBrush(Color.FromRgb(
            (byte)Math.Clamp(_accentColor.R + (_isDark ? 16 : -14), 0, 255),
            (byte)Math.Clamp(_accentColor.G + (_isDark ? 14 : -14), 0, 255),
            (byte)Math.Clamp(_accentColor.B + (_isDark ? 10 : -14), 0, 255)));

        FrameworkElement MakeContent()
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(WidgetVisualHelper.MakeFluentGlyph("\uE710", 10.5, fg));
            sp.Children.Add(new TextBlock
            {
                Text = Loc.T("customWidget.createBtn"),
                FontFamily = UiFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = fg,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            return sp;
        }

        CreateCustomHost.Child = WidgetVisualHelper.CreatePlainButton(
            MakeContent(),
            () => OpenCustomWidgetStudio(null),
            bg: bg,
            hoverBg: hover,
            radius: new CornerRadius(10),
            height: 32,
            padding: new Thickness(12, 0, 13, 0));

        EmptyCreateHost.Child = WidgetVisualHelper.CreatePlainButton(
            MakeContent(),
            () => OpenCustomWidgetStudio(null),
            bg: bg,
            hoverBg: hover,
            radius: new CornerRadius(10),
            height: 34,
            padding: new Thickness(16, 0, 16, 0));
    }

    private void OpenCustomWidgetStudio(CustomWidgetDefinition? existing)
    {
        if (_disposed || _isClosing) return;
        _suppressDeactivateClose = true;
        var studio = new CustomWidgetStudioWindow(_controller, existing);
        studio.Closed += (_, _) =>
        {
            _suppressDeactivateClose = false;
            if (_disposed || _isClosing) return;
            Activate();
            InvalidateCustomThumbnails();
            RenderCategories();
            RenderWidgets(animateSlideDir: 0, deferHydration: false);
        };
        studio.Show();
        studio.Activate();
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
                ? WidgetLayoutEngine.AllCatalog.Count
                : WidgetLayoutEngine.AllCatalog.Count(w => w.Category == catId);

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
        CountBadgeText.Text = $"{activeCount} / {WidgetLayoutEngine.AllCatalog.Count}";
    }

    private string GetThumbEpoch(WidgetMeta meta)
    {
        if (meta.IsCustom) return $"c:{_customRevision}|{Loc.CurrentCode}";
        var s = _controller.PinnedStore.Settings;
        string mediaTitle = _controller.MediaSession.Current.HasMedia ? (_controller.MediaSession.Current.Title ?? "") : "";
        int photoCount = _controller.CachedWidgetPhotos?.Count ?? 0;
        return $"{Loc.CurrentCode}|{s.WeatherUnit}|{photoCount}|{mediaTitle}|{DateTime.Today:yyyyMMdd}";
    }

    private BitmapSource? RenderWidgetThumbnail(WidgetMeta meta, string epoch)
    {
        if (ThumbCache.TryGetValue(meta.Id, out var existing) && existing.Epoch == epoch)
        {
            return existing.Bitmap;
        }

        IWidgetView? view = null;
        try
        {
            view = WidgetFactory.Create(meta.Id, _controller, isPreview: true);
            double totalW = meta.Width + ThumbPadX * 2;
            double totalH = meta.Height + ThumbPadTop + ThumbPadBottom;

            view.Root.HorizontalAlignment = HorizontalAlignment.Left;
            view.Root.VerticalAlignment = VerticalAlignment.Top;
            view.Root.Margin = new Thickness(ThumbPadX, ThumbPadTop, ThumbPadX, ThumbPadBottom);

            var host = new Grid
            {
                Width = totalW,
                Height = totalH,
                Background = Brushes.Transparent,
            };
            host.Children.Add(view.Root);

            var size = new System.Windows.Size(totalW, totalH);
            host.Measure(size);
            host.Arrange(new Rect(size));
            host.UpdateLayout();

            int pixW = Math.Max(1, (int)Math.Ceiling(totalW * ThumbDpiScale));
            int pixH = Math.Max(1, (int)Math.Ceiling(totalH * ThumbDpiScale));
            var rtb = new RenderTargetBitmap(pixW, pixH, 96.0 * ThumbDpiScale, 96.0 * ThumbDpiScale, PixelFormats.Pbgra32);
            rtb.Render(host);
            rtb.Freeze();

            ThumbCache[meta.Id] = new CachedThumb(rtb, epoch);
            return rtb;
        }
        catch (Exception ex)
        {
            ShellLogger.Error($"RenderWidgetThumbnail failed for '{meta.Id}': {ex.Message}");
            return null;
        }
        finally
        {
            try { view?.Dispose(); } catch { }
        }
    }

    private static System.Windows.Controls.Image CreateThumbImage(BitmapSource bmp, double effScale)
    {
        var img = new System.Windows.Controls.Image
        {
            Source = bmp,
            Stretch = Stretch.Fill,
            Margin = new Thickness(-ThumbPadX * effScale, -ThumbPadTop * effScale, -ThumbPadX * effScale, -ThumbPadBottom * effScale),
            IsHitTestVisible = false,
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        return img;
    }

    private void StartPendingHydration()
    {
        if (_disposed || _isClosing || !IsVisible) return;
        var list = _pendingHydrations;
        int seq = _pendingHydrationSeq;
        _pendingHydrations = null;
        if (list is { Count: > 0 } && seq == _renderBatchSeq)
        {
            HydrateNextBatch(list, 0, seq);
        }
    }

    private void HydrateNextBatch(List<PendingHydration> items, int startIndex, int batchSeq)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            if (_disposed || _isClosing || !IsVisible || batchSeq != _renderBatchSeq) return;
            int end = Math.Min(items.Count, startIndex + 2);
            for (int i = startIndex; i < end; i++)
            {
                var item = items[i];
                var bmp = RenderWidgetThumbnail(item.Meta, item.Epoch);
                if (bmp == null) continue;
                var img = CreateThumbImage(bmp, item.EffScale);
                img.Opacity = 0.0;
                item.Host.Child = img;
                int idxCopy = i;
                SpringMotion.AnimateFrom(this, $"thumb.op.{batchSeq}.{idxCopy}", 0.0, 1.0, SpringPreset.SmoothFadeIn,
                    v => img.Opacity = Math.Clamp(v, 0.0, 1.0));
            }
            if (end < items.Count)
            {
                HydrateNextBatch(items, end, batchSeq);
            }
        }));
    }

    private void RenderWidgets(int animateSlideDir, bool deferHydration = false)
    {
        if (_disposed) return;
        int batchSeq = ++_renderBatchSeq;
        _pendingHydrations = null;
        SmallGrid.Children.Clear();
        WideGrid.Children.Clear();

        var activeSet = GetActiveWidgetSet();
        UpdateActiveCounts(activeSet.Count);

        var catTuple = Categories.FirstOrDefault(c => c.Id == _category);
        HeadingText.Text = Loc.T(string.IsNullOrEmpty(catTuple.Key) ? "widgetLib.modalTitle" : catTuple.Key);

        string query = SearchBox.Text.Trim();
        var filtered = WidgetLayoutEngine.AllCatalog.Where(w =>
        {
            if (_onlyAdded && !activeSet.Contains(w.Id)) return false;
            if (_category != "all" && w.Category != _category) return false;
            if (string.IsNullOrEmpty(query)) return true;
            string t = w.LiteralTitle ?? Loc.T(w.TitleKey);
            string d = w.LiteralDesc ?? Loc.T(w.DescKey);
            return t.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || d.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || w.Id.Contains(query, StringComparison.OrdinalIgnoreCase);
        }).ToList();

        void SyncGridVisibilities()
        {
            bool hasSmall = SmallGrid.Children.Count > 0;
            bool hasWide = WideGrid.Children.Count > 0;
            SmallGrid.Visibility = hasSmall ? Visibility.Visible : Visibility.Collapsed;
            WideGrid.Visibility = hasWide ? Visibility.Visible : Visibility.Collapsed;
            WideGrid.Margin = hasSmall ? new Thickness(0, 14, 0, 0) : new Thickness(0);
        }

        if (filtered.Count == 0)
        {
            SyncGridVisibilities();
            EmptyStatePanel.Visibility = Visibility.Visible;
            bool customEmpty = _category == "custom" && !_onlyAdded && string.IsNullOrEmpty(query);
            EmptyStateGlyph.Text = customEmpty ? "\uE943" : (_onlyAdded && string.IsNullOrEmpty(query) ? "\uE74C" : "\uE721");
            EmptyStateText.Text = customEmpty ? Loc.T("customWidget.emptyTitle") : Loc.T("flyout.searchNoResults");
            EmptyCreateHost.Visibility = customEmpty ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        EmptyStatePanel.Visibility = Visibility.Collapsed;
        EmptyCreateHost.Visibility = Visibility.Collapsed;

        var pending = new List<PendingHydration>();
        foreach (var meta in filtered)
        {
            var card = BuildGalleryCard(meta, activeSet.Contains(meta.Id), pending);
            if (meta.SizeTag == "1×1") SmallGrid.Children.Add(card);
            else WideGrid.Children.Add(card);
        }
        SyncGridVisibilities();

        if (animateSlideDir != 0)
        {
            SpringMotion.AnimateFrom(this, "show.y", animateSlideDir * 12.0, 0.0, SpringPreset.Smooth, v => ShowcaseSlide.Y = v);
            SpringMotion.AnimateFrom(this, "show.op", 0.0, 1.0, SpringPreset.Smooth with { Precision = 0.005 }, v => ShowcaseHost.Opacity = Math.Clamp(v, 0.0, 1.0));
        }

        if (pending.Count > 0)
        {
            if (deferHydration)
            {
                _pendingHydrations = pending;
                _pendingHydrationSeq = batchSeq;
            }
            else
            {
                HydrateNextBatch(pending, 0, batchSeq);
            }
        }
    }

    private FrameworkElement BuildGalleryCard(WidgetMeta meta, bool initialAdded, List<PendingHydration> pendingHydrations)
    {
        bool isAdded = initialAdded;
        bool isHovered = false;

        double effScale = meta.SizeTag == "2×2" ? 0.54 : PreviewScale;
        double scaledW = Math.Round(meta.Width * effScale);
        double scaledH = Math.Round(meta.Height * effScale);
        double cardPadX = 14.0;
        double cardWidth = Math.Max(scaledW + cardPadX * 2, meta.SizeTag == "1×1" ? 196.0 : 300.0);

        string epoch = GetThumbEpoch(meta);
        UIElement slotChild;
        var previewHost = new Border
        {
            Width = scaledW,
            Height = scaledH,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (ThumbCache.TryGetValue(meta.Id, out var cached) && cached.Epoch == epoch)
        {
            slotChild = CreateThumbImage(cached.Bitmap, effScale);
        }
        else
        {
            slotChild = new Border
            {
                CornerRadius = new CornerRadius(Math.Round(26 * effScale)),
                Background = new SolidColorBrush(_isDark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0)),
            };
            pendingHydrations.Add(new PendingHydration(meta, previewHost, effScale, epoch));
        }
        previewHost.Child = slotChild;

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
            Text = meta.LiteralTitle ?? Loc.T(meta.TitleKey),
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

        string descStr = meta.LiteralDesc ?? Loc.T(meta.DescKey);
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

        StackPanel? customActions = null;
        if (meta.IsCustom)
        {
            customActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(8, 8, 0, 0),
                Opacity = 0.0,
            };

            string capturedId = meta.Id;
            var editBtn = WidgetVisualHelper.CreatePlainButton(
                WidgetVisualHelper.MakeFluentGlyph("\uE70F", 10.0, Brushes.White),
                () =>
                {
                    if (_controller.CustomWidgets.TryGet(capturedId, out var def))
                        OpenCustomWidgetStudio(def);
                },
                bg: new SolidColorBrush(Color.FromArgb(200, 30, 34, 46)),
                hoverBg: new SolidColorBrush(_accentColor),
                radius: new CornerRadius(12),
                width: 24,
                height: 24,
                toolTip: Loc.T("customWidget.editBtn"));
            editBtn.Margin = new Thickness(0, 0, 4, 0);

            var delBtn = WidgetVisualHelper.CreatePlainButton(
                WidgetVisualHelper.MakeFluentGlyph("\uE74D", 10.0, Brushes.White),
                () =>
                {
                    _controller.DeleteCustomWidget(capturedId);
                    InvalidateCustomThumbnails();
                    RenderCategories();
                    RenderWidgets(animateSlideDir: 0, deferHydration: false);
                },
                bg: new SolidColorBrush(Color.FromArgb(200, 30, 34, 46)),
                hoverBg: new SolidColorBrush(Color.FromRgb(244, 63, 94)),
                radius: new CornerRadius(12),
                width: 24,
                height: 24,
                toolTip: Loc.T("customWidget.deleteBtn"));

            customActions.Children.Add(editBtn);
            customActions.Children.Add(delBtn);
            cardGrid.Children.Add(customActions);
        }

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

            if (customActions != null)
            {
                customActions.Opacity = isHovered ? 1.0 : 0.0;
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
            if (customActions != null
                && e.OriginalSource is DependencyObject src
                && IsVisualDescendantOf(src, customActions))
            {
                return;
            }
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

    private void OnWallpaperThemeRefreshed()
    {
        if (_disposed) return;
        _isDark = ResolveDarkTheme();
        _accentColor = _controller.TryGetWallpaperAccent(_isDark, out var wpAcc)
            ? wpAcc
            : ResolveAccentColor(_isDark);
        ApplyTheme();
        RenderCategories();
        RenderWidgets(animateSlideDir: 0, deferHydration: false);
    }

    private void ApplyTheme()
    {
        var wp = _controller.GetActiveWallpaperPalette();
        if (_controller.TryGetWallpaperShellGradient(_isDark, out var wpGrad))
        {
            GalleryShell.Background = wpGrad;
        }
        else
        {
            var fallback = new LinearGradientBrush(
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
            fallback.Freeze();
            GalleryShell.Background = fallback;
        }

        if (_isDark)
        {
            GalleryShadow.Background = new SolidColorBrush(wp?.GlassFooterDark ?? Color.FromArgb(242, 20, 21, 26));
            GalleryShell.BorderBrush = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255));
            GalleryShadowEffect.Opacity = 0.56;
            GlassSheenOverlay.Opacity = 1.0;

            SidebarPane.Background = new SolidColorBrush(wp != null
                ? Color.FromArgb(176, wp.GlassFooterDark.R, wp.GlassFooterDark.G, wp.GlassFooterDark.B)
                : Color.FromArgb(168, 14, 15, 20));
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
            GalleryShadow.Background = new SolidColorBrush(wp?.GlassFooterLight ?? Color.FromArgb(246, 243, 244, 247));
            GalleryShell.BorderBrush = new SolidColorBrush(Color.FromArgb(30, 0, 0, 0));
            GalleryShadowEffect.Opacity = 0.24;
            GlassSheenOverlay.Opacity = 0.35;

            SidebarPane.Background = new SolidColorBrush(wp != null
                ? Color.FromArgb(215, wp.GlassFooterLight.R, wp.GlassFooterLight.G, wp.GlassFooterLight.B)
                : Color.FromArgb(220, 234, 236, 241));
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

    private bool ResolveDarkTheme() => _controller.ResolveEffectiveDarkTheme();

    private static bool IsVisualDescendantOf(DependencyObject? node, DependencyObject ancestor)
    {
        var cur = node;
        while (cur != null)
        {
            if (ReferenceEquals(cur, ancestor)) return true;
            cur = cur is Visual || cur is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(cur)
                : LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    private static Color ResolveAccentColor(bool isDark) =>
        isDark ? Color.FromRgb(96, 205, 255) : Color.FromRgb(0, 103, 192);

    private SolidColorBrush PrimaryBrush() =>
        new(_isDark ? Color.FromArgb(245, 255, 255, 255) : Color.FromArgb(238, 22, 24, 28));

    private SolidColorBrush SecondaryBrush() =>
        new(_isDark ? Color.FromArgb(182, 255, 255, 255) : Color.FromArgb(172, 30, 34, 42));

    private SolidColorBrush MutedBrush() =>
        new(_isDark ? Color.FromArgb(138, 255, 255, 255) : Color.FromArgb(130, 42, 46, 56));

    private SolidColorBrush TertiaryBrush() =>
        new(_isDark ? Color.FromArgb(108, 255, 255, 255) : Color.FromArgb(102, 56, 60, 72));
}
