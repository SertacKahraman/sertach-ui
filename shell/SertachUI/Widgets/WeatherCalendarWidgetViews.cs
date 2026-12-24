using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using SertachUI.Services;
using static SertachUI.Widgets.WidgetVisualHelper;
using Brushes = System.Windows.Media.Brushes;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Path = System.Windows.Shapes.Path;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Widgets;

// 7. Physical Tear-Off Desk Calendar (158×158)
internal sealed class CalendarWidgetView : BaseWidgetView
{
    public override string WidgetId => "calendar";

    private readonly bool _isPreview;
    private readonly TextBlock _monthBtnText;
    private readonly StackPanel _navPanel;
    private readonly UniformGrid _grid;
    private int _monthOffset;

    public CalendarWidgetView(bool isPreview)
    {
        _isPreview = isPreview;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Border
        {
            Background = Solid("#FF3B30"),
            BorderBrush = SolidAlpha(26, 0, 0, 0),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 7, 10, 7),
        };
        var headerGrid = new Grid();
        _monthBtnText = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 10.2,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var monthBtn = CreatePlainButton(_monthBtnText, () => { _monthOffset = 0; RenderMonth(); },
            radius: new CornerRadius(4), padding: new Thickness(1, 0, 1, 0));
        monthBtn.HorizontalAlignment = HorizontalAlignment.Left;
        headerGrid.Children.Add(monthBtn);

        _navPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0,
        };
        if (!_isPreview)
        {
            _navPanel.Children.Add(CreatePlainButton(
                MakeFluentGlyph("\uE76B", 8.5, SolidAlpha(220, 255, 255, 255)),
                () => { _monthOffset--; RenderMonth(); },
                hoverBg: SolidAlpha(48, 0, 0, 0), radius: new CornerRadius(8), width: 16, height: 16,
                toolTip: Loc.T("widgets.prevMonth")));
            _navPanel.Children.Add(CreatePlainButton(
                MakeFluentGlyph("\uE76C", 8.5, SolidAlpha(220, 255, 255, 255)),
                () => { _monthOffset++; RenderMonth(); },
                hoverBg: SolidAlpha(48, 0, 0, 0), radius: new CornerRadius(8), width: 16, height: 16,
                toolTip: Loc.T("widgets.nextMonth")));
        }
        headerGrid.Children.Add(_navPanel);
        header.Child = headerGrid;
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        _grid = new UniformGrid { Columns = 7, Margin = new Thickness(9, 5, 9, 8) };
        Grid.SetRow(_grid, 1);
        root.Children.Add(_grid);

        var card = CreateCardShell(158, 158, MattePaperBrush, MattePaperBorder, 26, lightShadow: true);
        card.Child = root;
        if (!_isPreview)
        {
            card.MouseEnter += (_, _) => _navPanel.Opacity = 1;
            card.MouseLeave += (_, _) => _navPanel.Opacity = 0;
        }
        Root = card;
        RenderMonth();
    }

    private void RenderMonth()
    {
        var now = DateTime.Today;
        var view = new DateTime(now.Year, now.Month, 1).AddMonths(_monthOffset);
        var cul = GetCurrentCulture();
        bool isCur = view.Year == now.Year && view.Month == now.Month;

        string monthName = view.ToString("MMMM", cul);
        _monthBtnText.Text = (isCur ? monthName : $"{monthName} {view.Year}").ToUpper(cul);

        _grid.Children.Clear();

        // Weekday headers Mon..Sun
        var monday = new DateTime(2024, 1, 1);
        for (int i = 0; i < 7; i++)
        {
            string wd = monday.AddDays(i).ToString("ddd", cul);
            if (wd.Length > 1) wd = wd[..1].ToUpper(cul);
            _grid.Children.Add(new TextBlock
            {
                Text = wd,
                FontFamily = UiFont,
                FontSize = 8.4,
                FontWeight = FontWeights.Bold,
                Foreground = i >= 5 ? Solid("#94A3B8") : Solid("#64748B"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        int offset = ((int)view.DayOfWeek + 6) % 7;
        int days = DateTime.DaysInMonth(view.Year, view.Month);
        for (int i = 0; i < offset; i++) _grid.Children.Add(new Border());

        for (int d = 1; d <= days; d++)
        {
            bool isToday = isCur && d == now.Day;
            int col = (offset + d - 1) % 7;
            var cell = new Border
            {
                Width = 17,
                Height = 17,
                CornerRadius = new CornerRadius(8.5),
                Background = isToday ? Solid("#FF3B30") : Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = d.ToString(),
                    FontFamily = UiFont,
                    FontSize = 9.2,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = isToday ? Brushes.White : col >= 5 ? Solid("#94A3B8") : Solid("#1E293B"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            _grid.Children.Add(cell);
        }
    }

    public override void OnLocaleOrSettingsUpdated() => RenderMonth();
}

// 8. Bold Crimson Today Date Card (158×158)
internal sealed class TodayDateWidgetView : BaseWidgetView
{
    public override string WidgetId => "today-date";

    private readonly TextBlock _weekday;
    private readonly TextBlock _dayNum;
    private readonly TextBlock _monthYear;

    public TodayDateWidgetView()
    {
        var grid = new Grid { Margin = new Thickness(16) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _weekday = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            Foreground = Solid("#FFE4E6"),
        };
        _dayNum = new TextBlock
        {
            FontFamily = DisplayFont,
            FontSize = 60,
            FontWeight = FontWeights.ExtraBold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, -4, 0, -4),
        };
        _monthYear = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = SolidAlpha(230, 255, 228, 230),
        };
        Grid.SetRow(_weekday, 0);
        Grid.SetRow(_dayNum, 1);
        Grid.SetRow(_monthYear, 2);
        grid.Children.Add(_weekday);
        grid.Children.Add(_dayNum);
        grid.Children.Add(_monthYear);

        var bg = MakeAngleGradient(150, (0, "#FF3B30"), (1, "#E11D48"));
        var card = CreateCardShell(158, 158, bg, SolidAlpha(56, 255, 255, 255), 26);
        card.Child = grid;
        Root = card;
        Refresh();
    }

    private void Refresh()
    {
        var now = DateTime.Today;
        var cul = GetCurrentCulture();
        string wd = now.ToString("dddd", cul);
        _weekday.Text = char.ToUpper(wd[0], cul) + wd[1..];
        _dayNum.Text = now.Day.ToString();
        string my = now.ToString("MMM yyyy", cul);
        _monthYear.Text = char.ToUpper(my[0], cul) + my[1..];
    }

    public override void OnLocaleOrSettingsUpdated() => Refresh();
}

// 9. Auto-Location Weather Widget (158×158)
internal sealed class WeatherWidgetView : BaseWidgetView
{
    public override string WidgetId => "weather";

    private readonly WeatherService _weather;
    private readonly Func<string> _unitProvider;
    private readonly RoundedCard _card;
    private readonly TextBlock _city;
    private readonly TextBlock _temp;
    private readonly Border _iconHost;
    private readonly TextBlock _desc;
    private readonly TextBlock _highLow;
    private readonly Canvas _ambient;

    public WeatherWidgetView(WeatherService weather, Func<string> unitProvider)
    {
        _weather = weather;
        _unitProvider = unitProvider;

        var layer = new Grid();
        _ambient = new Canvas { IsHitTestVisible = false };
        layer.Children.Add(_ambient);

        var content = new Grid { Margin = new Thickness(14) };
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new StackPanel();
        var cityRow = new StackPanel { Orientation = Orientation.Horizontal };
        _city = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 12.8,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            MaxWidth = 114,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        cityRow.Children.Add(_city);
        cityRow.Children.Add(CreateNavigationArrowIcon(9.0));
        _temp = new TextBlock
        {
            FontFamily = DisplayFont,
            FontSize = 40,
            FontWeight = FontWeights.Light,
            Foreground = Brushes.White,
            Margin = new Thickness(0, -2, 0, 0),
        };
        top.Children.Add(cityRow);
        top.Children.Add(_temp);
        Grid.SetRow(top, 0);
        content.Children.Add(top);

        var bot = new StackPanel();
        _iconHost = new Border { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 3) };
        _desc = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 11.2,
            FontWeight = FontWeights.Medium,
            Foreground = SolidAlpha(242, 255, 255, 255),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _highLow = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 10.2,
            FontWeight = FontWeights.Medium,
            Foreground = SolidAlpha(218, 255, 255, 255),
            Margin = new Thickness(0, 2, 0, 0),
        };
        bot.Children.Add(_iconHost);
        bot.Children.Add(_desc);
        bot.Children.Add(_highLow);
        Grid.SetRow(bot, 2);
        content.Children.Add(bot);

        layer.Children.Add(content);
        _card = CreateCardShell(158, 158, ResolveWeatherBrush(1, true), SolidAlpha(46, 255, 255, 255), 26);
        _card.Child = layer;
        Root = _card;

        _weather.WeatherChanged += OnWeatherUpdated;
        Render(_weather.Current);
    }

    private void OnWeatherUpdated(WeatherSnapshot snap) => Render(snap);

    private void Render(WeatherSnapshot w)
    {
        string unit = _unitProvider();
        _card.Background = ResolveWeatherBrush(w.Code, w.IsDay);
        _card.BorderBrush = w.IsDay ? SolidAlpha(44, 255, 255, 255) : SolidAlpha(32, 255, 255, 255);
        _city.Text = w.City;
        _temp.Text = $"{WeatherService.ToUnitTemp(w.TempC, unit)}°";
        _iconHost.Child = CreateMatteWeatherIcon(w.Code, w.IsDay, 30, 26);
        _desc.Text = WeatherService.DescribeWeatherCode(w.Code);
        _highLow.Text = Loc.T("widgets.weatherHighLow",
            WeatherService.ToUnitTemp(w.HighC, unit),
            WeatherService.ToUnitTemp(w.LowC, unit));

        _ambient.Children.Clear();
        if (w.Code is (>= 51 and <= 67) or (>= 80 and <= 82) or >= 95)
        {
            foreach (var (lx, ty, len) in new[] { (24.0, 10.0, 16.0), (46.0, 28.0, 14.0), (72.0, 8.0, 18.0), (96.0, 34.0, 15.0), (118.0, 18.0, 14.0), (138.0, 42.0, 16.0) })
            {
                var drop = new Line { X1 = lx, Y1 = ty, X2 = lx - 2.5, Y2 = ty + len, Stroke = SolidAlpha(90, 224, 242, 254), StrokeThickness = 1.3, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                _ambient.Children.Add(drop);
            }
        }
        else if (w.Code is >= 71 and <= 77)
        {
            foreach (var (lx, ty) in new[] { (26.0, 16.0), (54.0, 36.0), (88.0, 18.0), (116.0, 42.0), (138.0, 24.0) })
            {
                var fl = new Ellipse { Width = 4.5, Height = 4.5, Fill = SolidAlpha(165, 255, 255, 255) };
                Canvas.SetLeft(fl, lx); Canvas.SetTop(fl, ty);
                _ambient.Children.Add(fl);
            }
        }
        else if (w.IsDay && w.Code <= 1)
        {
            var halo = new Ellipse { Width = 84, Height = 84, Fill = SolidAlpha(60, 255, 225, 125) };
            Canvas.SetRight(halo, -24); Canvas.SetTop(halo, -24);
            _ambient.Children.Add(halo);
        }
        else if (!w.IsDay && w.Code <= 2)
        {
            foreach (var (r, t) in new[] { (26.0, 16.0), (14.0, 34.0), (48.0, 26.0), (32.0, 52.0) })
            {
                var st = new Ellipse { Width = 3, Height = 3, Fill = SolidAlpha(200, 255, 255, 255) };
                Canvas.SetRight(st, r); Canvas.SetTop(st, t);
                _ambient.Children.Add(st);
            }
        }
    }

    public override void OnLocaleOrSettingsUpdated() => Render(_weather.Current);
    public override void Dispose() => _weather.WeatherChanged -= OnWeatherUpdated;
}

// 10. 5-Day Auto-Location Weather Forecast (330×158)
internal sealed class WeatherForecastWidgetView : BaseWidgetView
{
    public override string WidgetId => "weather-forecast";

    private readonly WeatherService _weather;
    private readonly Func<string> _unitProvider;
    private readonly RoundedCard _card;
    private readonly TextBlock _city;
    private readonly TextBlock _desc;
    private readonly TextBlock _humidity;
    private readonly TextBlock _wind;
    private readonly TextBlock _temp;
    private readonly UniformGrid _daysGrid;

    public WeatherForecastWidgetView(WeatherService weather, Func<string> unitProvider)
    {
        _weather = weather;
        _unitProvider = unitProvider;

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid();
        var left = new StackPanel();
        var cityRow = new StackPanel { Orientation = Orientation.Horizontal };
        _city = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            MaxWidth = 140,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        cityRow.Children.Add(_city);
        cityRow.Children.Add(CreateNavigationArrowIcon(9.0));
        _desc = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Foreground = SolidAlpha(205, 255, 255, 255),
        };
        left.Children.Add(cityRow);
        left.Children.Add(_desc);
        header.Children.Add(left);

        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        _humidity = new TextBlock { FontFamily = UiFont, FontSize = 10, FontWeight = FontWeights.Medium, Foreground = SolidAlpha(200, 255, 255, 255), HorizontalAlignment = HorizontalAlignment.Right };
        _wind = new TextBlock { FontFamily = UiFont, FontSize = 10, FontWeight = FontWeights.Medium, Foreground = SolidAlpha(200, 255, 255, 255), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0) };
        meta.Children.Add(_humidity);
        meta.Children.Add(_wind);
        _temp = new TextBlock { FontFamily = DisplayFont, FontSize = 35, FontWeight = FontWeights.Light, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(meta);
        right.Children.Add(_temp);
        header.Children.Add(right);

        Grid.SetRow(header, 0);
        root.Children.Add(header);

        _daysGrid = new UniformGrid { Columns = 5, Margin = new Thickness(0, 10, 0, 0) };
        Grid.SetRow(_daysGrid, 1);
        root.Children.Add(_daysGrid);

        _card = CreateCardShell(330, 158, ResolveWeatherBrush(1, true), SolidAlpha(46, 255, 255, 255), 26);
        _card.Child = root;
        Root = _card;

        _weather.WeatherChanged += OnWeatherUpdated;
        Render(_weather.Current);
    }

    private void OnWeatherUpdated(WeatherSnapshot snap) => Render(snap);

    private void Render(WeatherSnapshot w)
    {
        string unit = _unitProvider();
        var cul = GetCurrentCulture();
        _card.Background = ResolveWeatherBrush(w.Code, w.IsDay);
        _card.BorderBrush = w.IsDay ? SolidAlpha(44, 255, 255, 255) : SolidAlpha(32, 255, 255, 255);
        _city.Text = w.City;
        _desc.Text = WeatherService.DescribeWeatherCode(w.Code);
        _humidity.Text = $"💧 {w.Humidity}%";
        _wind.Text = $"💨 {w.WindKmh} km/h";
        _temp.Text = $"{WeatherService.ToUnitTemp(w.TempC, unit)}°";

        _daysGrid.Children.Clear();
        var list = w.Daily.Count > 0 ? w.Daily.Take(5).ToList() : Enumerable.Range(0, 5).Select(i =>
            new DailyWeatherItem { DateIso = DateTime.Today.AddDays(i).ToString("yyyy-MM-dd"), Code = w.Code, HighC = w.HighC, LowC = w.LowC }).ToList();

        foreach (var d in list)
        {
            string lbl = DateTime.TryParseExact(d.DateIso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
                ? dt.ToString("ddd", cul)
                : d.DateIso;
            if (lbl.Length > 0) lbl = char.ToUpper(lbl[0], cul) + lbl[1..];

            var st = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            st.Children.Add(new TextBlock
            {
                Text = lbl,
                FontFamily = UiFont,
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = SolidAlpha(205, 255, 255, 255),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            var ic = CreateMatteWeatherIcon(d.Code, true, 22, 20);
            ic.Margin = new Thickness(0, 4, 0, 4);
            st.Children.Add(ic);
            st.Children.Add(new TextBlock
            {
                Text = $"{WeatherService.ToUnitTemp(d.HighC, unit)}°",
                FontFamily = UiFont,
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            _daysGrid.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = SolidAlpha(46, 0, 0, 0),
                Margin = new Thickness(2.5, 0, 2.5, 0),
                Padding = new Thickness(0, 6, 0, 6),
                Child = st,
            });
        }
    }

    public override void OnLocaleOrSettingsUpdated() => Render(_weather.Current);
    public override void Dispose() => _weather.WeatherChanged -= OnWeatherUpdated;
}

// 11. Sunrise / Sunset & Moon Phase Widget (158×158)
internal sealed class SunMoonWidgetView : BaseWidgetView
{
    public override string WidgetId => "sun-moon";

    private readonly WeatherService _weather;
    private readonly TextBlock _city;
    private readonly TextBlock _moonPct;
    private readonly Ellipse _sunDot;
    private readonly TextBlock _sunrise;
    private readonly TextBlock _sunset;

    public SunMoonWidgetView(WeatherService weather)
    {
        _weather = weather;

        var grid = new Grid { Margin = new Thickness(14) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid();
        _city = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = SolidAlpha(218, 254, 243, 199),
            MaxWidth = 82,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _moonPct = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = SolidAlpha(218, 254, 243, 199),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        header.Children.Add(_city);
        header.Children.Add(_moonPct);
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        var arcCanvas = new Canvas { Width = 130, Height = 66, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        arcCanvas.Children.Add(new Line { X1 = 8, Y1 = 58, X2 = 122, Y2 = 58, Stroke = SolidAlpha(52, 255, 255, 255), StrokeThickness = 1 });
        var arc = new Path
        {
            Data = Geometry.Parse("M 17,58 A 48,44 0 0,1 113,58"),
            Stroke = SolidAlpha(62, 255, 255, 255),
            StrokeThickness = 1.6,
            StrokeDashArray = new DoubleCollection { 2.5, 2.5 },
        };
        arcCanvas.Children.Add(arc);
        _sunDot = new Ellipse
        {
            Width = 12,
            Height = 12,
            Fill = Solid("#FCD34D"),
            Stroke = SolidAlpha(220, 255, 255, 255),
            StrokeThickness = 1.5,
        };
        arcCanvas.Children.Add(_sunDot);
        Grid.SetRow(arcCanvas, 1);
        grid.Children.Add(new Viewbox { Stretch = Stretch.Uniform, Child = arcCanvas });
        Grid.SetRow(grid.Children[^1], 1);

        var footer = new Grid();
        _sunrise = new TextBlock { FontFamily = UiFont, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Solid("#FDE68A") };
        _sunset = new TextBlock { FontFamily = UiFont, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Solid("#FED7AA"), HorizontalAlignment = HorizontalAlignment.Right };
        footer.Children.Add(_sunrise);
        footer.Children.Add(_sunset);
        Grid.SetRow(footer, 2);
        grid.Children.Add(footer);

        var bg = MakeAngleGradient(160, (0, "#1E1B4B"), (0.48, "#581C87"), (1, "#9A3412"));
        var card = CreateCardShell(158, 158, bg, SolidAlpha(42, 255, 255, 255), 26);
        card.Child = grid;
        Root = card;

        _weather.WeatherChanged += OnWeatherUpdated;
        Render(_weather.Current);
    }

    private void OnWeatherUpdated(WeatherSnapshot snap) => Render(snap);

    private void Render(WeatherSnapshot w)
    {
        _city.Text = w.City;
        DateTime? sr = DateTime.TryParse(w.SunriseIso, out var srd) ? srd : null;
        DateTime? ss = DateTime.TryParse(w.SunsetIso, out var ssd) ? ssd : null;

        _sunrise.Text = $"↑ {(sr?.ToString("HH:mm") ?? "06:42")}";
        _sunset.Text = $"↓ {(ss?.ToString("HH:mm") ?? "17:58")}";

        double nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        double synodic = 29.53058867;
        double knownNewMoon = new DateTimeOffset(2000, 1, 6, 18, 14, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        double phase = ((((nowMs - knownNewMoon) / 86400000.0) % synodic) + synodic) % synodic / synodic;
        int illumPct = (int)Math.Round(((1.0 - Math.Cos(phase * 2.0 * Math.PI)) / 2.0) * 100.0);
        _moonPct.Text = $"☾ {illumPct}%";

        double progress = w.IsDay ? 0.52 : 0.0;
        if (sr.HasValue && ss.HasValue && ss.Value > sr.Value)
        {
            progress = Math.Clamp((DateTime.Now - sr.Value).TotalSeconds / (ss.Value - sr.Value).TotalSeconds, 0.0, 1.0);
        }
        double angle = Math.PI * (1.0 - progress);
        double dotX = 65 + 48 * Math.Cos(angle);
        double dotY = 58 - 44 * Math.Sin(angle);
        _sunDot.Visibility = w.IsDay ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetLeft(_sunDot, dotX - 6);
        Canvas.SetTop(_sunDot, dotY - 6);
    }

    public override void Dispose() => _weather.WeatherChanged -= OnWeatherUpdated;
}
