using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SertachUI.Models;
using SertachUI.Services;
using SertachUI.Widgets;
using Brushes = System.Windows.Media.Brushes;
using Colors = System.Windows.Media.Colors;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Panel = System.Windows.Controls.Panel;
using Point = System.Windows.Point;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Windows;

public partial class DesktopSurfaceWindow
{
    private sealed class MountedWidgetEntry
    {
        public string Id { get; init; } = string.Empty;
        public IWidgetView View { get; init; } = null!;
        public Canvas Wrapper { get; init; } = null!;
        public Border ClosePill { get; init; } = null!;
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; init; }
        public double Height { get; init; }
    }

    private readonly Dictionary<string, MountedWidgetEntry> _widgetEntries = new(StringComparer.OrdinalIgnoreCase);
    private List<WidgetLayoutRect> _currentWidgetRects = new();

    // Widget dragging state
    private bool _widgetDragActive;
    private bool _widgetDragMoved;
    private MountedWidgetEntry? _draggingWidget;
    private Point _widgetDragStart;
    private double _widgetOriginX;
    private double _widgetOriginY;
    private Border? _snapGhost;
    private readonly List<Border> _snapGuideLines = new();

    private void OnCustomWidgetReloaded(string? widgetId)
    {
        if (_disposed) return;
        if (widgetId != null) WidgetGalleryWindow.InvalidateThumbnail(widgetId);
        else WidgetGalleryWindow.InvalidateCustomThumbnails();
        if (widgetId != null && _widgetEntries.TryGetValue(widgetId, out var existing))
        {
            WidgetLayerCanvas.Children.Remove(existing.Wrapper);
            existing.View.Dispose();
            _widgetEntries.Remove(widgetId);
        }
        RebuildWidgets();
    }

    private void RebuildWidgets()
    {
        if (_disposed) return;

        bool show = _controller.PinnedStore.Settings.ShowDesktopWidgets;
        var activeIds = show
            ? (_controller.PinnedStore.Settings.ActiveWidgets ?? WidgetLayoutEngine.DefaultActiveWidgets.ToList())
                .Where(id => WidgetLayoutEngine.Map.ContainsKey(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList()
            : new List<string>();

        // Remove unmounted widgets and dispose cleanly
        var keepSet = new HashSet<string>(activeIds, StringComparer.OrdinalIgnoreCase);
        foreach (string id in _widgetEntries.Keys.Where(k => !keepSet.Contains(k)).ToList())
        {
            var entry = _widgetEntries[id];
            WidgetLayerCanvas.Children.Remove(entry.Wrapper);
            entry.View.Dispose();
            _widgetEntries.Remove(id);
        }

        // Mount newly enabled widgets (guard each create so one bad custom widget never blocks the rest)
        foreach (string id in activeIds)
        {
            if (_widgetEntries.ContainsKey(id)) continue;
            var meta = WidgetLayoutEngine.Map[id];
            IWidgetView view;
            try
            {
                view = WidgetFactory.Create(id, _controller, isPreview: false);
            }
            catch (Exception ex)
            {
                ShellLogger.Error($"Failed mounting widget '{id}'", ex);
                continue;
            }

            var wrap = new Canvas { Width = meta.Width, Height = meta.Height, ClipToBounds = false, Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
            Canvas.SetLeft(view.Root, 0);
            Canvas.SetTop(view.Root, 0);
            wrap.Children.Add(view.Root);

            string capturedId = id;
            var closeBtn = WidgetVisualHelper.CreatePlainButton(
                WidgetVisualHelper.MakeFluentGlyph("\uE711", 8.5, WidgetVisualHelper.SolidAlpha(220, 255, 255, 255)),
                () => _controller.HideWidget(capturedId),
                bg: WidgetVisualHelper.Solid("#1F2129"),
                hoverBg: WidgetVisualHelper.Solid("#F43F5E"),
                borderBrush: WidgetVisualHelper.SolidAlpha(46, 255, 255, 255),
                borderThickness: 1,
                radius: new CornerRadius(10),
                width: 20,
                height: 20,
                toolTip: Loc.T("widgetLib.remove"));
            var closePill = new Border
            {
                Width = 20,
                Height = 20,
                Opacity = 0,
                Child = closeBtn,
            };
            Canvas.SetLeft(closePill, -6);
            Canvas.SetTop(closePill, -6);
            Panel.SetZIndex(closePill, 10);
            wrap.Children.Add(closePill);

            var entry = new MountedWidgetEntry
            {
                Id = id,
                View = view,
                Wrapper = wrap,
                ClosePill = closePill,
                Width = meta.Width,
                Height = meta.Height,
            };

            wrap.MouseEnter += (_, _) => { if (!_widgetDragActive) closePill.Opacity = 1; };
            wrap.MouseLeave += (_, _) => closePill.Opacity = 0;
            wrap.MouseLeftButtonDown += (_, e) => OnWidgetMouseDown(entry, e);
            wrap.MouseMove += OnWidgetMouseMove;
            wrap.MouseLeftButtonUp += OnWidgetMouseUp;
            wrap.LostMouseCapture += (_, _) =>
            {
                if (!_widgetDragActive || !ReferenceEquals(_draggingWidget, entry)) return;
                Panel.SetZIndex(entry.Wrapper, 0);
                Canvas.SetLeft(entry.Wrapper, entry.X);
                Canvas.SetTop(entry.Wrapper, entry.Y);
                ClearSnapGuides();
                _widgetDragActive = false;
                _widgetDragMoved = false;
                _draggingWidget = null;
            };
            wrap.MouseRightButtonUp += (_, e) => e.Handled = true; // Don't open empty desktop menu over widgets

            _widgetEntries[id] = entry;
            WidgetLayerCanvas.Children.Add(wrap);
        }

        // Activate / deactivate WeatherService timer based on built-in OR custom weather widgets
        bool needsWeather = _widgetEntries.Values.Any(e =>
            e.Id is "weather" or "weather-forecast" or "sun-moon"
            || (e.View is CustomJsonWidgetView cj && cj.NeedsWeather));
        _controller.Weather.SetActive(needsWeather);

        RebuildWidgetsLayout();
        UpdateWidgetClockTimerState();
    }

    private void RebuildWidgetsLayout()
    {
        if (_disposed) return;
        double vw = ActualWidth > 0 ? ActualWidth : Width;
        double vh = ActualHeight > 0 ? ActualHeight : Height;
        if (vw < 100 || vh < 100) return;

        bool inverted = _controller.PinnedStore.Settings.InvertedLayout;
        var activeIds = _widgetEntries.Keys.ToList();

        var initialIcons = _controller.PinnedStore.Settings.ShowDesktopIcons
            ? WidgetLayoutEngine.ComputeDesktopIconLayout(_controller.DesktopItems.CurrentItems, vw, vh, inverted).Placed
                .Select(p => new LayoutObstacle(p.Left, p.Top, WidgetLayoutEngine.DesktopCellW, WidgetLayoutEngine.DesktopCellH, "icon"))
                .ToList()
            : new List<LayoutObstacle>();

        _currentWidgetRects = WidgetLayoutEngine.ComputeWidgetLayout(
            activeIds,
            _controller.PinnedStore.Settings.WidgetPositions,
            vw,
            vh,
            inverted,
            initialIcons);

        foreach (var rect in _currentWidgetRects)
        {
            if (_widgetEntries.TryGetValue(rect.Id, out var entry))
            {
                entry.X = rect.X;
                entry.Y = rect.Y;
                Canvas.SetLeft(entry.Wrapper, rect.X);
                Canvas.SetTop(entry.Wrapper, rect.Y);
            }
        }
    }

    public bool CanFitWidget(string widgetId)
    {
        double vw = ActualWidth > 0 ? ActualWidth : Width;
        double vh = ActualHeight > 0 ? ActualHeight : Height;
        bool inverted = _controller.PinnedStore.Settings.InvertedLayout;

        var iconObstacles = _controller.PinnedStore.Settings.ShowDesktopIcons
            ? _placedIcons.Select(p => new LayoutObstacle(p.Left, p.Top, WidgetLayoutEngine.DesktopCellW, WidgetLayoutEngine.DesktopCellH, "icon")).ToList()
            : new List<LayoutObstacle>();

        return WidgetLayoutEngine.FindOpenWidgetPosition(widgetId, _currentWidgetRects, vw, vh, inverted, iconObstacles) != null;
    }

    private void OnWidgetMouseDown(MountedWidgetEntry entry, MouseButtonEventArgs e)
    {
        if (WidgetVisualHelper.IsInsideNoDragElement(e.OriginalSource as DependencyObject, entry.Wrapper))
            return;

        e.Handled = true;
        _contextMenuHost.Close();
        _draggingWidget = entry;
        _widgetDragActive = true;
        _widgetDragMoved = false;
        _widgetDragStart = e.GetPosition(RootSurface);
        _widgetOriginX = entry.X;
        _widgetOriginY = entry.Y;
        entry.ClosePill.Opacity = 0;
        entry.Wrapper.CaptureMouse();
    }

    private void OnWidgetMouseMove(object sender, MouseEventArgs e)
    {
        if (!_widgetDragActive || _draggingWidget == null) return;
        var cur = e.GetPosition(RootSurface);
        double dx = cur.X - _widgetDragStart.X;
        double dy = cur.Y - _widgetDragStart.Y;

        if (!_widgetDragMoved)
        {
            if (Math.Sqrt(dx * dx + dy * dy) < 5) return;
            _widgetDragMoved = true;
            Panel.SetZIndex(_draggingWidget.Wrapper, 40);
        }

        double vw = ActualWidth > 0 ? ActualWidth : Width;
        double vh = ActualHeight > 0 ? ActualHeight : Height;
        bool inverted = _controller.PinnedStore.Settings.InvertedLayout;

        var clamped = WidgetLayoutEngine.ClampWidgetPosition(
            _widgetOriginX + dx, _widgetOriginY + dy, _draggingWidget.Width, _draggingWidget.Height, vw, vh, inverted);
        Canvas.SetLeft(_draggingWidget.Wrapper, clamped.X);
        Canvas.SetTop(_draggingWidget.Wrapper, clamped.Y);

        var snap = WidgetLayoutEngine.ResolveSmartWidgetSnap(
            clamped.X, clamped.Y, _draggingWidget.Width, _draggingWidget.Height,
            GetOtherObstacles(_draggingWidget.Id), vw, vh, inverted);
        RenderSnapGuides(snap, _draggingWidget.Width, _draggingWidget.Height);
    }

    private void OnWidgetMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_widgetDragActive || _draggingWidget == null) return;
        var entry = _draggingWidget;
        entry.Wrapper.ReleaseMouseCapture();
        Panel.SetZIndex(entry.Wrapper, 0);
        ClearSnapGuides();

        bool moved = _widgetDragMoved;
        _widgetDragActive = false;
        _widgetDragMoved = false;
        _draggingWidget = null;

        if (moved)
        {
            var cur = e.GetPosition(RootSurface);
            double vw = ActualWidth > 0 ? ActualWidth : Width;
            double vh = ActualHeight > 0 ? ActualHeight : Height;
            bool inverted = _controller.PinnedStore.Settings.InvertedLayout;
            var snap = WidgetLayoutEngine.ResolveSmartWidgetSnap(
                _widgetOriginX + (cur.X - _widgetDragStart.X),
                _widgetOriginY + (cur.Y - _widgetDragStart.Y),
                entry.Width, entry.Height, GetOtherObstacles(entry.Id), vw, vh, inverted);

            if (snap.Valid)
            {
                entry.X = snap.X;
                entry.Y = snap.Y;
                _controller.MoveWidget(entry.Id, snap.X, snap.Y);
            }
            else
            {
                Canvas.SetLeft(entry.Wrapper, entry.X);
                Canvas.SetTop(entry.Wrapper, entry.Y);
            }
            RebuildWidgetsLayout();
            RebuildIconsLayout();
        }
    }

    private List<LayoutObstacle> GetOtherObstacles(string excludeId)
    {
        var list = new List<LayoutObstacle>();
        foreach (var r in _currentWidgetRects)
        {
            if (!string.Equals(r.Id, excludeId, StringComparison.OrdinalIgnoreCase))
                list.Add(new LayoutObstacle(r.X, r.Y, r.Width, r.Height, "widget"));
        }
        if (_controller.PinnedStore.Settings.ShowDesktopIcons)
        {
            foreach (var p in _placedIcons)
                list.Add(new LayoutObstacle(p.Left, p.Top, WidgetLayoutEngine.DesktopCellW, WidgetLayoutEngine.DesktopCellH, "icon"));
        }
        return list;
    }

    private void RenderSnapGuides(SmartSnapResult snap, double w, double h)
    {
        if (_snapGhost == null)
        {
            _snapGhost = new Border
            {
                CornerRadius = new CornerRadius(26),
                BorderThickness = new Thickness(1.2),
                IsHitTestVisible = false,
            };
            OverlayCanvas.Children.Add(_snapGhost);
        }
        _snapGhost.Width = w;
        _snapGhost.Height = h;
        _snapGhost.BorderBrush = snap.Valid ? WidgetVisualHelper.SolidAlpha(115, 255, 255, 255) : WidgetVisualHelper.SolidAlpha(190, 251, 113, 133);
        _snapGhost.Background = snap.Valid ? WidgetVisualHelper.SolidAlpha(26, 255, 255, 255) : WidgetVisualHelper.SolidAlpha(36, 244, 63, 94);
        Canvas.SetLeft(_snapGhost, snap.X);
        Canvas.SetTop(_snapGhost, snap.Y);
        _snapGhost.Visibility = Visibility.Visible;

        foreach (var ln in _snapGuideLines) OverlayCanvas.Children.Remove(ln);
        _snapGuideLines.Clear();

        foreach (var g in snap.Guides)
        {
            var bar = new Border
            {
                Background = WidgetVisualHelper.SolidAlpha(142, 255, 255, 255),
                Width = g.Axis == "x" ? 1 : Math.Max(1, g.End - g.Start),
                Height = g.Axis == "y" ? 1 : Math.Max(1, g.End - g.Start),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(bar, g.Axis == "x" ? g.Pos : g.Start);
            Canvas.SetTop(bar, g.Axis == "y" ? g.Pos : g.Start);
            OverlayCanvas.Children.Add(bar);
            _snapGuideLines.Add(bar);
        }
    }

    private void ClearSnapGuides()
    {
        if (_snapGhost != null) _snapGhost.Visibility = Visibility.Collapsed;
        foreach (var ln in _snapGuideLines) OverlayCanvas.Children.Remove(ln);
        _snapGuideLines.Clear();
    }

    private DateTime _lastWidgetDate = DateTime.Today;

    private void NotifyWidgetsIfDateChanged()
    {
        var today = DateTime.Today;
        if (today == _lastWidgetDate) return;
        _lastWidgetDate = today;
        foreach (var entry in _widgetEntries.Values)
        {
            entry.View.OnLocaleOrSettingsUpdated();
        }
    }

    private void OnWidgetClockTick(object? sender, EventArgs e)
    {
        if (_disposed || _fullscreenPaused) return;
        var now = DateTime.Now;
        NotifyWidgetsIfDateChanged();
        foreach (var entry in _widgetEntries.Values)
        {
            if (entry.View.NeedsSecondTick) entry.View.TickClock(now);
        }
    }

    private void UpdateWidgetClockTimerState()
    {
        bool anyNeedsTick = !_fullscreenPaused && _widgetEntries.Values.Any(e => e.View.NeedsSecondTick);
        if (anyNeedsTick)
        {
            if (!_widgetClockTimer.IsEnabled) _widgetClockTimer.Start();
        }
        else
        {
            _widgetClockTimer.Stop();
        }
    }

    private void DisposeAllWidgets()
    {
        foreach (var entry in _widgetEntries.Values)
        {
            try { entry.View.Dispose(); } catch { }
        }
        _widgetEntries.Clear();
        WidgetLayerCanvas.Children.Clear();
    }
}
