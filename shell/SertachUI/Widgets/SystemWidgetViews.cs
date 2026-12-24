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

    public SystemGraphsWidgetView(SystemStatusDto initial)
    {
        _hasLiveSample = initial.CpuPercent > 0 || initial.RamPercent > 0;
        for (int i = 0; i < HistoryLen; i++)
        {
            _cpuHist.Add(initial.CpuPercent);
            _ramHist.Add(initial.RamPercent);
        }

        var root = new Grid { Margin = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var bays = new Grid();
        bays.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bays.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        bays.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var (cpuBay, cpuVal, cpuLine, cpuArea) = CreateSparkBay("CPU", "#F8FAFC");
        var (ramBay, ramVal, ramLine, ramArea) = CreateSparkBay("RAM", "#CBD5E1");
        _cpuVal = cpuVal; _cpuLine = cpuLine; _cpuArea = cpuArea;
        _ramVal = ramVal; _ramLine = ramLine; _ramArea = ramArea;
        Grid.SetColumn(cpuBay, 0);
        Grid.SetColumn(ramBay, 2);
        bays.Children.Add(cpuBay);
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
        _powerPct = new TextBlock { FontFamily = UiFont, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = SolidAlpha(230, 255, 255, 255), VerticalAlignment = VerticalAlignment.Center };
        _powerLabel = new TextBlock { FontFamily = UiFont, FontSize = 10.2, Foreground = SolidAlpha(115, 255, 255, 255), Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        leftPower.Children.Add(batShell);
        leftPower.Children.Add(_powerPct);
        leftPower.Children.Add(_powerLabel);

        var rightNet = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _wifiIcon = new TextBlock { FontFamily = FluentIconFont, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
        _wifiName = new TextBlock { FontFamily = UiFont, FontSize = 10.8, FontWeight = FontWeights.Medium, Foreground = SolidAlpha(200, 255, 255, 255), MaxWidth = 112, TextTrimming = TextTrimming.CharacterEllipsis };
        _wifiPct = new TextBlock { FontFamily = UiFont, FontSize = 9.8, Foreground = SolidAlpha(115, 255, 255, 255), Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        rightNet.Children.Add(_wifiIcon);
        rightNet.Children.Add(_wifiName);
        rightNet.Children.Add(_wifiPct);

        stripGrid.Children.Add(leftPower);
        stripGrid.Children.Add(rightNet);

        var strip = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = Solid("#1A1C22"),
            BorderBrush = SolidAlpha(16, 255, 255, 255),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 10, 0, 0),
            Child = stripGrid,
        };
        Grid.SetRow(strip, 1);
        root.Children.Add(strip);

        var card = CreateCardShell(330, 158, MatteObsidianBrush, MatteObsidianBorder, 26);
        card.Child = root;
        Root = card;
        OnSystemUpdated(initial);
    }

    private static (Border Bay, TextBlock Val, Polyline Line, Polygon Area) CreateSparkBay(string title, string hex)
    {
        var g = new Grid { Margin = new Thickness(10, 8, 10, 8) };
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new Grid();
        head.Children.Add(new TextBlock { Text = title, FontFamily = UiFont, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = SolidAlpha(142, 255, 255, 255), VerticalAlignment = VerticalAlignment.Bottom });
        var val = new TextBlock { FontFamily = DisplayFont, FontSize = 17.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Right };
        head.Children.Add(val);
        Grid.SetRow(head, 0);
        g.Children.Add(head);

        var cv = new Canvas { Width = 128, Height = 50, ClipToBounds = true };
        cv.Children.Add(new Line { X1 = 0, Y1 = 17, X2 = 128, Y2 = 17, Stroke = SolidAlpha(16, 255, 255, 255), StrokeThickness = 0.8, StrokeDashArray = new DoubleCollection { 2, 3 } });
        cv.Children.Add(new Line { X1 = 0, Y1 = 35, X2 = 128, Y2 = 35, Stroke = SolidAlpha(16, 255, 255, 255), StrokeThickness = 0.8, StrokeDashArray = new DoubleCollection { 2, 3 } });

        var area = new Polygon
        {
            Fill = title == "RAM"
                ? MakeAngleGradientColors(180, (0, Color.FromArgb(82, 203, 213, 225)), (1, Color.FromArgb(5, 203, 213, 225)))
                : MakeAngleGradientColors(180, (0, Color.FromArgb(88, 248, 250, 252)), (1, Color.FromArgb(5, 248, 250, 252))),
        };
        var line = new Polyline { Stroke = Solid(hex), StrokeThickness = 1.9, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        cv.Children.Add(area);
        cv.Children.Add(line);
        var vb = new Viewbox { Stretch = Stretch.Fill, Child = cv, Margin = new Thickness(0, 6, 0, 0) };
        Grid.SetRow(vb, 1);
        g.Children.Add(vb);

        var bay = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = Solid("#1A1C22"),
            BorderBrush = SolidAlpha(16, 255, 255, 255),
            BorderThickness = new Thickness(1),
            Child = g,
        };
        return (bay, val, line, area);
    }

    public override void OnSystemUpdated(SystemStatusDto sys)
    {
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

        Color cpuCol = sys.CpuPercent >= 90 ? Hex("#FF453A") : sys.CpuPercent >= 75 ? Hex("#FF9F0A") : Hex("#F8FAFC");
        _cpuLine.Stroke = Freeze(new SolidColorBrush(cpuCol));
        _cpuArea.Fill = MakeAngleGradientColors(180, (0, Color.FromArgb(88, cpuCol.R, cpuCol.G, cpuCol.B)), (1, Color.FromArgb(5, cpuCol.R, cpuCol.G, cpuCol.B)));

        UpdateSpark(_cpuHist, _cpuLine, _cpuArea);
        UpdateSpark(_ramHist, _ramLine, _ramArea);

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

    private static void UpdateSpark(List<int> samples, Polyline line, Polygon area)
    {
        const double w = 128, h = 50, padTop = 5, padBot = 3;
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

    public BatteryPowerWidgetView(SystemStatusDto initial)
    {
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
        var track = new Ellipse { Width = 74, Height = 74, Stroke = SolidAlpha(72, 0, 0, 0), StrokeThickness = 6.5 };
        _arc = new Path { Stroke = Brushes.White, StrokeThickness = 6.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Width = 84, Height = 84 };
        _pctText = new TextBlock { FontFamily = DisplayFont, FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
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
        int pct = Math.Clamp(sys.HasBattery ? sys.BatteryPercent : sys.Muted ? 0 : sys.Volume, 0, 100);
        bool isLow = sys.HasBattery && !sys.BatteryCharging && pct <= 20;
        _card.Background = isLow
            ? MakeAngleGradient(150, (0, "#DC2626"), (1, "#7F1D1D"))
            : MakeAngleGradient(150, (0, "#16A34A"), (1, "#14532D"));
        _title.Text = Loc.T(sys.HasBattery ? "system.battery" : "system.volume");
        _bolt.Visibility = sys.HasBattery && sys.BatteryCharging ? Visibility.Visible : Visibility.Collapsed;
        _pctText.Text = $"{pct}%";
        _foot.Text = sys.HasBattery
            ? (string.IsNullOrWhiteSpace(sys.BatteryRemainingText) ? Loc.T("system.battery") : sys.BatteryRemainingText)
            : (sys.Muted ? Loc.T("system.muted") : $"{Loc.T("system.volume")} {pct}%");

        _arc.Data = BuildArcGeometry(42, 42, 34, pct / 100.0);
    }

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
    private readonly TextBlock _foot;

    public NetworkSpeedWidgetView(SystemStatusDto initial)
    {
        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new StackPanel { Orientation = Orientation.Horizontal };
        _wifiIcon = new TextBlock { FontFamily = FluentIconFont, FontSize = 12, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        _ssid = new TextBlock { FontFamily = UiFont, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Solid("#A7F3D0"), MaxWidth = 108, TextTrimming = TextTrimming.CharacterEllipsis };
        head.Children.Add(_wifiIcon);
        head.Children.Add(_ssid);
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        var rows = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var (dBox, dNum, dUnit) = BuildRow("\uE896", "#34D399", "#A7F3D0");
        var (uBox, uNum, uUnit) = BuildRow("\uE898", "#FCD34D", "#FDE68A");
        _downNum = dNum; _downUnit = dUnit;
        _upNum = uNum; _upUnit = uUnit;
        uBox.Margin = new Thickness(0, 8, 0, 0);
        rows.Children.Add(dBox);
        rows.Children.Add(uBox);
        Grid.SetRow(rows, 1);
        root.Children.Add(rows);

        _foot = new TextBlock { Text = Loc.T("widgetLib.networkSpeed.title"), FontFamily = UiFont, FontSize = 10, FontWeight = FontWeights.Medium, Foreground = SolidAlpha(142, 209, 250, 229) };
        Grid.SetRow(_foot, 2);
        root.Children.Add(_foot);

        var bg = MakeAngleGradient(150, (0, "#064E3B"), (1, "#0A1916"));
        var card = CreateCardShell(158, 158, bg, SolidAlpha(56, 52, 211, 153), 26);
        card.Child = root;
        Root = card;
        OnSystemUpdated(initial);
    }

    private static (Border Box, TextBlock Num, TextBlock Unit) BuildRow(string glyph, string iconHex, string unitHex)
    {
        var g = new Grid { Margin = new Thickness(10, 7, 10, 7) };
        g.Children.Add(new TextBlock { Text = glyph, FontFamily = FluentIconFont, FontSize = 12.5, Foreground = Solid(iconHex), VerticalAlignment = VerticalAlignment.Center });
        var vals = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        var num = new TextBlock { FontFamily = DisplayFont, FontSize = 18.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
        var unit = new TextBlock { FontFamily = UiFont, FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = Solid(unitHex), Margin = new Thickness(3, 0, 0, 2.5), VerticalAlignment = VerticalAlignment.Bottom };
        vals.Children.Add(num);
        vals.Children.Add(unit);
        g.Children.Add(vals);
        return (new Border { CornerRadius = new CornerRadius(12), Background = SolidAlpha(72, 0, 0, 0), Child = g }, num, unit);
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
        _wifiIcon.Text = sys.WifiConnected ? "\uE701" : "\uE871";
        _wifiIcon.Foreground = sys.WifiConnected ? Solid("#34D399") : Solid("#FB7185");
        _ssid.Text = sys.WifiConnected ? (string.IsNullOrWhiteSpace(sys.WifiSsid) ? Loc.T("system.ethernet") : sys.WifiSsid) : Loc.T("system.offline");
        var d = FormatRate(sys.NetDownBps);
        var u = FormatRate(sys.NetUpBps);
        _downNum.Text = d.Num; _downUnit.Text = d.Unit;
        _upNum.Text = u.Num; _upUnit.Text = u.Unit;
    }

    public override void OnLocaleOrSettingsUpdated() => _foot.Text = Loc.T("widgetLib.networkSpeed.title");
}

// 15. Clean Light Matte Storage Drives Widget (330×158)
internal sealed class StorageWidgetView : BaseWidgetView
{
    public override string WidgetId => "storage";
    private static readonly string[] BarHex = { "#FF9F0A", "#30D158", "#6366F1", "#EC4899" };

    private readonly ShellController _controller;
    private readonly bool _isPreview;
    private readonly TextBlock _title;
    private readonly TextBlock _count;
    private readonly StackPanel _list;

    public StorageWidgetView(ShellController controller, SystemStatusDto initial, bool isPreview)
    {
        _controller = controller;
        _isPreview = isPreview;

        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        var lt = new StackPanel { Orientation = Orientation.Horizontal };
        lt.Children.Add(new TextBlock { Text = "\uEDA2", FontFamily = FluentIconFont, FontSize = 12, Foreground = Solid("#475569"), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        _title = new TextBlock { Text = Loc.T("widgetLib.storage.title"), FontFamily = UiFont, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Solid("#1E293B") };
        lt.Children.Add(_title);
        _count = new TextBlock { FontFamily = UiFont, FontSize = 10.2, FontWeight = FontWeights.SemiBold, Foreground = Solid("#94A3B8"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        head.Children.Add(lt);
        head.Children.Add(_count);
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        _list = new StackPanel { Tag = NoDragTag };
        Grid.SetRow(_list, 1);
        root.Children.Add(_list);

        var card = CreateCardShell(330, 158, MattePaperBrush, MattePaperBorder, 26, lightShadow: true);
        card.Child = root;
        Root = card;
        OnSystemUpdated(initial);
    }

    public override void OnSystemUpdated(SystemStatusDto sys)
    {
        var drives = sys.Drives ?? new List<DriveUsageDto>();
        _count.Text = drives.Count > 0 ? $"{drives.Count} {Loc.T("widgets.drivesCount")}" : "";
        _list.Children.Clear();

        if (drives.Count == 0)
        {
            _list.Children.Add(new TextBlock { Text = "C:\\", FontFamily = UiFont, FontSize = 11, Foreground = Solid("#94A3B8"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 32, 0, 0) });
            return;
        }

        for (int i = 0; i < Math.Min(3, drives.Count); i++)
        {
            var d = drives[i];
            string drivePath = d.Name.EndsWith("\\") ? d.Name : d.Name + "\\";
            var sp = new StackPanel();
            var row = new Grid();
            row.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(d.Label) ? d.Name : $"{d.Name} ({d.Label})",
                FontFamily = UiFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Solid("#1E293B"),
                MaxWidth = 175,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            row.Children.Add(new TextBlock
            {
                Text = $"{d.UsedGb:0} / {d.TotalGb:0} GB",
                FontFamily = UiFont,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Solid("#64748B"),
                HorizontalAlignment = HorizontalAlignment.Right,
            });
            sp.Children.Add(row);

            var track = new Grid { Height = 5, Margin = new Thickness(0, 5, 0, 0) };
            track.Children.Add(new Border { CornerRadius = new CornerRadius(2.5), Background = SolidAlpha(180, 203, 213, 225) });
            var fill = new Border
            {
                CornerRadius = new CornerRadius(2.5),
                Background = Solid(d.UsedPercent >= 90 ? "#FF3B30" : BarHex[i % BarHex.Length]),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = Math.Max(8, 282.0 * Math.Clamp(d.UsedPercent, 0, 100) / 100.0),
            };
            track.Children.Add(fill);
            sp.Children.Add(track);

            var btn = CreatePlainButton(sp, () =>
            {
                if (!_isPreview) _controller.DesktopItems.OpenItem(drivePath);
            }, bg: Solid("#F1F5F9"), hoverBg: Solid("#E2E8F0"), radius: new CornerRadius(12), padding: new Thickness(10, 6, 10, 6));
            btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            btn.Margin = new Thickness(0, 0, 0, i < Math.Min(3, drives.Count) - 1 ? 6 : 0);
            _list.Children.Add(btn);
        }
    }

    public override void OnLocaleOrSettingsUpdated() => _title.Text = Loc.T("widgetLib.storage.title");
}

// 16. Colorful Quick Controls 2×2 Widget (158×158)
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

    public QuickControlsWidgetView(ShellController controller, SystemStatusDto initial, bool isPreview)
    {
        _controller = controller;
        _isPreview = isPreview;

        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Rows = 2, Margin = new Thickness(11) };

        (_muteBtn, _muteIcon, _muteText) = BuildTile("\uE767", "100%", "#30D158", "#A7F3D0", () =>
        {
            if (!_isPreview) _controller.ToggleMuteFromBar();
        });
        var (snapBtn, _, snapText) = BuildTile("\uE722", Loc.T("widgets.ctrlSnap"), "#F59E0B", "#FDE68A", () =>
        {
            if (!_isPreview) _controller.TriggerScreenshotFromBar();
        });
        var (lockBtn, _, lockText) = BuildTile("\uE72E", Loc.T("widgets.ctrlLock"), "#6366F1", "#C7D2FE", () =>
        {
            if (!_isPreview) Win32Native.LockWorkStation();
        });
        var (setBtn, _, setText) = BuildTile("\uE713", Loc.T("widgets.ctrlSettings"), "#242731", "#E2E8F0", () =>
        {
            if (!_isPreview) _controller.OpenSettingsWindow(0);
        }, solidDark: true);

        _snapText = snapText; _lockText = lockText; _setText = setText;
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
        string glyph, string label, string baseHex, string fgHex, Action onClick, bool solidDark = false)
    {
        var baseCol = Hex(baseHex);
        var bg = solidDark ? Solid(baseHex) : Freeze(new SolidColorBrush(Color.FromArgb(56, baseCol.R, baseCol.G, baseCol.B)));
        var hov = solidDark ? Solid("#2E3240") : Freeze(new SolidColorBrush(Color.FromArgb(84, baseCol.R, baseCol.G, baseCol.B)));
        var brd = solidDark ? SolidAlpha(30, 255, 255, 255) : Freeze(new SolidColorBrush(Color.FromArgb(78, baseCol.R, baseCol.G, baseCol.B)));

        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var ic = new TextBlock { Text = glyph, FontFamily = FluentIconFont, FontSize = 18, Foreground = Solid(fgHex), HorizontalAlignment = HorizontalAlignment.Center };
        var lb = new TextBlock { Text = label, FontFamily = UiFont, FontSize = 9.8, FontWeight = FontWeights.SemiBold, Foreground = Solid(fgHex), Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(ic);
        sp.Children.Add(lb);

        var btn = CreatePlainButton(sp, onClick, bg: bg, hoverBg: hov, borderBrush: brd, borderThickness: 1, radius: new CornerRadius(17));
        btn.Margin = new Thickness(3.5);
        return (btn, ic, lb);
    }

    public override void OnSystemUpdated(SystemStatusDto sys)
    {
        var c = sys.Muted ? Hex("#F43F5E") : Hex("#10B981");
        var fg = sys.Muted ? Solid("#FECDD3") : Solid("#A7F3D0");
        _muteBtn.Background = Freeze(new SolidColorBrush(Color.FromArgb(sys.Muted ? (byte)64 : (byte)56, c.R, c.G, c.B)));
        _muteBtn.BorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(84, c.R, c.G, c.B)));
        _muteIcon.Text = sys.Muted ? "\uE74F" : "\uE767";
        _muteIcon.Foreground = fg;
        _muteText.Foreground = fg;
        _muteText.Text = sys.Muted ? Loc.T("system.muted") : $"{sys.Volume}%";
    }

    public override void OnLocaleOrSettingsUpdated()
    {
        _snapText.Text = Loc.T("widgets.ctrlSnap");
        _lockText.Text = Loc.T("widgets.ctrlLock");
        _setText.Text = Loc.T("widgets.ctrlSettings");
    }
}
