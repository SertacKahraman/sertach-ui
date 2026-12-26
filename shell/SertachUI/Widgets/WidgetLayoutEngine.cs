using SertachUI.Models;
using SertachUI.Services;

namespace SertachUI.Widgets;

public sealed record WidgetMeta(
    string Id,
    string Category,
    double Width,
    double Height,
    string SizeTag,
    string TitleKey,
    string DescKey,
    bool IsCustom = false,
    string? LiteralTitle = null,
    string? LiteralDesc = null);

public sealed record LayoutObstacle(
    double X,
    double Y,
    double Width,
    double Height,
    string Kind); // "widget" | "icon"

public sealed record SnapGuide(
    string Axis, // "x" | "y"
    double Pos,
    double Start,
    double End);

public sealed record SmartSnapResult(
    double X,
    double Y,
    List<SnapGuide> Guides,
    bool Valid);

public sealed record WidgetLayoutRect(
    string Id,
    double X,
    double Y,
    double Width,
    double Height);

public sealed record DesktopGridMetrics(
    int MaxCols,
    int MaxRows,
    double EdgeMarginX,
    double EdgeMarginY,
    double MarginTop,
    double MarginBottom);

public sealed record PlacedDesktopItem(
    DesktopItemDto Item,
    int Col,
    int Row,
    double Left,
    double Top);

public sealed record DesktopIconLayoutResult(
    List<PlacedDesktopItem> Placed,
    List<DesktopItemDto> Overflow,
    HashSet<string> BlockedCells);

/// <summary>
/// Exact 1:1 C# port of widgetRegistry.ts and DesktopIconGrid.tsx layout math.
/// Preserves 4-way symmetric desktop margins and collision-free magnetic widget snapping
/// in both standard and inverted modes.
/// </summary>
internal static class WidgetLayoutEngine
{
    public const double DesktopCellW = 92;
    public const double DesktopCellH = 98;
    public static double DesktopDockZoneH => AppBarManager.BottomBarDipHeight;
    public const double DesktopMarginX = 18;
    public const double DesktopMarginY = 18;

    public const double WidgetGap = 14;
    public const double WidgetGridPitch = 172;
    public const double WidgetIconGap = 16;
    public static double WidgetDockZoneH => AppBarManager.BottomBarDipHeight;
    private const double SnapThresholdPx = 22;
    private const double WidgetMinEdgePad = 16;
    private const double WidgetSnapEdgePad = 24;

    public static readonly string[] DefaultActiveWidgets =
    {
        "calendar",
        "weather",
        "flip-clock",
        "system-graphs",
        "sticky-note",
    };

    public static readonly WidgetMeta[] Catalog =
    {
        // Calendar & Weather (5)
        new("calendar", "calendar", 158, 158, "1×1", "widgetLib.calendar.title", "widgetLib.calendar.desc"),
        new("today-date", "calendar", 158, 158, "1×1", "widgetLib.todayDate.title", "widgetLib.todayDate.desc"),
        new("weather", "calendar", 158, 158, "1×1", "widgetLib.weather.title", "widgetLib.weather.desc"),
        new("weather-forecast", "calendar", 330, 158, "2×1", "widgetLib.weatherForecast.title", "widgetLib.weatherForecast.desc"),
        new("sun-moon", "calendar", 158, 158, "1×1", "widgetLib.sunMoon.title", "widgetLib.sunMoon.desc"),

        // Time & Clocks (6)
        new("flip-clock", "time", 158, 158, "1×1", "widgetLib.flipClock.title", "widgetLib.flipClock.desc"),
        new("analog-clock", "time", 158, 158, "1×1", "widgetLib.analogClock.title", "widgetLib.analogClock.desc"),
        new("word-clock", "time", 158, 158, "1×1", "widgetLib.wordClock.title", "widgetLib.wordClock.desc"),
        new("world-clock", "time", 330, 158, "2×1", "widgetLib.worldClock.title", "widgetLib.worldClock.desc"),
        new("year-progress", "time", 158, 158, "1×1", "widgetLib.yearProgress.title", "widgetLib.yearProgress.desc"),
        new("countdown", "time", 158, 158, "1×1", "widgetLib.countdown.title", "widgetLib.countdown.desc"),

        // System & Hardware (5)
        new("system-graphs", "system", 330, 158, "2×1", "widgetLib.systemGraphs.title", "widgetLib.systemGraphs.desc"),
        new("battery-power", "system", 158, 158, "1×1", "widgetLib.batteryPower.title", "widgetLib.batteryPower.desc"),
        new("network-speed", "system", 158, 158, "1×1", "widgetLib.networkSpeed.title", "widgetLib.networkSpeed.desc"),
        new("storage", "system", 330, 158, "2×1", "widgetLib.storage.title", "widgetLib.storage.desc"),
        new("quick-controls", "system", 158, 158, "1×1", "widgetLib.quickControls.title", "widgetLib.quickControls.desc"),

        // Productivity & Tools (6)
        new("tasks-notes", "productivity", 330, 158, "2×1", "widgetLib.tasksNotes.title", "widgetLib.tasksNotes.desc"),
        new("sticky-note", "productivity", 158, 158, "1×1", "widgetLib.stickyNote.title", "widgetLib.stickyNote.desc"),
        new("timer", "productivity", 158, 158, "1×1", "widgetLib.timer.title", "widgetLib.timer.desc"),
        new("habit-tracker", "productivity", 330, 158, "2×1", "widgetLib.habitTracker.title", "widgetLib.habitTracker.desc"),
        new("calculator", "productivity", 158, 158, "1×1", "widgetLib.calculator.title", "widgetLib.calculator.desc"),
        new("currency", "productivity", 158, 158, "1×1", "widgetLib.currency.title", "widgetLib.currency.desc"),

        // Media & Lifestyle (2)
        new("now-playing", "media", 330, 158, "2×1", "widgetLib.nowPlaying.title", "widgetLib.nowPlaying.desc"),
        new("photo-frame", "media", 158, 158, "1×1", "widgetLib.photoFrame.title", "widgetLib.photoFrame.desc"),
    };

    public static IReadOnlyList<WidgetMeta> AllCatalog { get; private set; } = Catalog;

    public static Dictionary<string, WidgetMeta> Map { get; private set; } =
        Catalog.ToDictionary(w => w.Id, StringComparer.OrdinalIgnoreCase);

    public static void SyncCustomWidgets(IEnumerable<WidgetMeta> customMetas)
    {
        var combined = new List<WidgetMeta>(Catalog);
        var map = Catalog.ToDictionary(w => w.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var meta in customMetas)
        {
            if (map.ContainsKey(meta.Id)) continue;
            combined.Add(meta);
            map[meta.Id] = meta;
        }
        AllCatalog = combined;
        Map = map;
    }

    public static DesktopGridMetrics ComputeDesktopGridMetrics(double viewportW, double viewportH, bool inverted)
    {
        double usableTop = inverted ? DesktopDockZoneH : 0;
        double usableBottom = viewportH - (inverted ? 0 : DesktopDockZoneH);
        double usableH = Math.Max(DesktopCellH, usableBottom - usableTop);

        int maxCols = Math.Max(1, (int)Math.Floor((viewportW - DesktopMarginX * 2) / DesktopCellW));
        int maxRows = Math.Max(1, (int)Math.Floor((usableH - DesktopMarginY * 2) / DesktopCellH));
        double edgeMarginX = Math.Max(DesktopMarginX, Math.Floor((viewportW - maxCols * DesktopCellW) / 2.0));
        double edgeMarginY = Math.Max(DesktopMarginY, Math.Floor((usableH - maxRows * DesktopCellH) / 2.0));
        double marginTop = usableTop + edgeMarginY;
        return new DesktopGridMetrics(maxCols, maxRows, edgeMarginX, edgeMarginY, marginTop, edgeMarginY);
    }

    public static DesktopIconLayoutResult ComputeDesktopIconLayout(
        IReadOnlyList<DesktopItemDto> items,
        double viewportW,
        double viewportH,
        bool inverted,
        IReadOnlyList<WidgetLayoutRect>? blockedRects = null)
    {
        var m = ComputeDesktopGridMetrics(viewportW, viewportH, inverted);
        var blockedCells = new HashSet<string>(StringComparer.Ordinal);

        if (blockedRects is { Count: > 0 })
        {
            const double pad = 8;
            for (int c = 0; c < m.MaxCols; c++)
            {
                double cellLeft = viewportW - m.EdgeMarginX - (c + 1) * DesktopCellW;
                double cellRight = cellLeft + DesktopCellW;
                for (int r = 0; r < m.MaxRows; r++)
                {
                    double cellTop = m.MarginTop + r * DesktopCellH;
                    double cellBottom = cellTop + DesktopCellH;
                    for (int i = 0; i < blockedRects.Count; i++)
                    {
                        var rect = blockedRects[i];
                        if (cellLeft < rect.X + rect.Width + pad &&
                            cellRight > rect.X - pad &&
                            cellTop < rect.Y + rect.Height + pad &&
                            cellBottom > rect.Y - pad)
                        {
                            blockedCells.Add($"{c}:{r}");
                            break;
                        }
                    }
                }
            }
        }

        var occupied = new HashSet<string>(StringComparer.Ordinal);
        var map = new Dictionary<string, (int Col, int Row)>(StringComparer.Ordinal);

        foreach (var item in items)
        {
            if (item.Col.HasValue && item.Row.HasValue)
            {
                int c = Math.Clamp(item.Col.Value, 0, m.MaxCols - 1);
                int r = Math.Clamp(item.Row.Value, 0, m.MaxRows - 1);
                string key = $"{c}:{r}";
                if (!occupied.Contains(key) && !blockedCells.Contains(key))
                {
                    occupied.Add(key);
                    map[item.Id] = (c, r);
                }
            }
        }

        var placed = new List<PlacedDesktopItem>(items.Count);
        var overflow = new List<DesktopItemDto>();

        foreach (var item in items)
        {
            if (!map.TryGetValue(item.Id, out var slot))
            {
                bool found = false;
                for (int c = 0; c < m.MaxCols && !found; c++)
                {
                    for (int r = 0; r < m.MaxRows; r++)
                    {
                        string key = $"{c}:{r}";
                        if (!occupied.Contains(key) && !blockedCells.Contains(key))
                        {
                            slot = (c, r);
                            occupied.Add(key);
                            found = true;
                            break;
                        }
                    }
                }
                if (!found)
                {
                    overflow.Add(item);
                    continue;
                }
                map[item.Id] = slot;
            }

            placed.Add(new PlacedDesktopItem(
                item,
                slot.Col,
                slot.Row,
                viewportW - m.EdgeMarginX - (slot.Col + 1) * DesktopCellW,
                m.MarginTop + slot.Row * DesktopCellH));
        }

        return new DesktopIconLayoutResult(placed, overflow, blockedCells);
    }

    public static Dictionary<string, (double X, double Y)> GetPresetWidgetPositions(bool inverted)
    {
        double baseTop = (inverted ? WidgetDockZoneH : 0) + WidgetSnapEdgePad;
        return new Dictionary<string, (double X, double Y)>(StringComparer.OrdinalIgnoreCase)
        {
            ["calendar"] = (WidgetSnapEdgePad, baseTop),
            ["weather"] = (196, baseTop),
            ["flip-clock"] = (368, baseTop),
            ["system-graphs"] = (WidgetSnapEdgePad, baseTop + 172),
            ["sticky-note"] = (368, baseTop + 172),
        };
    }

    private static (double UsableTop, double UsableBottom, double MinX, double MaxX, double MinY, double MaxY) GetSafeBounds(
        double boundsW, double boundsH, double width, double height, bool inverted)
    {
        double usableTop = inverted ? WidgetDockZoneH : 0;
        double usableBottom = boundsH - (inverted ? 0 : WidgetDockZoneH);
        double minX = WidgetMinEdgePad;
        double maxX = Math.Max(minX, boundsW - width - WidgetMinEdgePad);
        double minY = usableTop + WidgetMinEdgePad;
        double maxY = Math.Max(minY, usableBottom - height - WidgetMinEdgePad);
        return (usableTop, usableBottom, minX, maxX, minY, maxY);
    }

    public static (double X, double Y) ClampWidgetPosition(
        double x, double y, double width, double height, double boundsW, double boundsH, bool inverted)
    {
        var b = GetSafeBounds(boundsW, boundsH, width, height, inverted);
        return (Math.Round(Math.Clamp(x, b.MinX, b.MaxX)), Math.Round(Math.Clamp(y, b.MinY, b.MaxY)));
    }

    private static bool OverlapsObstacle(double x, double y, double w, double h, LayoutObstacle ob)
    {
        double pad = ob.Kind == "icon" ? 12 : 10;
        return x < ob.X + ob.Width + pad
            && x + w + pad > ob.X
            && y < ob.Y + ob.Height + pad
            && y + h + pad > ob.Y;
    }

    private static bool HasAnyCollision(double x, double y, double w, double h, IReadOnlyList<LayoutObstacle> obstacles)
    {
        for (int i = 0; i < obstacles.Count; i++)
        {
            if (OverlapsObstacle(x, y, w, h, obstacles[i])) return true;
        }
        return false;
    }

    private static (double X, double Y)? FindClosestNonCollidingCandidate(
        (double X, double Y) anchor,
        double targetX,
        double targetY,
        double width,
        double height,
        IReadOnlyList<LayoutObstacle> obstacles,
        IReadOnlyList<LayoutObstacle> blockingObstacles,
        double boundsW,
        double boundsH,
        bool inverted)
    {
        var b = GetSafeBounds(boundsW, boundsH, width, height, inverted);
        double baseTop = b.UsableTop + WidgetSnapEdgePad;

        var candidates = new List<(double X, double Y)>();
        foreach (var ob in obstacles)
        {
            if (!OverlapsObstacle(targetX, targetY, width, height, ob)) continue;
            double gap = ob.Kind == "icon" ? WidgetIconGap : WidgetGap;
            candidates.Add((ob.X + ob.Width + gap, targetY));
            candidates.Add((ob.X - width - gap, targetY));
            candidates.Add((targetX, ob.Y + ob.Height + gap));
            candidates.Add((targetX, ob.Y - height - gap));
            candidates.Add((ob.X + ob.Width + gap, ob.Y));
            candidates.Add((ob.X - width - gap, ob.Y));
            candidates.Add((ob.X, ob.Y + ob.Height + gap));
            candidates.Add((ob.X, ob.Y - height - gap));
        }

        for (double gx = 24; gx <= b.MaxX; gx += WidgetGridPitch)
        {
            for (double gy = baseTop; gy <= b.MaxY; gy += WidgetGridPitch)
            {
                candidates.Add((gx, gy));
            }
        }

        (double X, double Y)? best = null;
        double bestDistSq = double.PositiveInfinity;

        foreach (var raw in candidates)
        {
            var c = ClampWidgetPosition(raw.X, raw.Y, width, height, boundsW, boundsH, inverted);
            if (HasAnyCollision(c.X, c.Y, width, height, blockingObstacles)) continue;
            double dSq = (c.X - anchor.X) * (c.X - anchor.X) + (c.Y - anchor.Y) * (c.Y - anchor.Y);
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                best = c;
            }
        }
        if (best != null) return best;

        for (double radius = 24; radius <= 520; radius += 24)
        {
            (double X, double Y)[] offsets =
            {
                (anchor.X - radius, anchor.Y),
                (anchor.X + radius, anchor.Y),
                (anchor.X, anchor.Y + radius),
                (anchor.X, anchor.Y - radius),
                (anchor.X - radius, anchor.Y + radius),
                (anchor.X - radius, anchor.Y - radius),
                (anchor.X + radius, anchor.Y + radius),
                (anchor.X + radius, anchor.Y - radius),
            };
            foreach (var off in offsets)
            {
                var c = ClampWidgetPosition(off.X, off.Y, width, height, boundsW, boundsH, inverted);
                if (!HasAnyCollision(c.X, c.Y, width, height, blockingObstacles)) return c;
            }
        }

        for (double gx = b.MinX; gx <= b.MaxX; gx += 24)
        {
            for (double gy = b.MinY; gy <= b.MaxY; gy += 24)
            {
                var c = ClampWidgetPosition(gx, gy, width, height, boundsW, boundsH, inverted);
                if (!HasAnyCollision(c.X, c.Y, width, height, blockingObstacles))
                {
                    double dSq = (c.X - anchor.X) * (c.X - anchor.X) + (c.Y - anchor.Y) * (c.Y - anchor.Y);
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        best = c;
                    }
                }
            }
        }

        return best;
    }

    public static SmartSnapResult ResolveSmartWidgetSnap(
        double rawX,
        double rawY,
        double width,
        double height,
        IReadOnlyList<LayoutObstacle> obstacles,
        double boundsW,
        double boundsH,
        bool inverted)
    {
        var clamped = ClampWidgetPosition(rawX, rawY, width, height, boundsW, boundsH, inverted);
        var widgetObstacles = obstacles.Where(o => o.Kind == "widget").ToList();
        var b = GetSafeBounds(boundsW, boundsH, width, height, inverted);
        double baseTop = b.UsableTop + WidgetSnapEdgePad;

        (double Val, double Dist, int Priority)? bestX = null;
        (double Val, double Dist, int Priority)? bestY = null;

        static (double Val, double Dist, int Priority)? TryAxis(
            (double Val, double Dist, int Priority)? cur,
            double target,
            double curVal,
            double minBound,
            double maxBound,
            int priority)
        {
            double v = Math.Round(target);
            if (v < minBound || v > maxBound) return cur;
            double dist = Math.Abs(v - curVal);
            if (dist > SnapThresholdPx) return cur;
            if (cur == null) return (v, dist, priority);
            if (priority < cur.Value.Priority && dist <= cur.Value.Dist + 8) return (v, dist, priority);
            if (priority > cur.Value.Priority && cur.Value.Dist <= dist + 8) return cur;
            return dist < cur.Value.Dist ? (v, dist, priority) : cur;
        }

        foreach (var ob in obstacles)
        {
            double gap = ob.Kind == "icon" ? WidgetIconGap : WidgetGap;
            double obCenterX = ob.X + ob.Width / 2.0;
            double obCenterY = ob.Y + ob.Height / 2.0;

            bestX = TryAxis(bestX, ob.X, clamped.X, b.MinX, b.MaxX, 1);
            bestX = TryAxis(bestX, ob.X + ob.Width - width, clamped.X, b.MinX, b.MaxX, 1);
            bestX = TryAxis(bestX, obCenterX - width / 2.0, clamped.X, b.MinX, b.MaxX, 1);
            bestX = TryAxis(bestX, ob.X + ob.Width + gap, clamped.X, b.MinX, b.MaxX, 1);
            bestX = TryAxis(bestX, ob.X - width - gap, clamped.X, b.MinX, b.MaxX, 1);

            bestY = TryAxis(bestY, ob.Y, clamped.Y, b.MinY, b.MaxY, 1);
            bestY = TryAxis(bestY, ob.Y + ob.Height - height, clamped.Y, b.MinY, b.MaxY, 1);
            bestY = TryAxis(bestY, obCenterY - height / 2.0, clamped.Y, b.MinY, b.MaxY, 1);
            bestY = TryAxis(bestY, ob.Y + ob.Height + gap, clamped.Y, b.MinY, b.MaxY, 1);
            bestY = TryAxis(bestY, ob.Y - height - gap, clamped.Y, b.MinY, b.MaxY, 1);
        }

        bestX = TryAxis(bestX, WidgetSnapEdgePad, clamped.X, b.MinX, b.MaxX, 2);
        bestX = TryAxis(bestX, boundsW - width - WidgetSnapEdgePad, clamped.X, b.MinX, b.MaxX, 2);
        for (double gx = WidgetSnapEdgePad; gx <= b.MaxX; gx += WidgetGridPitch)
        {
            bestX = TryAxis(bestX, gx, clamped.X, b.MinX, b.MaxX, 2);
        }

        bestY = TryAxis(bestY, baseTop, clamped.Y, b.MinY, b.MaxY, 2);
        bestY = TryAxis(bestY, b.UsableBottom - height - WidgetSnapEdgePad, clamped.Y, b.MinY, b.MaxY, 2);
        for (double gy = baseTop; gy <= b.MaxY; gy += WidgetGridPitch)
        {
            bestY = TryAxis(bestY, gy, clamped.Y, b.MinY, b.MaxY, 2);
        }

        double snapX = bestX?.Val ?? Math.Round(clamped.X / 8.0) * 8.0;
        double snapY = bestY?.Val ?? Math.Round(clamped.Y / 8.0) * 8.0;
        (snapX, snapY) = ClampWidgetPosition(snapX, snapY, width, height, boundsW, boundsH, inverted);

        if (HasAnyCollision(snapX, snapY, width, height, obstacles))
        {
            var cleanBoth = FindClosestNonCollidingCandidate(
                clamped, snapX, snapY, width, height, obstacles, obstacles, boundsW, boundsH, inverted);
            if (cleanBoth != null)
            {
                (snapX, snapY) = cleanBoth.Value;
            }
            else if (HasAnyCollision(snapX, snapY, width, height, widgetObstacles))
            {
                var cleanWidgets = FindClosestNonCollidingCandidate(
                    clamped, snapX, snapY, width, height, widgetObstacles, widgetObstacles, boundsW, boundsH, inverted);
                if (cleanWidgets != null)
                {
                    (snapX, snapY) = cleanWidgets.Value;
                }
                else
                {
                    return new SmartSnapResult(clamped.X, clamped.Y, new(), false);
                }
            }
        }

        var guides = new List<SnapGuide>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void AddGuide(string axis, double pos, double aStart, double aEnd)
        {
            double p = Math.Round(pos);
            double s = Math.Round(Math.Min(aStart, aEnd));
            double e = Math.Round(Math.Max(aStart, aEnd));
            if (e - s < 10) return;
            string key = $"{axis}:{p}";
            if (seen.Add(key)) guides.Add(new SnapGuide(axis, p, s, e));
        }

        foreach (var ob in obstacles)
        {
            if (Math.Abs(ob.X - snapX) >= 520 || Math.Abs(ob.Y - snapY) >= 420) continue;

            if (Math.Abs(snapX - ob.X) <= 1)
                AddGuide("x", ob.X, Math.Min(snapY, ob.Y), Math.Max(snapY + height, ob.Y + ob.Height));
            else if (Math.Abs(snapX + width - (ob.X + ob.Width)) <= 1)
                AddGuide("x", ob.X + ob.Width, Math.Min(snapY, ob.Y), Math.Max(snapY + height, ob.Y + ob.Height));
            else if (Math.Abs(snapX + width / 2.0 - (ob.X + ob.Width / 2.0)) <= 1)
                AddGuide("x", ob.X + ob.Width / 2.0, Math.Min(snapY, ob.Y), Math.Max(snapY + height, ob.Y + ob.Height));

            if (Math.Abs(snapY - ob.Y) <= 1)
                AddGuide("y", ob.Y, Math.Min(snapX, ob.X), Math.Max(snapX + width, ob.X + ob.Width));
            else if (Math.Abs(snapY + height - (ob.Y + ob.Height)) <= 1)
                AddGuide("y", ob.Y + ob.Height, Math.Min(snapX, ob.X), Math.Max(snapX + width, ob.X + ob.Width));
            else if (Math.Abs(snapY + height / 2.0 - (ob.Y + ob.Height / 2.0)) <= 1)
                AddGuide("y", ob.Y + ob.Height / 2.0, Math.Min(snapX, ob.X), Math.Max(snapX + width, ob.X + ob.Width));
        }

        return new SmartSnapResult(snapX, snapY, guides, true);
    }

    public static (double X, double Y)? FindOpenWidgetPosition(
        string id,
        IReadOnlyList<WidgetLayoutRect> occupied,
        double boundsW,
        double boundsH,
        bool inverted,
        IReadOnlyList<LayoutObstacle>? extraObstacles = null)
    {
        if (!Map.TryGetValue(id, out var meta)) return null;
        var b = GetSafeBounds(boundsW, boundsH, meta.Width, meta.Height, inverted);
        double gridMinY = b.UsableTop + WidgetSnapEdgePad;
        double gridMaxY = Math.Max(gridMinY, b.UsableBottom - meta.Height - WidgetSnapEdgePad);
        double gridMaxX = Math.Max(WidgetSnapEdgePad, boundsW - meta.Width - WidgetSnapEdgePad);

        var widgetObstacles = occupied
            .Select(o => new LayoutObstacle(o.X, o.Y, o.Width, o.Height, "widget"))
            .ToList();
        var allObstacles = new List<LayoutObstacle>(widgetObstacles);
        if (extraObstacles != null) allObstacles.AddRange(extraObstacles);

        // Pass 1: 172px grid avoiding both widgets & icons
        for (double x = WidgetSnapEdgePad; x <= gridMaxX; x += WidgetGridPitch)
        {
            for (double y = gridMinY; y <= gridMaxY; y += WidgetGridPitch)
            {
                if (!HasAnyCollision(x, y, meta.Width, meta.Height, allObstacles)) return (x, y);
            }
        }

        // Pass 2: 172px grid avoiding only widgets
        for (double x = WidgetSnapEdgePad; x <= gridMaxX; x += WidgetGridPitch)
        {
            for (double y = gridMinY; y <= gridMaxY; y += WidgetGridPitch)
            {
                if (!HasAnyCollision(x, y, meta.Width, meta.Height, widgetObstacles)) return (x, y);
            }
        }

        // Pass 3: 24px fine pocket scan avoiding only widgets
        for (double x = b.MinX; x <= b.MaxX; x += 24)
        {
            for (double y = b.MinY; y <= b.MaxY; y += 24)
            {
                if (!HasAnyCollision(x, y, meta.Width, meta.Height, widgetObstacles)) return (x, y);
            }
        }

        return null;
    }

    public static List<WidgetLayoutRect> ComputeWidgetLayout(
        IReadOnlyList<string> activeIds,
        IReadOnlyDictionary<string, WidgetPositionDto>? savedPositions,
        double boundsW,
        double boundsH,
        bool inverted,
        IReadOnlyList<LayoutObstacle>? iconObstacles = null)
    {
        var presets = GetPresetWidgetPositions(inverted);
        var occupied = new List<WidgetLayoutRect>(activeIds.Count);
        var occupiedObstacles = new List<LayoutObstacle>(activeIds.Count);

        foreach (string id in activeIds)
        {
            if (!Map.TryGetValue(id, out var meta)) continue;

            (double X, double Y)? rawPos = null;
            if (savedPositions != null && savedPositions.TryGetValue(id, out var sp))
            {
                rawPos = (sp.X, sp.Y);
            }
            else if (presets.TryGetValue(id, out var pp))
            {
                rawPos = pp;
            }

            (double X, double Y)? pos = null;
            if (rawPos.HasValue)
            {
                var clamped = ClampWidgetPosition(rawPos.Value.X, rawPos.Value.Y, meta.Width, meta.Height, boundsW, boundsH, inverted);
                if (!HasAnyCollision(clamped.X, clamped.Y, meta.Width, meta.Height, occupiedObstacles))
                {
                    pos = clamped;
                }
                else
                {
                    pos = FindClosestNonCollidingCandidate(
                        clamped, clamped.X, clamped.Y, meta.Width, meta.Height,
                        occupiedObstacles, occupiedObstacles, boundsW, boundsH, inverted)
                        ?? FindOpenWidgetPosition(id, occupied, boundsW, boundsH, inverted, iconObstacles);
                }
            }
            else
            {
                pos = FindOpenWidgetPosition(id, occupied, boundsW, boundsH, inverted, iconObstacles);
            }

            if (pos == null)
            {
                pos = ClampWidgetPosition(
                    WidgetSnapEdgePad + (occupied.Count % 4) * 32,
                    (inverted ? WidgetDockZoneH : 0) + WidgetSnapEdgePad + (occupied.Count % 3) * 32,
                    meta.Width, meta.Height, boundsW, boundsH, inverted);
            }

            var rect = new WidgetLayoutRect(id, pos.Value.X, pos.Value.Y, meta.Width, meta.Height);
            occupied.Add(rect);
            occupiedObstacles.Add(new LayoutObstacle(rect.X, rect.Y, rect.Width, rect.Height, "widget"));
        }

        return occupied;
    }
}
