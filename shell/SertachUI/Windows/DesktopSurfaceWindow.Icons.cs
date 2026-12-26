using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using SertachUI.Models;
using SertachUI.Services;
using SertachUI.Widgets;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using Point = System.Windows.Point;
using TextBox = System.Windows.Controls.TextBox;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Windows;

public partial class DesktopSurfaceWindow
{
    private const double IconDragThreshold = 5.0;

    private static readonly DropShadowEffect IconPlateShadow = WidgetVisualHelper.Freeze(new DropShadowEffect
    {
        Color = Colors.Black,
        BlurRadius = 10,
        ShadowDepth = 4,
        Opacity = 0.34,
        RenderingBias = RenderingBias.Performance,
    });

    private static readonly DropShadowEffect IconLabelShadow = WidgetVisualHelper.Freeze(new DropShadowEffect
    {
        Color = Colors.Black,
        BlurRadius = 5,
        ShadowDepth = 1.5,
        Opacity = 0.92,
        RenderingBias = RenderingBias.Performance,
    });

    private readonly HashSet<string> _selectedIconIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _outboundDragIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Border> _iconVisuals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Border> _iconPlates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Border> _iconLabels = new(StringComparer.Ordinal);
    private readonly List<Border> _dropGhosts = new();

    private List<PlacedDesktopItem> _placedIcons = new();
    private List<DesktopItemDto> _overflowItems = new();
    private HashSet<string> _blockedCells = new(StringComparer.Ordinal);
    private string? _renamingIconId;
    private string _lastReportedGrid = string.Empty;

    // Active drag session
    private bool _iconDragActive;
    private bool _iconDragMoved;
    private string? _iconDragAnchorId;
    private Point _iconDragStart;
    private bool _iconDragWasMulti;
    private bool _iconDragCtrl;
    private List<PlacedDesktopItem> _iconDragMembers = new();
    private FrameworkElement? _iconDragCaptureEl;
    private string? _dropTargetFolderId;

    // Overflow pill (+N)
    private Border? _overflowWrap;
    private bool _overflowOpen;

    private void RebuildIconsLayout()
    {
        if (_disposed) return;
        DesktopIconsCanvas.Children.Clear();
        _iconVisuals.Clear();
        _iconPlates.Clear();
        _iconLabels.Clear();
        _dropGhosts.Clear();

        if (!_controller.PinnedStore.Settings.ShowDesktopIcons)
        {
            _placedIcons.Clear();
            _overflowItems.Clear();
            return;
        }

        double vw = ActualWidth > 0 ? ActualWidth : Width;
        double vh = ActualHeight > 0 ? ActualHeight : Height;
        if (vw < 100 || vh < 100) return;

        bool inverted = _controller.PinnedStore.Settings.InvertedLayout;
        var metrics = WidgetLayoutEngine.ComputeDesktopGridMetrics(vw, vh, inverted);
        string gridKey = $"{metrics.MaxCols}x{metrics.MaxRows}";
        if (gridKey != _lastReportedGrid)
        {
            _lastReportedGrid = gridKey;
            _controller.DesktopItems.UpdateGridMetrics(metrics.MaxCols, metrics.MaxRows);
        }

        var layout = WidgetLayoutEngine.ComputeDesktopIconLayout(
            _controller.DesktopItems.CurrentItems, vw, vh, inverted, _currentWidgetRects);
        _placedIcons = layout.Placed;
        _overflowItems = layout.Overflow;
        _blockedCells = layout.BlockedCells;

        foreach (var p in _placedIcons)
        {
            var tile = BuildDesktopIconElement(p);
            Canvas.SetLeft(tile, p.Left);
            Canvas.SetTop(tile, p.Top);
            DesktopIconsCanvas.Children.Add(tile);
            _iconVisuals[p.Item.Id] = tile;
        }

        if (_overflowItems.Count > 0)
        {
            RenderOverflowStack(vw, vh, inverted);
        }
        else
        {
            _overflowOpen = false;
        }
    }

    private Border BuildDesktopIconElement(PlacedDesktopItem placed)
    {
        var item = placed.Item;
        bool isSelected = _selectedIconIds.Contains(item.Id);
        bool isRenaming = _renamingIconId == item.Id;
        bool isOutbound = _outboundDragIds.Contains(item.Id);

        var stack = new StackPanel
        {
            Width = WidgetLayoutEngine.DesktopCellW,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        // Icon Plate
        UIElement glyphEl;
        var bmp = WidgetVisualHelper.DecodeDataUrlToBitmap(item.IconDataUrl, 96);
        if (item.Kind == "image" && bmp != null)
        {
            glyphEl = new Border
            {
                Width = 54,
                Height = 50,
                CornerRadius = new CornerRadius(7),
                BorderBrush = WidgetVisualHelper.SolidAlpha(218, 255, 255, 255),
                BorderThickness = new Thickness(2),
                ClipToBounds = true,
                Child = new Image { Source = bmp, Stretch = Stretch.UniformToFill },
            };
        }
        else if (bmp != null)
        {
            glyphEl = new Image { Source = bmp, Width = 50, Height = 50, Stretch = Stretch.Uniform };
        }
        else if (item.Kind == "folder")
        {
            glyphEl = MakeFallbackFolderGlyph();
        }
        else
        {
            glyphEl = new Border
            {
                Width = 44,
                Height = 48,
                CornerRadius = new CornerRadius(9),
                Background = WidgetVisualHelper.SolidAlpha(235, 255, 255, 255),
                Child = WidgetVisualHelper.MakeFluentGlyph("\uE8A5", 22, WidgetVisualHelper.Solid("#334155")),
            };
        }

        var plate = new Border
        {
            Width = 62,
            Height = 60,
            CornerRadius = new CornerRadius(12),
            Background = isSelected ? WidgetVisualHelper.SolidAlpha(46, 255, 255, 255) : Brushes.Transparent,
            BorderBrush = isSelected ? WidgetVisualHelper.SolidAlpha(82, 255, 255, 255) : Brushes.Transparent,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = glyphEl,
            Effect = IconPlateShadow,
        };
        _iconPlates[item.Id] = plate;
        stack.Children.Add(plate);

        if (isRenaming)
        {
            var box = new TextBox
            {
                Text = item.Name,
                Width = 86,
                Margin = new Thickness(0, 4, 0, 0),
                Padding = new Thickness(5, 1, 5, 1),
                Background = WidgetVisualHelper.Solid("#0A84FF"),
                Foreground = Brushes.White,
                CaretBrush = Brushes.White,
                BorderBrush = WidgetVisualHelper.Solid("#7DD3FC"),
                BorderThickness = new Thickness(1.5),
                FontFamily = WidgetVisualHelper.UiFont,
                FontSize = 11.2,
                FontWeight = FontWeights.Medium,
                TextAlignment = TextAlignment.Center,
            };
            box.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
            box.LostFocus += (_, _) => CommitIconRename(item, box.Text);
            box.KeyDown += (_, e) =>
            {
                e.Handled = true;
                if (e.Key == Key.Enter) CommitIconRename(item, box.Text);
                else if (e.Key == Key.Escape) { _renamingIconId = null; RebuildIconsLayout(); }
            };
            stack.Children.Add(box);
        }
        else
        {
            var lblText = new TextBlock
            {
                Text = item.Name,
                FontFamily = WidgetVisualHelper.UiFont,
                FontSize = 11.2,
                FontWeight = FontWeights.Medium,
                Foreground = Brushes.White,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextAlignment = TextAlignment.Center,
                MaxWidth = 84,
                MaxHeight = 31,
                LineHeight = 14.2,
                Effect = isSelected ? null : IconLabelShadow,
            };
            var lblPill = new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = isSelected ? WidgetVisualHelper.Solid("#0A84FF") : Brushes.Transparent,
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(0, 4, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = lblText,
            };
            _iconLabels[item.Id] = lblPill;
            stack.Children.Add(lblPill);
        }

        var root = new Border
        {
            Width = WidgetLayoutEngine.DesktopCellW,
            Padding = new Thickness(0, 4, 0, 4),
            Background = Brushes.Transparent,
            Opacity = isOutbound ? 0.28 : 1.0,
            Child = stack,
            Cursor = Cursors.Hand,
        };

        root.MouseEnter += (_, _) =>
        {
            if (!_selectedIconIds.Contains(item.Id) && !_iconDragActive)
                plate.Background = WidgetVisualHelper.SolidAlpha(22, 255, 255, 255);
        };
        root.MouseLeave += (_, _) =>
        {
            if (!_selectedIconIds.Contains(item.Id) && !_iconDragActive)
                plate.Background = Brushes.Transparent;
        };

        root.MouseLeftButtonDown += (s, e) => OnIconMouseLeftDown(placed, root, e);
        root.MouseMove += OnIconMouseMove;
        root.MouseLeftButtonUp += OnIconMouseLeftUp;
        root.LostMouseCapture += (_, _) =>
        {
            if (!_iconDragActive || !ReferenceEquals(_iconDragCaptureEl, root)) return;
            _iconDragActive = false;
            _iconDragMoved = false;
            _iconDragCaptureEl = null;
            _dropTargetFolderId = null;
            _outboundDragTimer.Stop();
            ClearDropGhosts();
            _iconDragMembers.Clear();
            RebuildIconsLayout();
        };
        root.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            _contextMenuHost.Close();
            if (!_selectedIconIds.Contains(item.Id))
            {
                _selectedIconIds.Clear();
                _selectedIconIds.Add(item.Id);
                UpdateIconSelectionVisuals();
            }
            var pt = e.GetPosition(RootSurface);
            bool canPin = _controller.PinnedStore.CanPinFilePath(item.Path);
            bool isPinned = canPin && _controller.PinnedStore.IsFilePathPinned(item.Path);
            var dto = _controller.ShellContextMenu.BuildMenuForDesktopItem(item.Path, pt.X, pt.Y, canPin, isPinned);
            if (dto != null) _contextMenuHost.Show(dto, IsContextMenuLightTheme());
        };

        return root;
    }

    private static UIElement MakeFallbackFolderGlyph()
    {
        var cv = new Canvas { Width = 54, Height = 46 };
        cv.Children.Add(WidgetVisualHelper.MakeVectorPath(
            "M4,9 C4,6 6.5,3.5 9.5,3.5 H19.5 C21.2,3.5 22.8,4.3 23.8,5.6 L26,8 H46.5 C49.5,8 52,10.5 52,13.5 V39 C52,42 49.5,44.5 46.5,44.5 H9.5 C6.5,44.5 4,42 4,39 Z",
            WidgetVisualHelper.MakeAngleGradient(180, (0, "#65C3FA"), (1, "#3B9AEF"))));
        var front = new Border
        {
            Width = 50,
            Height = 32,
            CornerRadius = new CornerRadius(6),
            Background = WidgetVisualHelper.MakeAngleGradient(180, (0, "#89D6FF"), (0.45, "#5BBBF8"), (1, "#3294EC")),
            BorderBrush = WidgetVisualHelper.SolidAlpha(122, 255, 255, 255),
            BorderThickness = new Thickness(0, 1, 0, 0),
        };
        Canvas.SetLeft(front, 2);
        Canvas.SetTop(front, 12);
        cv.Children.Add(front);
        return cv;
    }

    private void CommitIconRename(DesktopItemDto item, string draft)
    {
        string trimmed = draft.Trim();
        _renamingIconId = null;
        if (!string.IsNullOrEmpty(trimmed) && !string.Equals(trimmed, item.Name, StringComparison.Ordinal))
        {
            _controller.DesktopItems.RenameItem(item.Path, trimmed);
        }
        else
        {
            RebuildIconsLayout();
        }
    }

    private void OnIconMouseLeftDown(PlacedDesktopItem placed, Border el, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _contextMenuHost.Close();
        if (_renamingIconId == placed.Item.Id) return;

        if (e.ClickCount == 2)
        {
            _controller.DesktopItems.OpenItem(placed.Item.Path);
            return;
        }

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool wasMulti = _selectedIconIds.Contains(placed.Item.Id) && _selectedIconIds.Count > 1;
        if (ctrl)
        {
            if (!_selectedIconIds.Remove(placed.Item.Id)) _selectedIconIds.Add(placed.Item.Id);
            UpdateIconSelectionVisuals();
            if (!_selectedIconIds.Contains(placed.Item.Id)) return;
        }
        else if (!wasMulti)
        {
            _selectedIconIds.Clear();
            _selectedIconIds.Add(placed.Item.Id);
            UpdateIconSelectionVisuals();
        }

        _iconDragMembers = _placedIcons.Where(p => _selectedIconIds.Contains(p.Item.Id)).ToList();
        if (_iconDragMembers.Count == 0) return;

        _iconDragActive = true;
        _iconDragMoved = false;
        _iconDragAnchorId = placed.Item.Id;
        _iconDragStart = e.GetPosition(RootSurface);
        _iconDragWasMulti = wasMulti;
        _iconDragCtrl = ctrl;
        _iconDragCaptureEl = el;
        _dropTargetFolderId = null;
        el.CaptureMouse();
    }

    private void OnIconMouseMove(object sender, MouseEventArgs e)
    {
        if (!_iconDragActive || _iconDragMembers.Count == 0) return;
        var ptr = e.GetPosition(RootSurface);
        double dx = ptr.X - _iconDragStart.X;
        double dy = ptr.Y - _iconDragStart.Y;

        if (!_iconDragMoved)
        {
            if (Math.Sqrt(dx * dx + dy * dy) < IconDragThreshold) return;
            _iconDragMoved = true;
            var paths = _iconDragMembers.Where(m => m.Item.Kind != "recycle-bin").Select(m => m.Item.Path).ToList();
            if (paths.Count > 0) BeginTrackInternalDrag(paths);
        }

        foreach (var m in _iconDragMembers)
        {
            if (_iconVisuals.TryGetValue(m.Item.Id, out var vis))
            {
                Canvas.SetLeft(vis, m.Left + dx);
                Canvas.SetTop(vis, m.Top + dy);
                Panel.SetZIndex(vis, 40);
                vis.Opacity = 0.9;
            }
        }

        UpdateIconDropPreview(dx, dy, ptr);
    }

    private void OnIconMouseLeftUp(object sender, MouseButtonEventArgs e)
    {
        if (!_iconDragActive) return;
        var ptr = e.GetPosition(RootSurface);
        double dx = ptr.X - _iconDragStart.X;
        double dy = ptr.Y - _iconDragStart.Y;

        _iconDragCaptureEl?.ReleaseMouseCapture();
        _iconDragCaptureEl = null;
        _iconDragActive = false;
        ClearDropGhosts();
        StopTrackInternalDrag();

        if (_iconDragMoved)
        {
            var (moves, folderTarget, maxCols, maxRows) = ComputeIconDropTargets(dx, dy, ptr);
            if (folderTarget != null)
            {
                var droppable = _iconDragMembers.Where(m => m.Item.Kind != "recycle-bin").Select(m => m.Item.Path).ToList();
                if (droppable.Count > 0)
                {
                    bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
                    bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                    bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
                    _controller.DesktopItems.HandleExternalFileDrop(droppable, 0, 0, null, null, folderTarget.Item.Path, ctrl, shift, alt);
                    if (!ctrl && !alt) _selectedIconIds.Clear();
                }
            }
            else if (moves.Count > 0)
            {
                _controller.DesktopItems.UpdatePositionsBatch(moves, maxCols, maxRows);
            }
            RebuildIconsLayout();
        }
        else if (_iconDragWasMulti && !_iconDragCtrl && _iconDragAnchorId != null)
        {
            _selectedIconIds.Clear();
            _selectedIconIds.Add(_iconDragAnchorId);
            UpdateIconSelectionVisuals();
        }

        _iconDragMembers.Clear();
        _dropTargetFolderId = null;
    }

    private void CancelInternalIconDragForOleHandoff()
    {
        if (!_iconDragActive) return;
        var members = _iconDragMembers.Where(m => m.Item.Kind != "recycle-bin").ToList();
        _iconDragCaptureEl?.ReleaseMouseCapture();
        _iconDragCaptureEl = null;
        _iconDragActive = false;
        ClearDropGhosts();
        foreach (var m in members) _outboundDragIds.Add(m.Item.Id);
        _iconDragMembers.Clear();
        RebuildIconsLayout();
    }

    private void ClearOutboundDragDimming()
    {
        if (_outboundDragIds.Count == 0) return;
        _outboundDragIds.Clear();
        RebuildIconsLayout();
    }

    private (List<DesktopMoveEntryDto> Moves, PlacedDesktopItem? FolderTarget, int MaxCols, int MaxRows) ComputeIconDropTargets(double dx, double dy, Point ptr)
    {
        double vw = Math.Max(100, ActualWidth);
        double vh = Math.Max(100, ActualHeight);
        bool inv = _controller.PinnedStore.Settings.InvertedLayout;
        var m = WidgetLayoutEngine.ComputeDesktopGridMetrics(vw, vh, inv);

        var memberIds = new HashSet<string>(_iconDragMembers.Select(x => x.Item.Id), StringComparer.Ordinal);
        var staticMap = _placedIcons
            .Where(p => !memberIds.Contains(p.Item.Id))
            .ToDictionary(p => $"{p.Col}:{p.Row}", p => p, StringComparer.Ordinal);

        // Drop onto folder / recycle bin check
        if (_iconDragMembers.Any(x => x.Item.Kind != "recycle-bin"))
        {
            int pCol = (int)Math.Floor((vw - m.EdgeMarginX - ptr.X) / WidgetLayoutEngine.DesktopCellW);
            int pRow = (int)Math.Floor((ptr.Y - m.MarginTop) / WidgetLayoutEngine.DesktopCellH);
            if (pCol >= 0 && pCol < m.MaxCols && pRow >= 0 && pRow < m.MaxRows &&
                staticMap.TryGetValue($"{pCol}:{pRow}", out var hit) &&
                hit.Item.Kind is "folder" or "recycle-bin")
            {
                return (new(), hit, m.MaxCols, m.MaxRows);
            }
        }

        var anchor = _iconDragMembers.FirstOrDefault(x => x.Item.Id == _iconDragAnchorId) ?? _iconDragMembers[0];
        double cx = anchor.Left + dx + WidgetLayoutEngine.DesktopCellW / 2.0;
        double cy = anchor.Top + dy + WidgetLayoutEngine.DesktopCellH / 2.0;
        int dCol = (int)Math.Floor((vw - m.EdgeMarginX - cx) / WidgetLayoutEngine.DesktopCellW) - anchor.Col;
        int dRow = (int)Math.Floor((cy - m.MarginTop) / WidgetLayoutEngine.DesktopCellH) - anchor.Row;

        int minDC = _iconDragMembers.Max(x => -x.Col);
        int maxDC = _iconDragMembers.Min(x => m.MaxCols - 1 - x.Col);
        int minDR = _iconDragMembers.Max(x => -x.Row);
        int maxDR = _iconDragMembers.Min(x => m.MaxRows - 1 - x.Row);
        dCol = Math.Clamp(dCol, minDC, maxDC);
        dRow = Math.Clamp(dRow, minDR, maxDR);

        var moves = new List<DesktopMoveEntryDto>(_iconDragMembers.Count);
        foreach (var mem in _iconDragMembers)
        {
            int col = Math.Clamp(mem.Col + dCol, 0, m.MaxCols - 1);
            int row = Math.Clamp(mem.Row + dRow, 0, m.MaxRows - 1);
            if (_blockedCells.Contains($"{col}:{row}"))
            {
                double bestScore = double.PositiveInfinity;
                int bc = col, br = row;
                for (int c = 0; c < m.MaxCols; c++)
                {
                    for (int r = 0; r < m.MaxRows; r++)
                    {
                        string k = $"{c}:{r}";
                        if (_blockedCells.Contains(k)) continue;
                        double score = Math.Sqrt((c - col) * (c - col) + (r - row) * (r - row)) + (staticMap.ContainsKey(k) ? 0.5 : 0);
                        if (score < bestScore) { bestScore = score; bc = c; br = r; }
                    }
                }
                col = bc; row = br;
            }
            moves.Add(new DesktopMoveEntryDto { Path = mem.Item.Path, Col = col, Row = row });
        }

        return (moves, null, m.MaxCols, m.MaxRows);
    }

    private void UpdateIconDropPreview(double dx, double dy, Point ptr)
    {
        ClearDropGhosts();
        var (moves, folderTarget, _, _) = ComputeIconDropTargets(dx, dy, ptr);

        if (_dropTargetFolderId != null && _iconPlates.TryGetValue(_dropTargetFolderId, out var prevPl))
        {
            prevPl.BorderBrush = Brushes.Transparent;
            prevPl.Background = Brushes.Transparent;
        }
        _dropTargetFolderId = folderTarget?.Item.Id;

        if (folderTarget != null && _iconPlates.TryGetValue(folderTarget.Item.Id, out var fp))
        {
            bool isBin = folderTarget.Item.Kind == "recycle-bin";
            fp.Background = WidgetVisualHelper.SolidAlpha(62, isBin ? (byte)244 : (byte)56, isBin ? (byte)63 : (byte)189, isBin ? (byte)94 : (byte)248);
            fp.BorderBrush = WidgetVisualHelper.SolidAlpha(235, isBin ? (byte)251 : (byte)125, isBin ? (byte)113 : (byte)211, isBin ? (byte)133 : (byte)252);
            return;
        }

        double vw = Math.Max(100, ActualWidth);
        double vh = Math.Max(100, ActualHeight);
        bool inv = _controller.PinnedStore.Settings.InvertedLayout;
        var m = WidgetLayoutEngine.ComputeDesktopGridMetrics(vw, vh, inv);

        foreach (var mv in moves)
        {
            double l = vw - m.EdgeMarginX - (mv.Col + 1) * WidgetLayoutEngine.DesktopCellW + 8;
            double t = m.MarginTop + mv.Row * WidgetLayoutEngine.DesktopCellH + 4;
            var ghost = new Border
            {
                Width = WidgetLayoutEngine.DesktopCellW - 16,
                Height = WidgetLayoutEngine.DesktopCellH - 12,
                CornerRadius = new CornerRadius(14),
                Background = WidgetVisualHelper.SolidAlpha(32, 255, 255, 255),
                BorderBrush = WidgetVisualHelper.SolidAlpha(108, 255, 255, 255),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(ghost, l);
            Canvas.SetTop(ghost, t);
            OverlayCanvas.Children.Add(ghost);
            _dropGhosts.Add(ghost);
        }
    }

    private void ClearDropGhosts()
    {
        foreach (var g in _dropGhosts) OverlayCanvas.Children.Remove(g);
        _dropGhosts.Clear();
    }

    private void SelectIconsInRect(Rect rect)
    {
        _selectedIconIds.Clear();
        foreach (var p in _placedIcons)
        {
            var box = new Rect(p.Left + 8, p.Top + 4, WidgetLayoutEngine.DesktopCellW - 16, WidgetLayoutEngine.DesktopCellH - 10);
            if (rect.IntersectsWith(box)) _selectedIconIds.Add(p.Item.Id);
        }
        UpdateIconSelectionVisuals();
    }

    private void UpdateIconSelectionVisuals()
    {
        foreach (var p in _placedIcons)
        {
            bool sel = _selectedIconIds.Contains(p.Item.Id);
            if (_iconPlates.TryGetValue(p.Item.Id, out var plate))
            {
                plate.Background = sel ? WidgetVisualHelper.SolidAlpha(46, 255, 255, 255) : Brushes.Transparent;
                plate.BorderBrush = sel ? WidgetVisualHelper.SolidAlpha(82, 255, 255, 255) : Brushes.Transparent;
            }
            if (_iconLabels.TryGetValue(p.Item.Id, out var lbl))
            {
                lbl.Background = sel ? WidgetVisualHelper.Solid("#0A84FF") : Brushes.Transparent;
            }
        }
    }

    private void NavigateIconSelection(Key key)
    {
        var cur = _placedIcons.FirstOrDefault(p => p.Item.Id == _selectedIconIds.LastOrDefault());
        if (cur == null) return;

        PlacedDesktopItem? best = null;
        double bestScore = double.MaxValue;
        foreach (var cand in _placedIcons)
        {
            if (cand.Item.Id == cur.Item.Id) continue;
            double dx = cand.Left - cur.Left, dy = cand.Top - cur.Top;
            if (key == Key.Right && dx <= 10) continue;
            if (key == Key.Left && dx >= -10) continue;
            if (key == Key.Down && dy <= 10) continue;
            if (key == Key.Up && dy >= -10) continue;
            double primary = key is Key.Left or Key.Right ? Math.Abs(dx) : Math.Abs(dy);
            double secondary = key is Key.Left or Key.Right ? Math.Abs(dy) : Math.Abs(dx);
            double score = primary + secondary * 2.4;
            if (score < bestScore) { bestScore = score; best = cand; }
        }
        if (best != null)
        {
            _selectedIconIds.Clear();
            _selectedIconIds.Add(best.Item.Id);
            UpdateIconSelectionVisuals();
        }
    }

    private void TriggerRefreshPulse()
    {
        var anim = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(210) };
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(0.35, TimeSpan.FromMilliseconds(75)));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, TimeSpan.FromMilliseconds(210)));
        DesktopIconsCanvas.BeginAnimation(OpacityProperty, anim);
    }

    private void RenderOverflowStack(double vw, double vh, bool inverted)
    {
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
        if (_overflowOpen)
        {
            var list = new StackPanel();
            foreach (var it in _overflowItems)
            {
                var captured = it;
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var bmp = WidgetVisualHelper.DecodeDataUrlToBitmap(it.IconDataUrl, 32);
                row.Children.Add(bmp != null
                    ? new Image { Source = bmp, Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0) }
                    : WidgetVisualHelper.MakeFluentGlyph(it.Kind == "folder" ? "\uE8B7" : "\uE8A5", 14, WidgetVisualHelper.Solid("#7DD3FC")));
                row.Children.Add(new TextBlock
                {
                    Text = it.Name,
                    FontFamily = WidgetVisualHelper.UiFont,
                    FontSize = 11.8,
                    Foreground = Brushes.White,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 175,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                var b = WidgetVisualHelper.CreatePlainButton(row, () => _controller.DesktopItems.OpenItem(captured.Path),
                    hoverBg: WidgetVisualHelper.SolidAlpha(26, 255, 255, 255), radius: new CornerRadius(9), padding: new Thickness(8, 6, 8, 6));
                b.HorizontalContentAlignment = HorizontalAlignment.Left;
                list.Children.Add(b);
            }
            stack.Children.Add(new Border
            {
                Width = 228,
                MaxHeight = 250,
                CornerRadius = new CornerRadius(16),
                Background = WidgetVisualHelper.SolidAlpha(240, 22, 23, 28),
                BorderBrush = WidgetVisualHelper.SolidAlpha(36, 255, 255, 255),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6),
                Margin = new Thickness(0, 0, 0, 8),
                Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list },
            });
        }

        var pillContent = new StackPanel { Orientation = Orientation.Horizontal };
        pillContent.Children.Add(WidgetVisualHelper.MakeFluentGlyph("\uE81E", 11.5, WidgetVisualHelper.Solid("#7DD3FC")));
        pillContent.Children.Add(new TextBlock
        {
            Text = Loc.T("desktop.overflowMore").Replace("{0}", _overflowItems.Count.ToString()),
            FontFamily = WidgetVisualHelper.UiFont,
            FontSize = 11.2,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            Margin = new Thickness(6, 0, 5, 0),
        });
        pillContent.Children.Add(WidgetVisualHelper.MakeFluentGlyph(_overflowOpen ? "\uE70D" : "\uE70E", 9, WidgetVisualHelper.SolidAlpha(155, 255, 255, 255)));

        var pill = WidgetVisualHelper.CreatePlainButton(
            pillContent,
            () => { _overflowOpen = !_overflowOpen; RebuildIconsLayout(); },
            bg: WidgetVisualHelper.SolidAlpha(235, 22, 23, 28),
            hoverBg: WidgetVisualHelper.Solid("#1E2028"),
            borderBrush: WidgetVisualHelper.SolidAlpha(36, 255, 255, 255),
            borderThickness: 1,
            radius: new CornerRadius(15),
            padding: new Thickness(12, 6, 12, 6));
        pill.HorizontalAlignment = HorizontalAlignment.Right;
        stack.Children.Add(pill);

        _overflowWrap = new Border { Child = stack };
        _overflowWrap.Measure(new System.Windows.Size(300, 340));
        Canvas.SetLeft(_overflowWrap, vw - _overflowWrap.DesiredSize.Width - 20);
        Canvas.SetTop(_overflowWrap, vh - _overflowWrap.DesiredSize.Height - (inverted ? 20 : 74));
        DesktopIconsCanvas.Children.Add(_overflowWrap);
    }
}
