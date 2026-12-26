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

        var flaps = new Grid { Margin = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        flaps.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        flaps.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
        flaps.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        (_hourText, var hPlate) = BuildFlapPlate();
        (_minText, var mPlate) = BuildFlapPlate();
        EnableTabularNums(_hourText);
        EnableTabularNums(_minText);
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
        _secText = EnableTabularNums(new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Solid("#FF9F0A"),
            HorizontalAlignment = HorizontalAlignment.Right,
        });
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
            Height = 38,
            Background = MakeAngleGradient(180, (0, "#15171D"), (1, "#121419")),
            IsHitTestVisible = false,
        };
        var digit = new TextBlock
        {
            Text = "00",
            FontFamily = DisplayFont,
            FontSize = 35,
            FontWeight = FontWeights.Bold,
            Foreground = Solid("#F8FAFC"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, -2, 0, 0),
        };
        var hinge = new Border
        {
            Height = 1.2,
            Background = Solid("#090A0D"),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        var hingeSpec = new Border
        {
            Height = 0.6,
            Background = SolidAlpha(14, 255, 255, 255),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1.8, 0, 0),
            IsHitTestVisible = false,
        };
        var pinL = new Border
        {
            Width = 2.5,
            Height = 6,
            CornerRadius = new CornerRadius(0, 2, 2, 0),
            Background = Solid("#282C36"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        var pinR = new Border
        {
            Width = 2.5,
            Height = 6,
            CornerRadius = new CornerRadius(2, 0, 0, 2),
            Background = Solid("#282C36"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        grid.Children.Add(bottomShade);
        grid.Children.Add(digit);
        grid.Children.Add(hinge);
        grid.Children.Add(hingeSpec);
        grid.Children.Add(pinL);
        grid.Children.Add(pinR);

        var plate = new Border
        {
            Height = 76,
            CornerRadius = new CornerRadius(12),
            Background = MakeAngleGradient(180, (0, "#242730"), (1, "#1C1E26")),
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
        var dial = new Ellipse
        {
            Width = 132,
            Height = 132,
            Fill = Solid("#F8FAFC"),
            Stroke = Solid("#E2E8F0"),
            StrokeThickness = 0.8,
        };
        Canvas.SetLeft(dial, 4);
        Canvas.SetTop(dial, 4);
        cv.Children.Add(dial);

        // 60 tick marks
        for (int i = 0; i < 60; i++)
        {
            bool isHour = i % 5 == 0;
            var line = new Line
            {
                X1 = 70,
                Y1 = 7.5,
                X2 = 70,
                Y2 = isHour ? 13.5 : 10.5,
                Stroke = isHour ? Solid("#0F172A") : Solid("#CBD5E1"),
                StrokeThickness = isHour ? 1.7 : 0.75,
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
            double nx = 70 + 43.0 * Math.Sin(rad);
            double ny = 70 - 43.0 * Math.Cos(rad);
            var tb = new TextBlock
            {
                Text = num.ToString(),
                FontFamily = DisplayFont,
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = Solid("#0F172A"),
                Width = 18,
                TextAlignment = TextAlignment.Center,
            };
            Canvas.SetLeft(tb, nx - 9);
            Canvas.SetTop(tb, ny - 7.0);
            cv.Children.Add(tb);
        }

        _dateLabel = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 7.6,
            FontWeight = FontWeights.Bold,
            Foreground = Solid("#334155"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };
        var dateAperture = new Border
        {
            Width = 44,
            Height = 15,
            CornerRadius = new CornerRadius(4),
            Background = Solid("#F1F5F9"),
            BorderBrush = Solid("#CBD5E1"),
            BorderThickness = new Thickness(0.7),
            Child = _dateLabel,
        };
        Canvas.SetLeft(dateAperture, 48);
        Canvas.SetTop(dateAperture, 87);
        cv.Children.Add(dateAperture);

        _hourRot = new RotateTransform(0, 2.3, 32);
        var hourHand = new Border
        {
            Width = 4.6,
            Height = 40,
            CornerRadius = new CornerRadius(2.3),
            Background = Solid("#0F172A"),
            RenderTransform = _hourRot,
        };
        Canvas.SetLeft(hourHand, 67.7);
        Canvas.SetTop(hourHand, 38);
        cv.Children.Add(hourHand);

        _minRot = new RotateTransform(0, 1.6, 48);
        var minHand = new Border
        {
            Width = 3.2,
            Height = 56,
            CornerRadius = new CornerRadius(1.6),
            Background = Solid("#1E293B"),
            RenderTransform = _minRot,
        };
        Canvas.SetLeft(minHand, 68.4);
        Canvas.SetTop(minHand, 22);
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
            Foreground = SolidAlpha(175, 231, 224, 212),
        };
        Grid.SetRow(_topText, 0);
        grid.Children.Add(_topText);

        _midText = new TextBlock
        {
            FontFamily = DisplayFont,
            FontSize = 26,
            FontWeight = FontWeights.ExtraBold,
            Foreground = Solid("#FAF6EE"),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 28,
        };
        Grid.SetRow(_midText, 1);
        grid.Children.Add(_midText);

        var foot = new Grid();
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _botText = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Foreground = Solid("#E5A84B"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 6, 0),
        };
        _timeText = EnableTabularNums(new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 10.5,
            FontWeight = FontWeights.Medium,
            Foreground = SolidAlpha(150, 231, 224, 212),
            HorizontalAlignment = HorizontalAlignment.Right,
        });
        Grid.SetColumn(_botText, 0);
        Grid.SetColumn(_timeText, 1);
        foot.Children.Add(_botText);
        foot.Children.Add(_timeText);
        Grid.SetRow(foot, 2);
        grid.Children.Add(foot);

        var bg = MakeAngleGradient(150, (0, "#1E1C1A"), (1, "#111010"));
        var card = CreateCardShell(158, 158, bg, SolidAlpha(28, 255, 245, 230), 26);
        card.Child = grid;
        Root = card;
        TickClock(DateTime.Now);
    }

    public override void TickClock(DateTime now)
    {
        if (now.Minute == _lastMinute) return;
        _lastMinute = now.Minute;

        bool isEn = Loc.CurrentCode.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        int nowHour = now.Hour;
        int h12 = nowHour % 12;
        if (h12 == 0) h12 = 12;
        int mins = now.Minute;
        int nextH = (h12 % 12) + 1;

        string[] hours = Loc.T("wordClock.hours").Split(',');
        if (hours.Length < 12)
        {
            hours = ["ONE", "TWO", "THREE", "FOUR", "FIVE", "SIX", "SEVEN", "EIGHT", "NINE", "TEN", "ELEVEN", "TWELVE"];
        }

        string period = nowHour < 6
            ? Loc.T("wordClock.night")
            : nowHour < 12
                ? Loc.T("wordClock.morning")
                : nowHour < 18
                    ? Loc.T("wordClock.noon")
                    : Loc.T("wordClock.evening");

        if (isEn)
        {
            string prefix = "IT IS";
            string target = hours[h12 - 1].Trim();
            string suffix = Loc.T("wordClock.exact");
            if (mins is >= 5 and < 15) { prefix = Loc.T("wordClock.pastTen"); suffix = string.Empty; }
            else if (mins is >= 15 and < 25) { prefix = Loc.T("wordClock.quarterPast"); suffix = string.Empty; }
            else if (mins is >= 25 and < 35) { prefix = Loc.T("wordClock.halfPast"); suffix = string.Empty; }
            else if (mins is >= 35 and < 52) { prefix = Loc.T("wordClock.to"); target = hours[nextH - 1].Trim(); suffix = string.Empty; }
            else if (mins >= 52) { prefix = Loc.T("wordClock.almost"); target = hours[nextH - 1].Trim(); suffix = string.Empty; }
            _topText.Text = prefix;
            _midText.Text = target;
            _botText.Text = suffix;
        }
        else
        {
            string suffix = Loc.T("wordClock.exact");
            int displayH = h12;
            if (mins is >= 5 and < 15) suffix = Loc.T("wordClock.pastTen");
            else if (mins is >= 15 and < 25) suffix = Loc.T("wordClock.quarterPast");
            else if (mins is >= 25 and < 35) suffix = Loc.T("wordClock.halfPast");
            else if (mins is >= 35 and < 52) { suffix = Loc.T("wordClock.to"); displayH = nextH; }
            else if (mins >= 52) { suffix = Loc.T("wordClock.almost"); displayH = nextH; }
            _topText.Text = period;
            _midText.Text = hours[displayH - 1].Trim();
            _botText.Text = suffix;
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
            Foreground = SolidAlpha(155, 255, 255, 255),
            HorizontalAlignment = HorizontalAlignment.Right,
            Opacity = _isPreview ? 0.45 : 0.0,
        };
        header.Children.Add(_titleText);
        header.Children.Add(_tapHint);
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        var cols = new Grid();
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        for (int divIdx = 0; divIdx < 2; divIdx++)
        {
            var sep = new Border
            {
                Width = 1,
                Background = SolidAlpha(20, 255, 255, 255),
                Margin = new Thickness(0, 6, 0, 6),
                IsHitTestVisible = false,
            };
            Grid.SetColumn(sep, divIdx * 2 + 1);
            cols.Children.Add(sep);
        }

        for (int i = 0; i < 3; i++)
        {
            int slotIdx = i;
            var inner = new Grid { Margin = new Thickness(10, 10, 10, 10) };
            inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var top = new Grid();
            var icon = new TextBlock { FontFamily = FluentIconFont, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            var dayLbl = EnableTabularNums(new TextBlock
            {
                FontFamily = UiFont,
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = SolidAlpha(135, 255, 255, 255),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            });
            top.Children.Add(icon);
            top.Children.Add(dayLbl);
            Grid.SetRow(top, 0);
            inner.Children.Add(top);

            var bot = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
            var timeTb = EnableTabularNums(new TextBlock
            {
                FontFamily = DisplayFont,
                FontSize = 20.5,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
            });
            var cityTb = new TextBlock
            {
                FontFamily = UiFont,
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                Foreground = SolidAlpha(196, 255, 255, 255),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0),
            };
            bot.Children.Add(timeTb);
            bot.Children.Add(cityTb);
            Grid.SetRow(bot, 1);
            inner.Children.Add(bot);

            var slotCard = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = Brushes.Transparent,
                Margin = new Thickness(i == 0 ? 0 : 4, 0, i == 2 ? 0 : 4, 0),
                Child = inner,
                Cursor = _isPreview ? Cursors.Arrow : Cursors.Hand,
                Tag = NoDragTag,
            };
            if (!_isPreview)
            {
                slotCard.MouseEnter += (_, _) => slotCard.Background = SolidAlpha(16, 255, 255, 255);
                slotCard.MouseLeave += (_, _) => slotCard.Background = Brushes.Transparent;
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
        if (!_isPreview)
        {
            card.MouseEnter += (_, _) => _tapHint.Opacity = 0.75;
            card.MouseLeave += (_, _) => _tapHint.Opacity = 0.0;
        }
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
            TimeSpan localOffset;
            try
            {
                var tz = TimeZoneInfo.FindSystemTimeZoneById(preset.Win);
                local = TimeZoneInfo.ConvertTimeFromUtc(utcNow, tz);
                localOffset = tz.GetUtcOffset(utcNow);
            }
            catch
            {
                try
                {
                    var tz = TimeZoneInfo.FindSystemTimeZoneById(preset.Iana);
                    local = TimeZoneInfo.ConvertTimeFromUtc(utcNow, tz);
                    localOffset = tz.GetUtcOffset(utcNow);
                }
                catch
                {
                    local = utcNow;
                    localOffset = TimeSpan.Zero;
                }
            }

            double diffHours = Math.Round((localOffset - DateTimeOffset.Now.Offset).TotalHours * 2) / 2.0;
            string offStr = Math.Abs(diffHours) < 0.01 ? "±0h" : (diffHours > 0 ? $"+{diffHours:0.#}h" : $"{diffHours:0.#}h");

            bool isDay = local.Hour is >= 6 and < 19;
            var s = _slots[i];
            s.Icon.Text = isDay ? "\uE706" : "\uE708";
            s.Icon.Foreground = isDay ? Solid("#FCD34D") : Solid("#94A3B8");
            s.DayLabel.Text = offStr;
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
        _pctText = EnableTabularNums(new TextBlock
        {
            FontFamily = DisplayFont,
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Right,
        });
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
                Width = 5.6,
                Height = 5.6,
                Margin = new Thickness(1.5),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _dots[i] = dot;
            matrix.Children.Add(dot);
        }
        Grid.SetRow(matrix, 1);
        grid.Children.Add(matrix);

        var footer = new Grid();
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _dayRatioText = EnableTabularNums(new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 10.5,
            FontWeight = FontWeights.Medium,
            Foreground = SolidAlpha(205, 204, 251, 241),
        });
        _daysLeftText = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 10.5,
            FontWeight = FontWeights.Medium,
            Foreground = SolidAlpha(205, 204, 251, 241),
            HorizontalAlignment = HorizontalAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(6, 0, 0, 0),
        };
        Grid.SetColumn(_dayRatioText, 0);
        Grid.SetColumn(_daysLeftText, 1);
        footer.Children.Add(_dayRatioText);
        footer.Children.Add(_daysLeftText);
        Grid.SetRow(footer, 2);
        grid.Children.Add(footer);

        var bg = MakeAngleGradient(150, (0, "#0E7C74"), (1, "#064035"));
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

        int curIdx = Math.Clamp(lit - 1, 0, 51);
        for (int i = 0; i < 52; i++)
        {
            if (i == curIdx)
            {
                _dots[i].Width = 6.2;
                _dots[i].Height = 6.2;
                _dots[i].Fill = Solid("#FDE68A");
            }
            else if (i < lit)
            {
                _dots[i].Width = 5.6;
                _dots[i].Height = 5.6;
                _dots[i].Fill = Brushes.White;
            }
            else
            {
                _dots[i].Width = 5.0;
                _dots[i].Height = 5.0;
                _dots[i].Fill = SolidAlpha(92, 2, 40, 32);
            }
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
    private readonly TextBlock _daysNum;
    private readonly TextBlock _daysUnit;
    private readonly TextBlock _targetDateText;
    private readonly TextBlock _titleText;
    private readonly Grid _viewPanel;
    private readonly StackPanel _editPanel;
    private readonly TextBox _titleBox;
    private readonly TextBox _dateBox;
    private bool _editing;

    public CountdownWidgetView(WidgetDataStore store, bool isPreview)
    {
        _store = store;
        _isPreview = isPreview;

        var grid = new Grid { Margin = new Thickness(15, 14, 14, 14) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _titleText = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        Grid.SetColumn(_titleText, 0);
        header.Children.Add(_titleText);

        Button? editBtn = null;
        if (!_isPreview)
        {
            editBtn = CreatePlainButton(
                MakeFluentGlyph("\uE70F", 10, SolidAlpha(235, 255, 255, 255)),
                ToggleEdit,
                bg: SolidAlpha(48, 0, 0, 0),
                hoverBg: SolidAlpha(96, 0, 0, 0),
                radius: new CornerRadius(10),
                width: 20,
                height: 20,
                toolTip: Loc.T("desktop.edit"));
            editBtn.Opacity = 0.65;
            Grid.SetColumn(editBtn, 1);
            header.Children.Add(editBtn);
        }
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        _viewPanel = new Grid();
        _viewPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _viewPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var numRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _daysNum = EnableTabularNums(new TextBlock
        {
            FontFamily = DisplayFont,
            FontSize = 46,
            FontWeight = FontWeights.ExtraBold,
            Foreground = Brushes.White,
            Margin = new Thickness(-2, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Bottom,
        });
        _daysUnit = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = SolidAlpha(225, 255, 237, 213),
            Margin = new Thickness(5, 0, 0, 8),
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        numRow.Children.Add(_daysNum);
        numRow.Children.Add(_daysUnit);
        var numFit = new Viewbox
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = numRow,
        };
        Grid.SetRow(numFit, 0);
        _viewPanel.Children.Add(numFit);

        _targetDateText = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = SolidAlpha(210, 255, 237, 213),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetRow(_targetDateText, 1);
        _viewPanel.Children.Add(_targetDateText);
        Grid.SetRow(_viewPanel, 1);
        grid.Children.Add(_viewPanel);

        _editPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        var (titleWrap, titleBox) = CreateMiniEditBox();
        var (dateWrap, dateBox) = CreateMiniEditBox();
        _titleBox = titleBox;
        _dateBox = dateBox;
        dateWrap.Margin = new Thickness(0, 6, 0, 8);
        var okBtn = CreatePlainButton(
            MakeFluentGlyph("\uE73E", 11, Solid("#BE123C")),
            CommitEdit,
            bg: Brushes.White,
            hoverBg: Solid("#FFE4E6"),
            radius: new CornerRadius(8),
            height: 24);
        _editPanel.Children.Add(titleWrap);
        _editPanel.Children.Add(dateWrap);
        _editPanel.Children.Add(okBtn);
        Grid.SetRow(_editPanel, 1);
        grid.Children.Add(_editPanel);

        var bg = MakeAngleGradient(145, (0, "#EA580C"), (1, "#BE123C"));
        var card = CreateCardShell(158, 158, bg, SolidAlpha(46, 255, 255, 255), 26);
        card.Child = grid;
        if (editBtn != null)
        {
            card.MouseEnter += (_, _) => editBtn.Opacity = 1.0;
            card.MouseLeave += (_, _) => editBtn.Opacity = _editing ? 1.0 : 0.65;
        }
        Root = card;
        Refresh();
    }

    private static (Border Wrap, TextBox Box) CreateMiniEditBox()
    {
        var tb = new TextBox
        {
            Height = 24,
            Background = Brushes.Transparent,
            Foreground = Brushes.White,
            CaretBrush = Brushes.White,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(7, 2, 7, 2),
            FontFamily = UiFont,
            FontSize = 11,
            VerticalContentAlignment = VerticalAlignment.Center,
            Tag = NoDragTag,
        };
        var bd = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = SolidAlpha(66, 0, 0, 0),
            BorderBrush = SolidAlpha(42, 255, 255, 255),
            BorderThickness = new Thickness(1),
            Child = tb,
        };
        return (bd, tb);
    }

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
        string dateStr = _store.Data.CountdownTargetIso;
        if (DateTime.TryParseExact(_store.Data.CountdownTargetIso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var target))
        {
            daysLeft = Math.Max(0, (int)Math.Ceiling((target.Date - DateTime.Today).TotalDays));
            dateStr = target.ToString("d MMM yyyy", GetCurrentCulture());
        }
        _daysNum.Text = daysLeft.ToString();
        _daysUnit.Text = Loc.T("widgets.daysUnit");
        _targetDateText.Text = dateStr;
        _titleText.Text = title;
    }

    public override void OnLocaleOrSettingsUpdated() => Refresh();
}
