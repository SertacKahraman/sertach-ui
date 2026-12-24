using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using SertachUI.Services;
using static SertachUI.Widgets.WidgetVisualHelper;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Widgets;

// 1. Flip Clock (158×158)
internal sealed class FlipClockWidgetView : BaseWidgetView
{
    public override string WidgetId => "flip-clock";
    public override bool NeedsSecondTick => true;

    private readonly TextBlock _dateText;
    private readonly TextBlock _hourText;
    private readonly TextBlock _minText;
    private readonly TextBlock _localText;
    private readonly TextBlock _secText;

    public FlipClockWidgetView()
    {
        var rootGrid = new Grid { Margin = new Thickness(14) };
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _dateText = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = SolidAlpha(192, 255, 255, 255),
            Margin = new Thickness(2, 0, 2, 0),
        };
        Grid.SetRow(_dateText, 0);
        rootGrid.Children.Add(_dateText);

        var flaps = new Grid { Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        flaps.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        flaps.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        flaps.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        (_hourText, var hPlate) = BuildFlapPlate();
        (_minText, var mPlate) = BuildFlapPlate();
        Grid.SetColumn(hPlate, 0);
        Grid.SetColumn(mPlate, 2);
        flaps.Children.Add(hPlate);
        flaps.Children.Add(mPlate);
        Grid.SetRow(flaps, 1);
        rootGrid.Children.Add(flaps);

        var footer = new Grid { Margin = new Thickness(2, 0, 2, 0) };
        _localText = new TextBlock
        {
            Text = Loc.T("widgets.clockLocal"),
            FontFamily = UiFont,
            FontSize = 10.5,
            FontWeight = FontWeights.Medium,
            Foreground = SolidAlpha(115, 255, 255, 255),
        };
        _secText = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Solid("#FF9F0A"),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        footer.Children.Add(_localText);
        footer.Children.Add(_secText);
        Grid.SetRow(footer, 2);
        rootGrid.Children.Add(footer);

        var card = CreateCardShell(158, 158, MatteObsidianBrush, MatteObsidianBorder, 26);
        card.Child = rootGrid;
        Root = card;
        TickClock(DateTime.Now);
    }

    private static (TextBlock Digit, Border Plate) BuildFlapPlate()
    {
        var grid = new Grid();
        var bottomShade = new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Height = 37,
            Background = SolidAlpha(46, 0, 0, 0),
            IsHitTestVisible = false,
        };
        var digit = new TextBlock
        {
            Text = "00",
            FontFamily = DisplayFont,
            FontSize = 37,
            FontWeight = FontWeights.Bold,
            Foreground = Solid("#F8FAFC"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var hinge = new Border
        {
            Height = 1.5,
            Background = Solid("#0D0E12"),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        var pinL = new Border
        {
            Width = 3,
            Height = 6,
            CornerRadius = new CornerRadius(0, 2, 2, 0),
            Background = Solid("#2C303A"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        var pinR = new Border
        {
            Width = 3,
            Height = 6,
            CornerRadius = new CornerRadius(2, 0, 0, 2),
            Background = Solid("#2C303A"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        grid.Children.Add(bottomShade);
        grid.Children.Add(digit);
        grid.Children.Add(hinge);
        grid.Children.Add(pinL);
        grid.Children.Add(pinR);

        var plate = new Border
        {
            Height = 74,
            CornerRadius = new CornerRadius(12),
            Background = Solid("#1C1E24"),
            BorderBrush = SolidAlpha(20, 255, 255, 255),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = grid,
        };
        return (digit, plate);
    }

    public override void TickClock(DateTime now)
    {
        _hourText.Text = now.ToString("HH");
        _minText.Text = now.ToString("mm");
        _secText.Text = $":{now:ss}";
        var cul = GetCurrentCulture();
        string d = now.ToString("ddd d MMM", cul);
        _dateText.Text = char.ToUpper(d[0], cul) + d[1..];
    }

    public override void OnLocaleOrSettingsUpdated()
    {
        _localText.Text = Loc.T("widgets.clockLocal");
        TickClock(DateTime.Now);
    }
}

// 2. Classic White-Dial Analog Clock (158×158)
internal sealed class AnalogClockWidgetView : BaseWidgetView
{
    public override string WidgetId => "analog-clock";
    public override bool NeedsSecondTick => true;

    private readonly RotateTransform _hourRot;
    private readonly RotateTransform _minRot;
    private readonly RotateTransform _secRot;
    private readonly TextBlock _dateLabel;

    public AnalogClockWidgetView()
    {
        var cv = new Canvas { Width = 140, Height = 140 };
        var dial = new Ellipse { Width = 130, Height = 130, Fill = Solid("#F8FAFC") };
        Canvas.SetLeft(dial, 5);
        Canvas.SetTop(dial, 5);
        cv.Children.Add(dial);

        // 60 tick marks
        for (int i = 0; i < 60; i++)
        {
            bool isHour = i % 5 == 0;
            var line = new Line
            {
                X1 = 70,
                Y1 = 9,
                X2 = 70,
                Y2 = isHour ? 15.2 : 12.2,
                Stroke = isHour ? Solid("#0F172A") : Solid("#CBD5E1"),
                StrokeThickness = isHour ? 1.8 : 0.9,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                RenderTransform = new RotateTransform(i * 6, 70, 70),
            };
            cv.Children.Add(line);
        }

        // 12 numerals
        for (int i = 0; i < 12; i++)
        {
            int num = i == 0 ? 12 : i;
            double rad = i * 30.0 * Math.PI / 180.0;
            double nx = 70 + 45.5 * Math.Sin(rad);
            double ny = 70 - 45.5 * Math.Cos(rad);
            var tb = new TextBlock
            {
                Text = num.ToString(),
                FontFamily = DisplayFont,
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = Solid("#0F172A"),
                Width = 18,
                TextAlignment = TextAlignment.Center,
            };
            Canvas.SetLeft(tb, nx - 9);
            Canvas.SetTop(tb, ny - 7.5);
            cv.Children.Add(tb);
        }

        _dateLabel = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 7.8,
            FontWeight = FontWeights.SemiBold,
            Foreground = Solid("#64748B"),
            Width = 56,
            TextAlignment = TextAlignment.Center,
        };
        Canvas.SetLeft(_dateLabel, 42);
        Canvas.SetTop(_dateLabel, 89);
        cv.Children.Add(_dateLabel);

        _hourRot = new RotateTransform(0, 70, 70);
        var hourHand = new Border
        {
            Width = 5,
            Height = 36,
            CornerRadius = new CornerRadius(2.5),
            Background = Solid("#0F172A"),
            RenderTransform = _hourRot,
        };
        Canvas.SetLeft(hourHand, 67.5);
        Canvas.SetTop(hourHand, 34);
        _hourRot.CenterX = 2.5;
        _hourRot.CenterY = 36;
        cv.Children.Add(hourHand);

        _minRot = new RotateTransform(0, 1.8, 51);
        var minHand = new Border
        {
            Width = 3.6,
            Height = 51,
            CornerRadius = new CornerRadius(1.8),
            Background = Solid("#1E293B"),
            RenderTransform = _minRot,
        };
        Canvas.SetLeft(minHand, 68.2);
        Canvas.SetTop(minHand, 19);
        cv.Children.Add(minHand);

        _secRot = new RotateTransform(0, 70, 70);
        var secGroup = new Canvas { Width = 140, Height = 140, RenderTransform = _secRot };
        secGroup.Children.Add(new Line
        {
            X1 = 70,
            Y1 = 82,
            X2 = 70,
            Y2 = 14,
            Stroke = Solid("#FF9500"),
            StrokeThickness = 1.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        });
        var pinOuter = new Ellipse { Width = 6.8, Height = 6.8, Fill = Solid("#FF9500") };
        Canvas.SetLeft(pinOuter, 66.6);
        Canvas.SetTop(pinOuter, 66.6);
        secGroup.Children.Add(pinOuter);
        var pinInner = new Ellipse { Width = 2.6, Height = 2.6, Fill = Solid("#F8FAFC") };
        Canvas.SetLeft(pinInner, 68.7);
        Canvas.SetTop(pinInner, 68.7);
        secGroup.Children.Add(pinInner);
        cv.Children.Add(secGroup);

        var card = CreateCardShell(158, 158, MatteObsidianBrush, MatteObsidianBorder, 26);
        card.Padding = new Thickness(9);
        card.Child = new Viewbox { Stretch = Stretch.Uniform, Child = cv };
        Root = card;
        TickClock(DateTime.Now);
    }

    public override void TickClock(DateTime now)
    {
        int sec = now.Second;
        int min = now.Minute;
        int hr = now.Hour % 12;
        _secRot.Angle = sec * 6.0;
        _minRot.Angle = min * 6.0 + sec * 0.1;
        _hourRot.Angle = hr * 30.0 + min * 0.5;
        _dateLabel.Text = now.ToString("d MMM", GetCurrentCulture());
    }

    public override void OnLocaleOrSettingsUpdated() => TickClock(DateTime.Now);
}

// 3. Vibrant Royal Indigo Word Clock (158×158)
internal sealed class WordClockWidgetView : BaseWidgetView
{
    public override string WidgetId => "word-clock";
    public override bool NeedsSecondTick => true;

    private readonly TextBlock _topText;
    private readonly TextBlock _midText;
    private readonly TextBlock _botText;
    private readonly TextBlock _timeText;
    private int _lastMinute = -1;

    public WordClockWidgetView()
    {
        var grid = new Grid { Margin = new Thickness(16) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _topText = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Foreground = SolidAlpha(192, 199, 210, 254),
        };
        Grid.SetRow(_topText, 0);
        grid.Children.Add(_topText);

        _midText = new TextBlock
        {
            FontFamily = DisplayFont,
            FontSize = 27,
            FontWeight = FontWeights.ExtraBold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 29,
        };
        Grid.SetRow(_midText, 1);
        grid.Children.Add(_midText);

        var foot = new Grid();
        _botText = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Foreground = Solid("#FCD34D"),
        };
        _timeText = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 10.5,
            FontWeight = FontWeights.Medium,
            Foreground = SolidAlpha(142, 199, 210, 254),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        foot.Children.Add(_botText);
        foot.Children.Add(_timeText);
        Grid.SetRow(foot, 2);
        grid.Children.Add(foot);

        var bg = MakeAngleGradient(150, (0, "#3730A3"), (1, "#1E1B4B"));
        var card = CreateCardShell(158, 158, bg, SolidAlpha(42, 255, 255, 255), 26);
        card.Child = grid;
        Root = card;
        TickClock(DateTime.Now);
    }

    public override void TickClock(DateTime now)
    {
        if (now.Minute == _lastMinute) return;
        _lastMinute = now.Minute;

        bool isTr = Loc.CurrentCode.StartsWith("tr", StringComparison.OrdinalIgnoreCase);
        int h12 = now.Hour % 12;
        if (h12 == 0) h12 = 12;
        int mins = now.Minute;

        if (isTr)
        {
            string[] trHours = { "", "BİR", "İKİ", "ÜÇ", "DÖRT", "BEŞ", "ALTI", "YEDİ", "SEKİZ", "DOKUZ", "ON", "ON BİR", "ON İKİ" };
            string period = now.Hour < 6 ? "GECE" : now.Hour < 12 ? "SABAH" : now.Hour < 18 ? "ÖĞLE" : "AKŞAM";
            string suffix = "TAM";
            if (mins is >= 5 and < 15) suffix = "ON GEÇİYOR";
            else if (mins is >= 15 and < 25) suffix = "ÇEYREK";
            else if (mins is >= 25 and < 35) suffix = "BUÇUK";
            else if (mins is >= 35 and < 50) suffix = "VAR";
            else if (mins >= 50) suffix = "AZ KALDI";
            _topText.Text = period;
            _midText.Text = trHours[h12];
            _botText.Text = suffix;
        }
        else
        {
            string[] enHours = { "", "ONE", "TWO", "THREE", "FOUR", "FIVE", "SIX", "SEVEN", "EIGHT", "NINE", "TEN", "ELEVEN", "TWELVE" };
            int nextH = (h12 % 12) + 1;
            string prefix = "IT IS";
            string target = enHours[h12];
            string suffix = "O'CLOCK";
            if (mins is >= 10 and < 22) { prefix = "QUARTER PAST"; suffix = ""; }
            else if (mins is >= 22 and < 38) { prefix = "HALF PAST"; suffix = ""; }
            else if (mins is >= 38 and < 52) { prefix = "QUARTER TO"; target = enHours[nextH]; suffix = ""; }
            _topText.Text = prefix;
            _midText.Text = target;
            _botText.Text = string.IsNullOrEmpty(suffix) ? now.ToString("HH:mm") : suffix;
        }
        _timeText.Text = now.ToString("HH:mm");
    }

    public override void OnLocaleOrSettingsUpdated()
    {
        _lastMinute = -1;
        TickClock(DateTime.Now);
    }
}

// 4. World Clock Widget (330×158)
internal sealed class WorldClockWidgetView : BaseWidgetView
{
    public override string WidgetId => "world-clock";
    public override bool NeedsSecondTick => true;

    private static readonly (string Name, string Iana, string Win)[] Presets =
    {
        ("Tokyo", "Asia/Tokyo", "Tokyo Standard Time"),
        ("London", "Europe/London", "GMT Standard Time"),
        ("New York", "America/New_York", "Eastern Standard Time"),
        ("Paris", "Europe/Paris", "Romance Standard Time"),
        ("Dubai", "Asia/Dubai", "Arabian Standard Time"),
        ("Seoul", "Asia/Seoul", "Korea Standard Time"),
        ("Berlin", "Europe/Berlin", "W. Europe Standard Time"),
        ("Los Angeles", "America/Los_Angeles", "Pacific Standard Time"),
        ("Istanbul", "Europe/Istanbul", "Turkey Standard Time"),
    };

    private readonly WidgetDataStore _store;
    private readonly bool _isPreview;
    private readonly TextBlock _titleText;
    private readonly TextBlock _tapHint;
    private readonly (Border Card, TextBlock Icon, TextBlock DayLabel, TextBlock Time, TextBlock City)[] _slots =
        new (Border Card, TextBlock Icon, TextBlock DayLabel, TextBlock Time, TextBlock City)[3];
    private int _lastMinute = -1;

    public WorldClockWidgetView(WidgetDataStore store, bool isPreview)
    {
        _store = store;
        _isPreview = isPreview;

        var grid = new Grid { Margin = new Thickness(14) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid { Margin = new Thickness(2, 0, 2, 8) };
        _titleText = new TextBlock
        {
            Text = Loc.T("widgetLib.worldClock.title"),
            FontFamily = UiFont,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = SolidAlpha(155, 255, 255, 255),
        };
        _tapHint = new TextBlock
        {
            Text = Loc.T("widgets.worldClockTap"),
            FontFamily = UiFont,
            FontSize = 9.5,
            Foreground = SolidAlpha(102, 255, 255, 255),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        header.Children.Add(_titleText);
        header.Children.Add(_tapHint);
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        var cols = new Grid();
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        for (int i = 0; i < 3; i++)
        {
            int slotIdx = i;
            var inner = new Grid { Margin = new Thickness(9, 10, 9, 10) };
            inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var top = new Grid();
            var icon = new TextBlock { FontFamily = FluentIconFont, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            var dayLbl = new TextBlock
            {
                FontFamily = UiFont,
                FontSize = 9,
                FontWeight = FontWeights.Medium,
                Foreground = SolidAlpha(115, 255, 255, 255),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            top.Children.Add(icon);
            top.Children.Add(dayLbl);
            Grid.SetRow(top, 0);
            inner.Children.Add(top);

            var bot = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
            var timeTb = new TextBlock
            {
                FontFamily = DisplayFont,
                FontSize = 18.5,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
            };
            var cityTb = new TextBlock
            {
                FontFamily = UiFont,
                FontSize = 10.8,
                FontWeight = FontWeights.Medium,
                Foreground = SolidAlpha(192, 255, 255, 255),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0),
            };
            bot.Children.Add(timeTb);
            bot.Children.Add(cityTb);
            Grid.SetRow(bot, 1);
            inner.Children.Add(bot);

            var slotCard = new Border
            {
                CornerRadius = new CornerRadius(16),
                BorderThickness = new Thickness(1),
                Child = inner,
                Cursor = _isPreview ? Cursors.Arrow : Cursors.Hand,
                Tag = NoDragTag,
            };
            if (!_isPreview)
            {
                slotCard.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    CycleSlot(slotIdx);
                };
            }
            _slots[i] = (slotCard, icon, dayLbl, timeTb, cityTb);
            Grid.SetColumn(slotCard, i * 2);
            cols.Children.Add(slotCard);
        }

        Grid.SetRow(cols, 1);
        grid.Children.Add(cols);

        var card = CreateCardShell(330, 158, MatteObsidianBrush, MatteObsidianBorder, 26);
        card.Child = grid;
        Root = card;
        RenderSlots(DateTime.UtcNow);
    }

    private void CycleSlot(int idx)
    {
        var zones = _store.Data.WorldClockZones;
        while (zones.Count < 3) zones.Add(Presets[zones.Count].Iana);
        int curIdx = Array.FindIndex(Presets, p => string.Equals(p.Iana, zones[idx], StringComparison.OrdinalIgnoreCase));
        int nextIdx = (curIdx + 1) % Presets.Length;
        zones[idx] = Presets[nextIdx].Iana;
        _store.Save();
        _lastMinute = -1;
        RenderSlots(DateTime.UtcNow);
    }

    public override void TickClock(DateTime now)
    {
        if (now.Minute == _lastMinute) return;
        _lastMinute = now.Minute;
        RenderSlots(DateTime.UtcNow);
    }

    private void RenderSlots(DateTime utcNow)
    {
        var zones = _store.Data.WorldClockZones;
        for (int i = 0; i < 3; i++)
        {
            string zoneId = i < zones.Count ? zones[i] : Presets[i].Iana;
            var preset = Presets.FirstOrDefault(p => string.Equals(p.Iana, zoneId, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(preset.Name)) preset = Presets[i];

            DateTime local;
            try
            {
                var tz = TimeZoneInfo.FindSystemTimeZoneById(preset.Win);
                local = TimeZoneInfo.ConvertTimeFromUtc(utcNow, tz);
            }
            catch
            {
                try
                {
                    var tz = TimeZoneInfo.FindSystemTimeZoneById(preset.Iana);
                    local = TimeZoneInfo.ConvertTimeFromUtc(utcNow, tz);
                }
                catch
                {
                    local = utcNow;
                }
            }

            bool isDay = local.Hour is >= 6 and < 19;
            var s = _slots[i];
            s.Card.Background = isDay ? Solid("#1D2432") : Solid("#191A22");
            s.Card.BorderBrush = isDay ? SolidAlpha(52, 251, 191, 36) : SolidAlpha(46, 129, 140, 248);
            s.Icon.Text = isDay ? "\uE706" : "\uE708";
            s.Icon.Foreground = isDay ? Solid("#FCD34D") : Solid("#A5B4FC");
            s.DayLabel.Text = isDay ? "DAY" : "NIGHT";
            s.Time.Text = local.ToString("HH:mm");
            s.City.Text = preset.Name;
        }
    }

    public override void OnLocaleOrSettingsUpdated()
    {
        _titleText.Text = Loc.T("widgetLib.worldClock.title");
        _tapHint.Text = Loc.T("widgets.worldClockTap");
        _lastMinute = -1;
        RenderSlots(DateTime.UtcNow);
    }
}

// 5. Emerald-Teal Year Progress Dot Matrix (158×158)
internal sealed class YearProgressWidgetView : BaseWidgetView
{
    public override string WidgetId => "year-progress";

    private readonly TextBlock _yearText;
    private readonly TextBlock _pctText;
    private readonly TextBlock _dayRatioText;
    private readonly TextBlock _daysLeftText;
    private readonly Ellipse[] _dots = new Ellipse[52];

    public YearProgressWidgetView()
    {
        var grid = new Grid { Margin = new Thickness(14) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid();
        _yearText = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            Foreground = SolidAlpha(218, 204, 251, 241),
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 2),
        };
        _pctText = new TextBlock
        {
            FontFamily = DisplayFont,
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        header.Children.Add(_yearText);
        header.Children.Add(_pctText);
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        var matrix = new System.Windows.Controls.Primitives.UniformGrid
        {
            Columns = 13,
            Rows = 4,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 4, 0, 4),
        };
        for (int i = 0; i < 52; i++)
        {
            var dot = new Ellipse
            {
                Width = 5.5,
                Height = 5.5,
                Margin = new Thickness(1.6),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _dots[i] = dot;
            matrix.Children.Add(dot);
        }
        Grid.SetRow(matrix, 1);
        grid.Children.Add(matrix);

        var footer = new Grid();
        _dayRatioText = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 10.5,
            FontWeight = FontWeights.Medium,
            Foreground = SolidAlpha(205, 204, 251, 241),
        };
        _daysLeftText = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 10.5,
            FontWeight = FontWeights.Medium,
            Foreground = SolidAlpha(205, 204, 251, 241),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        footer.Children.Add(_dayRatioText);
        footer.Children.Add(_daysLeftText);
        Grid.SetRow(footer, 2);
        grid.Children.Add(footer);

        var bg = MakeAngleGradient(145, (0, "#0D9488"), (1, "#064E3B"));
        var card = CreateCardShell(158, 158, bg, SolidAlpha(42, 255, 255, 255), 26);
        card.Child = grid;
        Root = card;
        Refresh();
    }

    private void Refresh()
    {
        var now = DateTime.Now;
        int totalDays = DateTime.IsLeapYear(now.Year) ? 366 : 365;
        int dayOfYear = now.DayOfYear;
        int pct = Math.Min(100, (int)Math.Round((double)dayOfYear / totalDays * 100.0));
        int daysLeft = Math.Max(0, totalDays - dayOfYear);
        int lit = (int)Math.Round((double)dayOfYear / totalDays * 52.0);

        _yearText.Text = now.Year.ToString();
        _pctText.Text = $"{pct}%";
        _dayRatioText.Text = $"{dayOfYear}/{totalDays}";
        _daysLeftText.Text = Loc.T("widgets.daysLeft", daysLeft);

        for (int i = 0; i < 52; i++)
        {
            _dots[i].Fill = i < lit ? Brushes.White : SolidAlpha(72, 0, 0, 0);
        }
    }

    public override void OnLocaleOrSettingsUpdated() => Refresh();
}

// 6. Coral Event Countdown Widget (158×158)
internal sealed class CountdownWidgetView : BaseWidgetView
{
    public override string WidgetId => "countdown";

    private readonly WidgetDataStore _store;
    private readonly bool _isPreview;
    private readonly TextBlock _headerText;
    private readonly TextBlock _daysNum;
    private readonly TextBlock _daysLabel;
    private readonly TextBlock _titleText;
    private readonly StackPanel _viewPanel;
    private readonly StackPanel _editPanel;
    private readonly TextBox _titleBox;
    private readonly TextBox _dateBox;
    private bool _editing;

    public CountdownWidgetView(WidgetDataStore store, bool isPreview)
    {
        _store = store;
        _isPreview = isPreview;

        var grid = new Grid { Margin = new Thickness(14) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid();
        _headerText = new TextBlock
        {
            Text = Loc.T("widgetLib.countdown.title").ToUpperInvariant(),
            FontFamily = UiFont,
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = SolidAlpha(218, 255, 237, 213),
            VerticalAlignment = VerticalAlignment.Center,
        };
        header.Children.Add(_headerText);

        if (!_isPreview)
        {
            var editBtn = CreatePlainButton(
                MakeFluentGlyph("\uE70F", 10, SolidAlpha(220, 255, 255, 255)),
                ToggleEdit,
                bg: SolidAlpha(56, 0, 0, 0),
                hoverBg: SolidAlpha(102, 0, 0, 0),
                radius: new CornerRadius(10),
                width: 20,
                height: 20,
                toolTip: Loc.T("desktop.edit"));
            editBtn.HorizontalAlignment = HorizontalAlignment.Right;
            header.Children.Add(editBtn);
        }
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        _viewPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        _daysNum = new TextBlock
        {
            FontFamily = DisplayFont,
            FontSize = 42,
            FontWeight = FontWeights.ExtraBold,
            Foreground = Brushes.White,
            Margin = new Thickness(0, 0, 0, -4),
        };
        _daysLabel = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = SolidAlpha(230, 255, 237, 213),
            Margin = new Thickness(0, 0, 0, 10),
        };
        _titleText = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _viewPanel.Children.Add(_daysNum);
        _viewPanel.Children.Add(_daysLabel);
        _viewPanel.Children.Add(_titleText);
        Grid.SetRow(_viewPanel, 1);
        grid.Children.Add(_viewPanel);

        _editPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        _titleBox = CreateMiniEditBox();
        _dateBox = CreateMiniEditBox();
        _dateBox.Margin = new Thickness(0, 5, 0, 6);
        var okBtn = CreatePlainButton(
            new TextBlock { Text = "OK", FontFamily = UiFont, FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Solid("#BE123C") },
            CommitEdit,
            bg: Brushes.White,
            hoverBg: Solid("#FFE4E6"),
            radius: new CornerRadius(7),
            height: 23);
        _editPanel.Children.Add(_titleBox);
        _editPanel.Children.Add(_dateBox);
        _editPanel.Children.Add(okBtn);
        Grid.SetRow(_editPanel, 1);
        grid.Children.Add(_editPanel);

        var bg = MakeAngleGradient(145, (0, "#EA580C"), (1, "#BE123C"));
        var card = CreateCardShell(158, 158, bg, SolidAlpha(46, 255, 255, 255), 26);
        card.Child = grid;
        Root = card;
        Refresh();
    }

    private static TextBox CreateMiniEditBox() => new()
    {
        Height = 25,
        Background = SolidAlpha(66, 0, 0, 0),
        Foreground = Brushes.White,
        CaretBrush = Brushes.White,
        BorderThickness = new Thickness(0),
        Padding = new Thickness(6, 3, 6, 3),
        FontFamily = UiFont,
        FontSize = 11,
        Tag = NoDragTag,
    };

    private void ToggleEdit()
    {
        _editing = !_editing;
        if (_editing)
        {
            _titleBox.Text = string.IsNullOrWhiteSpace(_store.Data.CountdownTitle)
                ? Loc.T("widgets.countdownDefault")
                : _store.Data.CountdownTitle;
            _dateBox.Text = _store.Data.CountdownTargetIso;
            _viewPanel.Visibility = Visibility.Collapsed;
            _editPanel.Visibility = Visibility.Visible;
            _titleBox.Focus();
        }
        else
        {
            _editPanel.Visibility = Visibility.Collapsed;
            _viewPanel.Visibility = Visibility.Visible;
        }
    }

    private void CommitEdit()
    {
        _store.Data.CountdownTitle = _titleBox.Text.Trim();
        if (DateTime.TryParseExact(_dateBox.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            _store.Data.CountdownTargetIso = dt.ToString("yyyy-MM-dd");
        }
        _store.Save();
        _editing = false;
        _editPanel.Visibility = Visibility.Collapsed;
        _viewPanel.Visibility = Visibility.Visible;
        Refresh();
    }

    private void Refresh()
    {
        string title = string.IsNullOrWhiteSpace(_store.Data.CountdownTitle)
            ? Loc.T("widgets.countdownDefault")
            : _store.Data.CountdownTitle;
        int daysLeft = 0;
        if (DateTime.TryParseExact(_store.Data.CountdownTargetIso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var target))
        {
            daysLeft = Math.Max(0, (int)Math.Ceiling((target.Date - DateTime.Today).TotalDays));
        }
        _headerText.Text = Loc.T("widgetLib.countdown.title").ToUpperInvariant();
        _daysNum.Text = daysLeft.ToString();
        _daysLabel.Text = Loc.T("widgets.daysLeft", daysLeft);
        _titleText.Text = title;
    }

    public override void OnLocaleOrSettingsUpdated() => Refresh();
}
