using SertachUI.Services;

namespace SertachUI.Widgets;

internal static class WidgetFactory
{
    public static IWidgetView Create(string widgetId, ShellController controller, bool isPreview = false)
    {
        if (widgetId.StartsWith("custom:", StringComparison.OrdinalIgnoreCase)
            && controller.CustomWidgets.TryGet(widgetId, out var customDef))
        {
            return new CustomJsonWidgetView(customDef, controller, isPreview);
        }

        string UnitProvider() =>
            string.Equals(controller.PinnedStore.Settings.WeatherUnit, "f", StringComparison.OrdinalIgnoreCase)
                ? "f"
                : "c";

        return widgetId.ToLowerInvariant() switch
        {
            // Time & Clocks (6)
            "flip-clock" => new FlipClockWidgetView(),
            "analog-clock" => new AnalogClockWidgetView(),
            "word-clock" => new WordClockWidgetView(),
            "world-clock" => new WorldClockWidgetView(controller.WidgetData, isPreview),
            "year-progress" => new YearProgressWidgetView(),
            "countdown" => new CountdownWidgetView(controller.WidgetData, isPreview),

            // Calendar & Weather (5)
            "calendar" => new CalendarWidgetView(isPreview),
            "today-date" => new TodayDateWidgetView(),
            "weather" => new WeatherWidgetView(controller.Weather, UnitProvider),
            "weather-forecast" => new WeatherForecastWidgetView(controller.Weather, UnitProvider),
            "sun-moon" => new SunMoonWidgetView(controller.Weather),

            // System & Hardware (5)
            "system-graphs" => new SystemGraphsWidgetView(controller.LastSystemStatus),
            "battery-power" => new BatteryPowerWidgetView(controller.LastSystemStatus),
            "network-speed" => new NetworkSpeedWidgetView(controller.LastSystemStatus),
            "storage" => new StorageWidgetView(controller, controller.LastSystemStatus, isPreview),
            "quick-controls" => new QuickControlsWidgetView(controller, controller.LastSystemStatus, isPreview),

            // Productivity & Tools (6)
            "tasks-notes" => new TasksNotesWidgetView(controller.WidgetData, isPreview),
            "sticky-note" => new StickyNoteWidgetView(controller.WidgetData, isPreview),
            "timer" => new TimerWidgetView(controller, controller.IslandTimer.Current, isPreview),
            "habit-tracker" => new HabitTrackerWidgetView(controller.WidgetData, isPreview),
            "calculator" => new CalculatorWidgetView(isPreview),
            "currency" => new CurrencyWidgetView(controller.Currency, controller.WidgetData, isPreview),

            // Media & Lifestyle (2)
            "now-playing" => new NowPlayingWidgetView(
                controller,
                controller.MediaSession.Current,
                controller.MediaSession.CurrentThumbnailPngBytes,
                controller.MediaSession.CurrentSiteIconPngBytes,
                isPreview),
            "photo-frame" => new PhotoFrameWidgetView(controller, controller.CachedWidgetPhotos, isPreview),

            _ => new FlipClockWidgetView(),
        };
    }
}
