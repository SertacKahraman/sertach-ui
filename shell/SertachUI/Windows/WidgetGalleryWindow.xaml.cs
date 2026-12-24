using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SertachUI.Native;
using SertachUI.Services;
using SertachUI.Widgets;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Windows;

public partial class WidgetGalleryWindow : Window
{
    private const double PreviewScale = 0.76;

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
    private bool _disposed;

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
            FullWarningBadge.Visibility = Visibility.Collapsed;
        };

        var mon = MonitorService.GetTargetMonitor();
        Left = mon.DipLeft + Math.Max(0, (mon.DipWidth - Width) / 2.0);
        Top = mon.DipTop + Math.Max(0, (mon.DipHeight - Height) / 2.0);

        SearchPlaceholder.Text = Loc.T("widgetLib.searchPlaceholder");
        FullWarningText.Text = Loc.T("widgetLib.desktopFull");

        var resetContent = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        resetContent.Children.Add(WidgetVisualHelper.MakeFluentGlyph("\uE72C", 11, WidgetVisualHelper.SolidAlpha(192, 255, 255, 255)));
        resetContent.Children.Add(new TextBlock
        {
            Text = Loc.T("widgetLib.resetBtn"),
            FontFamily = WidgetVisualHelper.UiFont,
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            Foreground = WidgetVisualHelper.SolidAlpha(192, 255, 255, 255),
            Margin = new Thickness(6, 0, 0, 0),
        });
        var resetBtn = WidgetVisualHelper.CreatePlainButton(
            resetContent,
            () => _controller.ResetWidgetPositions(),
            bg: WidgetVisualHelper.SolidAlpha(18, 255, 255, 255),
            hoverBg: WidgetVisualHelper.SolidAlpha(32, 255, 255, 255),
            borderBrush: WidgetVisualHelper.SolidAlpha(20, 255, 255, 255),
            borderThickness: 1,
            radius: new CornerRadius(9),
            height: 32);
        resetBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        ResetHost.Child = resetBtn;

        CloseBtnHost.Child = WidgetVisualHelper.CreatePlainButton(
            WidgetVisualHelper.MakeFluentGlyph("\uE711", 10.5, WidgetVisualHelper.SolidAlpha(192, 255, 255, 255)),
            Close,
            bg: WidgetVisualHelper.SolidAlpha(22, 255, 255, 255),
            hoverBg: WidgetVisualHelper.SolidAlpha(42, 255, 255, 255),
            radius: new CornerRadius(14),
            width: 28,
            height: 28,
            toolTip: Loc.T("common.close"));

        SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            Win32Native.SetTransparentSurface(hwnd, acrylic: false, 0);
            var src = HwndSource.FromHwnd(hwnd);
            if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
            long ex = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
            Win32Native.SetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(ex | Win32Native.WS_EX_TOOLWINDOW));
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
        Deactivated += (_, _) => Close();
        Closing += (_, _) =>
        {
            _disposed = true;
            _warningTimer.Stop();
            DisposePreviews();
        };

        RenderCategories();
        RenderWidgets();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        RenderWidgets();
    }

    private void RenderCategories()
    {
        CategoryList.Children.Clear();
        foreach (var cat in Categories)
        {
            string catId = cat.Id;
            bool selected = string.Equals(_category, catId, StringComparison.OrdinalIgnoreCase);
            int count = catId == "all"
                ? WidgetLayoutEngine.Catalog.Length
                : WidgetLayoutEngine.Catalog.Count(w => w.Category == catId);

            var row = new Grid();
            var lt = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            lt.Children.Add(WidgetVisualHelper.MakeFluentGlyph(cat.Glyph, 12, selected ? Brushes.White : WidgetVisualHelper.SolidAlpha(170, 255, 255, 255)));
            lt.Children.Add(new TextBlock
            {
                Text = Loc.T(cat.Key),
                FontFamily = WidgetVisualHelper.UiFont,
                FontSize = 11.8,
                FontWeight = FontWeights.Medium,
                Foreground = selected ? Brushes.White : WidgetVisualHelper.SolidAlpha(170, 255, 255, 255),
                Margin = new Thickness(8, 0, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 115,
            });
            row.Children.Add(lt);
            row.Children.Add(new TextBlock
            {
                Text = count.ToString(),
                FontFamily = WidgetVisualHelper.UiFont,
                FontSize = 10.5,
                Foreground = WidgetVisualHelper.SolidAlpha(108, 255, 255, 255),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var btn = WidgetVisualHelper.CreatePlainButton(
                row,
                () =>
                {
                    _category = catId;
                    RenderCategories();
                    RenderWidgets();
                },
                bg: selected ? WidgetVisualHelper.SolidAlpha(36, 255, 255, 255) : Brushes.Transparent,
                hoverBg: selected ? WidgetVisualHelper.SolidAlpha(36, 255, 255, 255) : WidgetVisualHelper.SolidAlpha(18, 255, 255, 255),
                radius: new CornerRadius(9),
                padding: new Thickness(10, 8, 10, 8));
            btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            btn.Margin = new Thickness(0, 0, 0, 2);
            CategoryList.Children.Add(btn);
        }
    }

    private void RenderWidgets()
    {
        if (_disposed) return;
        DisposePreviews();
        SmallGrid.Children.Clear();
        WideGrid.Children.Clear();

        var activeSet = new HashSet<string>(
            _controller.PinnedStore.Settings.ActiveWidgets ?? WidgetLayoutEngine.DefaultActiveWidgets.ToList(),
            StringComparer.OrdinalIgnoreCase);

        var catTuple = Categories.FirstOrDefault(c => c.Id == _category);
        HeadingText.Text = Loc.T(string.IsNullOrEmpty(catTuple.Key) ? "widgetLib.modalTitle" : catTuple.Key);
        CountBadgeText.Text = $"{activeSet.Count} / {WidgetLayoutEngine.Catalog.Length}";

        string query = SearchBox.Text.Trim();
        var filtered = WidgetLayoutEngine.Catalog.Where(w =>
        {
            if (_category != "all" && w.Category != _category) return false;
            if (string.IsNullOrEmpty(query)) return true;
            return Loc.T(w.TitleKey).Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || w.Id.Contains(query, StringComparison.OrdinalIgnoreCase);
        }).ToList();

        foreach (var meta in filtered)
        {
            var card = BuildGalleryCard(meta, activeSet.Contains(meta.Id));
            if (meta.SizeTag == "1×1") SmallGrid.Children.Add(card);
            else WideGrid.Children.Add(card);
        }
    }

    private FrameworkElement BuildGalleryCard(WidgetMeta meta, bool isAdded)
    {
        var view = WidgetFactory.Create(meta.Id, _controller, isPreview: true);
        _previews.Add(view);

        double scaledW = Math.Round(meta.Width * PreviewScale);
        double scaledH = Math.Round(meta.Height * PreviewScale);

        var previewHost = new Border
        {
            Width = scaledW,
            Height = scaledH,
            IsHitTestVisible = false,
            Child = new Viewbox
            {
                Width = scaledW,
                Height = scaledH,
                Stretch = Stretch.Uniform,
                Child = view.Root,
            },
        };

        var badgeGlyph = WidgetVisualHelper.MakeFluentGlyph(
            isAdded ? "\uE73E" : "\uE710",
            10,
            isAdded ? WidgetVisualHelper.Solid("#09090B") : WidgetVisualHelper.Solid("#09090B"));
        var badge = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Background = isAdded ? WidgetVisualHelper.Solid("#30D158") : Brushes.White,
            BorderBrush = WidgetVisualHelper.Solid("#16171C"),
            BorderThickness = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -6, -6, 0),
            Opacity = isAdded ? 1 : 0,
            Child = badgeGlyph,
        };

        var stage = new Grid { Width = scaledW, Height = scaledH };
        stage.Children.Add(previewHost);
        stage.Children.Add(badge);

        var title = new TextBlock
        {
            Text = Loc.T(meta.TitleKey),
            FontFamily = WidgetVisualHelper.UiFont,
            FontSize = 11.2,
            FontWeight = FontWeights.Medium,
            Foreground = WidgetVisualHelper.SolidAlpha(210, 255, 255, 255),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = scaledW + 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0),
        };

        var col = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(meta.SizeTag == "1×1" ? 13 : 16, 6, meta.SizeTag == "1×1" ? 13 : 16, 12),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
        };
        col.Children.Add(stage);
        col.Children.Add(title);

        col.MouseEnter += (_, _) =>
        {
            stage.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
            stage.RenderTransform = new ScaleTransform(1.04, 1.04);
            badge.Opacity = 1;
            if (isAdded)
            {
                badge.Background = WidgetVisualHelper.Solid("#F43F5E");
                badgeGlyph.Text = "\uE711";
                badgeGlyph.Foreground = Brushes.White;
            }
            title.Foreground = Brushes.White;
        };
        col.MouseLeave += (_, _) =>
        {
            stage.RenderTransform = Transform.Identity;
            badge.Opacity = isAdded ? 1 : 0;
            if (isAdded)
            {
                badge.Background = WidgetVisualHelper.Solid("#30D158");
                badgeGlyph.Text = "\uE73E";
                badgeGlyph.Foreground = WidgetVisualHelper.Solid("#09090B");
            }
            title.Foreground = WidgetVisualHelper.SolidAlpha(210, 255, 255, 255);
        };
        col.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (!isAdded && !_canFitWidget(meta.Id))
            {
                FullWarningBadge.Visibility = Visibility.Visible;
                _warningTimer.Stop();
                _warningTimer.Start();
                return;
            }
            FullWarningBadge.Visibility = Visibility.Collapsed;
            _controller.ToggleWidgetActive(meta.Id);
            RenderWidgets();
        };

        return col;
    }

    private void DisposePreviews()
    {
        foreach (var p in _previews)
        {
            try { p.Dispose(); } catch { }
        }
        _previews.Clear();
    }
}
