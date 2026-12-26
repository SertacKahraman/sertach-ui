using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using SertachUI.Models;
using SertachUI.Native;
using SertachUI.Services;
using static SertachUI.Widgets.WidgetVisualHelper;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Path = System.Windows.Shapes.Path;
using Point = System.Windows.Point;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Widgets;

// 12. System Monitor Sparkline Area Graphs (330×158)
internal sealed class SystemGraphsWidgetView : BaseWidgetView
{
    public override string WidgetId => "system-graphs";
    private const int HistoryLen = 22;

    private readonly List<int> _cpuHist = new();
    private readonly List<int> _ramHist = new();
    private bool _hasLiveSample;
    private readonly TextBlock _cpuVal;
    private readonly TextBlock _ramVal;
    private readonly Polyline _cpuLine;
    private readonly Polygon _cpuArea;
    private readonly Polyline _ramLine;
    private readonly Polygon _ramArea;
    private readonly TextBlock _powerPct;
    private readonly TextBlock _powerLabel;
    private readonly Border _powerFill;
    private readonly TextBlock _wifiIcon;
    private readonly TextBlock _wifiName;
    private readonly TextBlock _wifiPct;
    private SystemStatusDto _lastSys;

    public SystemGraphsWidgetView(SystemStatusDto initial)
    {
        _lastSys = initial;
        _hasLiveSample = initial.CpuPercent > 0 || initial.RamPercent > 0;
        for (int i = 0; i < HistoryLen; i++)
        {
            _cpuHist.Add(initial.CpuPercent);
            _ramHist.Add(initial.RamPercent);
        }

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var bays = new Grid { Margin = new Thickness(14, 12, 14, 8) };
        bays.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bays.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(21) });
        bays.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var (cpuBay, cpuVal, cpuLine, cpuArea) = CreateSparkBay("CPU", "#38BDF8");
        var (ramBay, ramVal, ramLine, ramArea) = CreateSparkBay("RAM", "#34D399");
        _cpuVal = cpuVal; _cpuLine = cpuLine; _cpuArea = cpuArea;
        _ramVal = ramVal; _ramLine = ramLine; _ramArea = ramArea;
        var divider = new Border
        {
            Width = 1,
            Background = SolidAlpha(18, 255, 255, 255),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 2),
            IsHitTestVisible = false,
        };
        Grid.SetColumn(cpuBay, 0);
        Grid.SetColumn(divider, 1);
        Grid.SetColumn(ramBay, 2);
        bays.Children.Add(cpuBay);
        bays.Children.Add(divider);
        bays.Children.Add(ramBay);
        Grid.SetRow(bays, 0);
        root.Children.Add(bays);

        var stripGrid = new Grid();
        var leftPower = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _powerFill = new Border { Height = 6, CornerRadius = new CornerRadius(1.5), Background = Solid("#30D158") };
        var batShell = new Border
        {
            Width = 20,
            Height = 11,
            CornerRadius = new CornerRadius(3),
            BorderBrush = SolidAlpha(115, 255, 255, 255),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(1.5),
            Margin = new Thickness(0, 0, 7, 0),
            Child = new Grid { Children = { _powerFill } },
        };
        _powerFill.HorizontalAlignment = HorizontalAlignment.Left;
        _powerPct = EnableTabularNums(new TextBlock { FontFamily = UiFont, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = SolidAlpha(230, 255, 255, 255), VerticalAlignment = VerticalAlignment.Center });
        _powerLabel = new TextBlock { FontFamily = UiFont, FontSize = 10.2, Foreground = SolidAlpha(115, 255, 255, 255), Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        leftPower.Children.Add(batShell);
        leftPower.Children.Add(_powerPct);
        leftPower.Children.Add(_powerLabel);

        var rightNet = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _wifiIcon = new TextBlock { FontFamily = FluentIconFont, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
        _wifiName = new TextBlock { FontFamily = UiFont, FontSize = 10.8, FontWeight = FontWeights.Medium, Foreground = SolidAlpha(200, 255, 255, 255), MaxWidth = 112, TextTrimming = TextTrimming.CharacterEllipsis };
        _wifiPct = EnableTabularNums(new TextBlock { FontFamily = UiFont, FontSize = 9.8, Foreground = SolidAlpha(115, 255, 255, 255), Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        rightNet.Children.Add(_wifiIcon);
        rightNet.Children.Add(_wifiName);
        rightNet.Children.Add(_wifiPct);

        stripGrid.Children.Add(leftPower);
        stripGrid.Children.Add(rightNet);

        var strip = new Border
        {
            BorderBrush = SolidAlpha(16, 255, 255, 255),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 8, 14, 10),
            Child = stripGrid,
        };
        Grid.SetRow(strip, 1);
        root.Children.Add(strip);

        var card = CreateCardShell(330, 158, MatteObsidianBrush, MatteObsidianBorder, 26);
        card.Child = root;
        Root = card;
        OnSystemUpdated(initial);
    }

    private static (Grid Bay, TextBlock Val, Polyline Line, Polygon Area) CreateSparkBay(string title, string hex)
    {
        var g = new Grid();
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new Grid();
        head.Children.Add(new TextBlock { Text = title, FontFamily = UiFont, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = SolidAlpha(140, 255, 255, 255), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2) });
        var val = EnableTabularNums(new TextBlock { FontFamily = DisplayFont, FontSize = 18, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom });
        head.Children.Add(val);
        Grid.SetRow(head, 0);
        g.Children.Add(head);

        var cv = new Canvas { Width = 128, Height = 54, ClipToBounds = true };
        cv.Children.Add(new Line { X1 = 0, Y1 = 18, X2 = 128, Y2 = 18, Stroke = SolidAlpha(14, 255, 255, 255), StrokeThickness = 0.8, StrokeDashArray = new DoubleCollection { 2, 3 } });
        cv.Children.Add(new Line { X1 = 0, Y1 = 36, X2 = 128, Y2 = 36, Stroke = SolidAlpha(14, 255, 255, 255), StrokeThickness = 0.8, StrokeDashArray = new DoubleCollection { 2, 3 } });

        var baseCol = Hex(hex);
        var area = new Polygon
        {
            Fill = MakeAngleGradientColors(180, (0, Color.FromArgb(68, baseCol.R, baseCol.G, baseCol.B)), (1, Color.FromArgb(4, baseCol.R, baseCol.G, baseCol.B))),
        };
        var line = new Polyline { Stroke = Solid(hex), StrokeThickness = 1.9, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        cv.Children.Add(area);
        cv.Children.Add(line);
        var vb = new Viewbox { Stretch = Stretch.Fill, Child = cv, Margin = new Thickness(0, 8, 0, 0) };
        Grid.SetRow(vb, 1);
        g.Children.Add(vb);

        return (g, val, line, area);
    }

    public override void OnSystemUpdated(SystemStatusDto sys)
    {
        _lastSys = sys;
        int cpu = Math.Clamp(sys.CpuPercent, 0, 100);
        int ram = Math.Clamp(sys.RamPercent, 0, 100);
        if (!_hasLiveSample && (cpu > 0 || ram > 0))
        {
            _hasLiveSample = true;
            for (int i = 0; i < HistoryLen; i++)
            {
                _cpuHist[i] = cpu;
                _ramHist[i] = ram;
            }
        }
        else
        {
            _cpuHist.Add(cpu);
            if (_cpuHist.Count > HistoryLen) _cpuHist.RemoveAt(0);
            _ramHist.Add(ram);
            if (_ramHist.Count > HistoryLen) _ramHist.RemoveAt(0);
        }

        _cpuVal.Text = $"{Math.Clamp(sys.CpuPercent, 0, 100)}%";
        _ramVal.Text = $"{Math.Clamp(sys.RamPercent, 0, 100)}%";

        Color cpuCol = sys.CpuPercent >= 90 ? Hex("#FF453A") : sys.CpuPercent >= 75 ? Hex("#FF9F0A") : Hex("#38BDF8");
        _cpuLine.Stroke = Freeze(new SolidColorBrush(cpuCol));
        _cpuArea.Fill = MakeAngleGradientColors(180, (0, Color.FromArgb(68, cpuCol.R, cpuCol.G, cpuCol.B)), (1, Color.FromArgb(4, cpuCol.R, cpuCol.G, cpuCol.B)));

        Color ramCol = sys.RamPercent >= 85 ? Hex("#FF9F0A") : Hex("#34D399");
        _ramLine.Stroke = Freeze(new SolidColorBrush(ramCol));
        _ramArea.Fill = MakeAngleGradientColors(180, (0, Color.FromArgb(62, ramCol.R, ramCol.G, ramCol.B)), (1, Color.FromArgb(4, ramCol.R, ramCol.G, ramCol.B)));

        UpdateSpark(_cpuHist, _cpuLine, _cpuArea);
        UpdateSpark(_ramHist, _ramLine, _ramArea);
        UpdateFooterText(sys);
    }

    private void UpdateFooterText(SystemStatusDto sys)
    {
        int pct = sys.HasBattery ? sys.BatteryPercent : sys.Muted ? 0 : sys.Volume;
        _powerPct.Text = $"{pct}%";
        _powerLabel.Text = Loc.T(sys.HasBattery ? "system.battery" : "system.volume");
        _powerFill.Width = Math.Max(2, 15.0 * Math.Clamp(pct, 0, 100) / 100.0);
        _powerFill.Background = sys.HasBattery
            ? (!sys.BatteryCharging && sys.BatteryPercent <= 15 ? Solid("#FF453A")
                : !sys.BatteryCharging && sys.BatteryPercent <= 25 ? Solid("#FF9F0A") : Solid("#30D158"))
            : (sys.Muted ? Solid("#64748B") : Solid("#30D158"));

        _wifiIcon.Text = sys.WifiConnected ? "\uE701" : "\uE871";
        _wifiIcon.Foreground = sys.WifiConnected ? Solid("#30D158") : SolidAlpha(105, 255, 255, 255);
        _wifiName.Text = sys.WifiConnected ? (string.IsNullOrWhiteSpace(sys.WifiSsid) ? Loc.T("system.ethernet") : sys.WifiSsid) : Loc.T("system.offline");
        _wifiPct.Text = sys.WifiConnected && sys.WifiSignalPercent > 0 ? $"{sys.WifiSignalPercent}%" : "";
    }

    public override void OnLocaleOrSettingsUpdated() => UpdateFooterText(_lastSys);

    private static void UpdateSpark(List<int> samples, Polyline line, Polygon area)
    {
        const double w = 128, h = 54, padTop = 5, padBot = 3;
        double usableH = h - padTop - padBot;
        var lp = new PointCollection(samples.Count);
        var ap = new PointCollection(samples.Count + 2);
        for (int i = 0; i < samples.Count; i++)
        {
            double x = samples.Count > 1 ? (double)i / (samples.Count - 1) * w : w;
            double y = padTop + usableH * (1.0 - Math.Clamp(samples[i], 0, 100) / 100.0);
            lp.Add(new Point(x, y));
            ap.Add(new Point(x, y));
        }
        ap.Add(new Point(w, h));
        ap.Add(new Point(0, h));
        line.Points = lp;
        area.Points = ap;
    }
}

// 13. Vibrant Apple Green Battery Power Gauge (158×158)
internal sealed class BatteryPowerWidgetView : BaseWidgetView
{
    public override string WidgetId => "battery-power";

    private readonly RoundedCard _card;
    private readonly TextBlock _title;
    private readonly TextBlock _bolt;
    private readonly Path _arc;
    private readonly TextBlock _pctText;
    private readonly TextBlock _foot;
    private SystemStatusDto _lastSys;

    public BatteryPowerWidgetView(SystemStatusDto initial)
    {
        _lastSys = initial;
        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new Grid();
        _title = new TextBlock { FontFamily = UiFont, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = SolidAlpha(218, 255, 255, 255) };
        _bolt = new TextBlock { Text = "\uE945", FontFamily = FluentIconFont, FontSize = 12, Foreground = Solid("#FCD34D"), HorizontalAlignment = HorizontalAlignment.Right };
        head.Children.Add(_title);
        head.Children.Add(_bolt);
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        var ringHost = new Grid { Width = 84, Height = 84, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var track = new Ellipse { Width = 74.5, Height = 74.5, Stroke = SolidAlpha(72, 0, 0, 0), StrokeThickness = 6.5 };
        _arc = new Path { Stroke = Brushes.White, StrokeThickness = 6.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Width = 84, Height = 84 };
        _pctText = EnableTabularNums(new TextBlock { FontFamily = DisplayFont, FontSize = 21, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        ringHost.Children.Add(track);
        ringHost.Children.Add(_arc);
        ringHost.Children.Add(_pctText);
        Grid.SetRow(ringHost, 1);
        root.Children.Add(ringHost);

        _foot = new TextBlock { FontFamily = UiFont, FontSize = 10.2, FontWeight = FontWeights.Medium, Foreground = SolidAlpha(210, 255, 255, 255), TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetRow(_foot, 2);
        root.Children.Add(_foot);

        _card = CreateCardShell(158, 158, MakeAngleGradient(150, (0, "#16A34A"), (1, "#14532D")), SolidAlpha(46, 255, 255, 255), 26);
        _card.Child = root;
        Root = _card;
        OnSystemUpdated(initial);
    }

    public override void OnSystemUpdated(SystemStatusDto sys)
    {
        _lastSys = sys;
        int pct = Math.Clamp(sys.HasBattery ? sys.BatteryPercent : sys.Muted ? 0 : sys.Volume, 0, 100);
        bool isLow = sys.HasBattery && !sys.BatteryCharging && pct <= 20;
        bool isWarn = sys.HasBattery && !sys.BatteryCharging && pct is > 20 and <= 30;
        _card.Background = isLow
            ? MakeAngleGradient(150, (0, "#DC2626"), (1, "#7F1D1D"))
            : isWarn
                ? MakeAngleGradient(150, (0, "#D97706"), (1, "#78350F"))
                : MakeAngleGradient(150, (0, "#16A34A"), (1, "#14532D"));
        _title.Text = Loc.T(sys.HasBattery ? "system.battery" : "system.volume");
        _bolt.Visibility = sys.HasBattery && sys.BatteryCharging ? Visibility.Visible : Visibility.Collapsed;
        _pctText.Text = $"{pct}%";
        _foot.Text = sys.HasBattery
            ? (string.IsNullOrWhiteSpace(sys.BatteryRemainingText) ? Loc.T("system.battery") : sys.BatteryRemainingText)
            : (sys.Muted ? Loc.T("system.muted") : Loc.T("system.desktopPower"));

        _arc.Data = BuildArcGeometry(42, 42, 34, pct / 100.0);
    }

    public override void OnLocaleOrSettingsUpdated() => OnSystemUpdated(_lastSys);

    private static Geometry BuildArcGeometry(double cx, double cy, double r, double fraction)
    {
        if (fraction <= 0.005) return Geometry.Empty;
        double angleDeg = Math.Min(359.6, fraction * 360.0);
        double rad = (angleDeg - 90.0) * Math.PI / 180.0;
        var start = new Point(cx, cy - r);
        var end = new Point(cx + r * Math.Cos(rad), cy + r * Math.Sin(rad));
        var seg = new ArcSegment(end, new System.Windows.Size(r, r), 0, angleDeg > 180.0, SweepDirection.Clockwise, true);
        var fig = new PathFigure(start, new[] { seg }, false);
        return Freeze(new PathGeometry(new[] { fig }));
    }
}

// 14. Live Network Speed Meter (158×158)
internal sealed class NetworkSpeedWidgetView : BaseWidgetView
{
    public override string WidgetId => "network-speed";

    private readonly TextBlock _wifiIcon;
    private readonly TextBlock _ssid;
    private readonly TextBlock _downNum;
    private readonly TextBlock _downUnit;
    private readonly TextBlock _upNum;
    private readonly TextBlock _upUnit;
    private SystemStatusDto _lastSys;

    public NetworkSpeedWidgetView(SystemStatusDto initial)
    {
        _lastSys = initial;
        var root = new Grid { Margin = new Thickness(15, 14, 15, 14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new StackPanel { Orientation = Orientation.Horizontal };
        _wifiIcon = new TextBlock { FontFamily = FluentIconFont, FontSize = 12, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        _ssid = new TextBlock { FontFamily = UiFont, FontSize = 11.2, FontWeight = FontWeights.SemiBold, Foreground = Solid("#A7F3D0"), MaxWidth = 108, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        head.Children.Add(_wifiIcon);
        head.Children.Add(_ssid);
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        var rows = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        var (dBox, dNum, dUnit) = BuildRow("\uE896", "#34D399", "#A7F3D0", 22);
        var (uBox, uNum, uUnit) = BuildRow("\uE898", "#FCD34D", "#FDE68A", 18);
        _downNum = dNum; _downUnit = dUnit;
        _upNum = uNum; _upUnit = uUnit;
        var div = new Border
        {
            Height = 1,
            Background = SolidAlpha(28, 167, 243, 208),
            Margin = new Thickness(0, 10, 0, 10),
        };
        rows.Children.Add(dBox);
        rows.Children.Add(div);
        rows.Children.Add(uBox);
        Grid.SetRow(rows, 1);
        root.Children.Add(rows);

        var bg = MakeAngleGradient(150, (0, "#064E3B"), (1, "#0A1916"));
        var card = CreateCardShell(158, 158, bg, SolidAlpha(56, 52, 211, 153), 26);
        card.Child = root;
        Root = card;
        OnSystemUpdated(initial);
    }

    private static (Grid Row, TextBlock Num, TextBlock Unit) BuildRow(string glyph, string iconHex, string unitHex, double numSize)
    {
        var g = new Grid();
        g.Children.Add(new TextBlock { Text = glyph, FontFamily = FluentIconFont, FontSize = 13, Foreground = Solid(iconHex), VerticalAlignment = VerticalAlignment.Center });
        var vals = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        var num = EnableTabularNums(new TextBlock { FontFamily = DisplayFont, FontSize = numSize, FontWeight = FontWeights.Bold, Foreground = Brushes.White });
        var unit = new TextBlock { FontFamily = UiFont, FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = Solid(unitHex), Margin = new Thickness(3.5, 0, 0, numSize > 20 ? 3.5 : 2.5), VerticalAlignment = VerticalAlignment.Bottom };
        vals.Children.Add(num);
        vals.Children.Add(unit);
        g.Children.Add(vals);
        return (g, num, unit);
    }

    private static (string Num, string Unit) FormatRate(double bps)
    {
        if (bps < 1024) return ($"{Math.Round(bps)}", "B/s");
        double kb = bps / 1024.0;
        if (kb < 1024) return (kb < 10 ? kb.ToString("0.0") : $"{Math.Round(kb)}", "KB/s");
        return ((kb / 1024.0).ToString("0.0"), "MB/s");
    }

    public override void OnSystemUpdated(SystemStatusDto sys)
    {
        _lastSys = sys;
        _wifiIcon.Text = sys.WifiConnected ? "\uE701" : "\uE871";
        _wifiIcon.Foreground = sys.WifiConnected ? Solid("#34D399") : Solid("#FB7185");
        _ssid.Text = sys.WifiConnected ? (string.IsNullOrWhiteSpace(sys.WifiSsid) ? Loc.T("system.ethernet") : sys.WifiSsid) : Loc.T("system.offline");
        var d = FormatRate(sys.NetDownBps);
        var u = FormatRate(sys.NetUpBps);
        _downNum.Text = d.Num; _downUnit.Text = d.Unit;
        _upNum.Text = u.Num; _upUnit.Text = u.Unit;
    }

    public override void OnLocaleOrSettingsUpdated() => OnSystemUpdated(_lastSys);
}

// 15. Clean Light Matte Storage Drives Widget (330×158)
internal sealed class StorageWidgetView : BaseWidgetView
{
    public override string WidgetId => "storage";

    private readonly ShellController _controller;
    private readonly bool _isPreview;
    private readonly TextBlock _title;
    private readonly TextBlock _count;
    private readonly StackPanel _list;
    private SystemStatusDto _lastSys;

    public StorageWidgetView(ShellController controller, SystemStatusDto initial, bool isPreview)
    {
        _controller = controller;
        _isPreview = isPreview;
        _lastSys = initial;

        var root = new Grid { Margin = new Thickness(15, 14, 15, 12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        var lt = new StackPanel { Orientation = Orientation.Horizontal };
        lt.Children.Add(new TextBlock { Text = "\uEDA2", FontFamily = FluentIconFont, FontSize = 12, Foreground = Solid("#475569"), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        _title = new TextBlock { Text = Loc.T("widgetLib.storage.title"), FontFamily = UiFont, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Solid("#1E293B") };
        lt.Children.Add(_title);
        _count = EnableTabularNums(new TextBlock { FontFamily = UiFont, FontSize = 10.2, FontWeight = FontWeights.SemiBold, Foreground = Solid("#64748B"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(lt);
        head.Children.Add(_count);
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        _list = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Tag = NoDragTag };
        Grid.SetRow(_list, 1);
        root.Children.Add(_list);

        var card = CreateCardShell(330, 158, MattePaperBrush, MattePaperBorder, 26, lightShadow: true);
        card.Child = root;
        Root = card;
        OnSystemUpdated(initial);
    }

    public override void OnSystemUpdated(SystemStatusDto sys)
    {
        _lastSys = sys;
        var drives = sys.Drives ?? new List<DriveUsageDto>();
        _count.Text = drives.Count > 0 ? $"{drives.Count} {Loc.T("widgets.drivesCount")}" : "";
        _list.Children.Clear();

        if (drives.Count == 0)
        {
            _list.Children.Add(new TextBlock { Text = "C:\\", FontFamily = UiFont, FontSize = 11, Foreground = Solid("#64748B"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 0) });
            return;
        }

        int shown = Math.Min(3, drives.Count);
        bool single = shown == 1;
        for (int i = 0; i < shown; i++)
        {
            var d = drives[i];
            string drivePath = d.Name.EndsWith("\\") ? d.Name : d.Name + "\\";
            double pct = Math.Clamp(d.UsedPercent, 0, 100);
            string barColor = pct >= 90 ? "#DC2626" : pct >= 75 ? "#D97706" : "#2563EB";

            var sp = new StackPanel();
            var row = new Grid();
            row.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(d.Label) ? d.Name : $"{d.Name} ({d.Label})",
                FontFamily = UiFont,
                FontSize = single ? 12.5 : 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Solid("#0F172A"),
                MaxWidth = 172,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var meta = EnableTabularNums(new TextBlock
            {
                Text = single ? $"{d.UsedGb:0} / {d.TotalGb:0} GB · {d.UsedPercent}%" : $"{d.UsedGb:0} / {d.TotalGb:0} GB",
                FontFamily = UiFont,
                FontSize = single ? 11 : 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Solid("#64748B"),
                HorizontalAlignment = HorizontalAlignment.Right,
            });
            row.Children.Add(meta);
            sp.Children.Add(row);

            var track = new Grid { Height = single ? 7 : 5, Margin = new Thickness(0, single ? 9 : 5, 0, 0) };
            track.Children.Add(new Border { CornerRadius = new CornerRadius(single ? 3.5 : 2.5), Background = Solid("#E2E8F0") });
            var fillGrid = new Grid();
            fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.5, pct), GridUnitType.Star) });
            fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, 100 - Math.Max(0.5, pct)), GridUnitType.Star) });
            var fill = new Border
            {
                CornerRadius = new CornerRadius(single ? 3.5 : 2.5),
                Background = Solid(barColor),
            };
            Grid.SetColumn(fill, 0);
            fillGrid.Children.Add(fill);
            track.Children.Add(fillGrid);
            sp.Children.Add(track);

            var btn = CreatePlainButton(sp, () =>
            {
                if (!_isPreview) _controller.DesktopItems.OpenItem(drivePath);
            }, bg: Brushes.Transparent, hoverBg: Solid("#F1F5F9"), radius: new CornerRadius(10), padding: new Thickness(6, single ? 10 : 6, 6, single ? 10 : 6));
            btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;

            if (i < shown - 1)
            {
                var wrap = new Border
                {
                    BorderBrush = Solid("#E2E8F0"),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(0, 0, 0, 2),
                    Margin = new Thickness(0, 0, 0, 2),
                    Child = btn,
                };
                _list.Children.Add(wrap);
            }
            else
            {
                _list.Children.Add(btn);
            }
        }
    }

    public override void OnLocaleOrSettingsUpdated()
    {
        _title.Text = Loc.T("widgetLib.storage.title");
        var drives = _lastSys.Drives ?? new List<DriveUsageDto>();
        _count.Text = drives.Count > 0 ? $"{drives.Count} {Loc.T("widgets.drivesCount")}" : "";
    }
}

// 16. Matte Tactile Quick Controls 2×2 Widget (158×158)
internal sealed class QuickControlsWidgetView : BaseWidgetView
{
    public override string WidgetId => "quick-controls";

    private readonly ShellController _controller;
    private readonly bool _isPreview;
    private readonly System.Windows.Controls.Button _muteBtn;
    private readonly TextBlock _muteIcon;
    private readonly TextBlock _muteText;
    private readonly TextBlock _snapText;
    private readonly TextBlock _lockText;
    private readonly TextBlock _setText;
    private SystemStatusDto _lastSys;

    public QuickControlsWidgetView(ShellController controller, SystemStatusDto initial, bool isPreview)
    {
        _controller = controller;
        _isPreview = isPreview;
        _lastSys = initial;

        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Rows = 2, Margin = new Thickness(10) };

        (_muteBtn, _muteIcon, _muteText) = BuildTile("\uE767", "100%", () =>
        {
            if (!_isPreview) _controller.ToggleMuteFromBar();
        });
        var (snapBtn, _, snapText) = BuildTile("\uE722", Loc.T("widgets.ctrlSnap"), () =>
        {
            if (!_isPreview) _controller.TriggerScreenshotFromBar();
        });
        var (lockBtn, _, lockText) = BuildTile("\uE72E", Loc.T("widgets.ctrlLock"), () =>
        {
            if (!_isPreview) Win32Native.LockWorkStation();
        });
        var (setBtn, _, setText) = BuildTile("\uE713", Loc.T("widgets.ctrlSettings"), () =>
        {
            if (!_isPreview) _controller.OpenSettingsWindow(0);
        });

        _snapText = snapText; _lockText = lockText; _setText = setText;
        EnableTabularNums(_muteText);
        grid.Children.Add(_muteBtn);
        grid.Children.Add(snapBtn);
        grid.Children.Add(lockBtn);
        grid.Children.Add(setBtn);

        var card = CreateCardShell(158, 158, MatteObsidianBrush, MatteObsidianBorder, 26);
        card.Child = grid;
        Root = card;
        OnSystemUpdated(initial);
    }

    private static (System.Windows.Controls.Button Btn, TextBlock Icon, TextBlock Label) BuildTile(
        string glyph, string label, Action onClick)
    {
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 58 };
        var ic = new TextBlock { Text = glyph, FontFamily = FluentIconFont, FontSize = 17, Foreground = Solid("#F1F5F9"), HorizontalAlignment = HorizontalAlignment.Center };
        var lb = new TextBlock { Text = label, FontFamily = UiFont, FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = Solid("#CBD5E1"), Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        sp.Children.Add(ic);
        sp.Children.Add(lb);

        var btn = CreatePlainButton(sp, onClick, bg: Solid("#1D2028"), hoverBg: Solid("#282C38"), borderBrush: SolidAlpha(20, 255, 255, 255), borderThickness: 1, radius: new CornerRadius(14));
        btn.Margin = new Thickness(3);
        return (btn, ic, lb);
    }

    public override void OnSystemUpdated(SystemStatusDto sys)
    {
        _lastSys = sys;
        if (sys.Muted)
        {
            var rose = Hex("#F43F5E");
            _muteBtn.Background = Freeze(new SolidColorBrush(Color.FromArgb(44, rose.R, rose.G, rose.B)));
            _muteBtn.BorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(78, rose.R, rose.G, rose.B)));
            _muteIcon.Text = "\uE74F";
            _muteIcon.Foreground = Solid("#FB7185");
            _muteText.Foreground = Solid("#FECDD3");
            _muteText.Text = Loc.T("system.muted");
        }
        else
        {
            _muteBtn.Background = Solid("#1D2028");
            _muteBtn.BorderBrush = SolidAlpha(20, 255, 255, 255);
            _muteIcon.Text = "\uE767";
            _muteIcon.Foreground = Solid("#34D399");
            _muteText.Foreground = Solid("#CBD5E1");
            _muteText.Text = $"{sys.Volume}%";
        }
    }

    public override void OnLocaleOrSettingsUpdated()
    {
        _snapText.Text = Loc.T("widgets.ctrlSnap");
        _lockText.Text = Loc.T("widgets.ctrlLock");
        _setText.Text = Loc.T("widgets.ctrlSettings");
        if (_lastSys.Muted) _muteText.Text = Loc.T("system.muted");
    }
}
