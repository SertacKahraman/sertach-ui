using System.IO;
using System.Text;
using System.Text.Json;

namespace SertachUI.Services;

public sealed class WidgetTaskItem
{
    public string Id { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public bool Done { get; set; }
}

public sealed class WidgetHabitRow
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool[] Days { get; set; } = new bool[7];
}

public sealed class WidgetDataModel
{
    public List<WidgetTaskItem> Tasks { get; set; } = new();
    public string QuickNote { get; set; } = string.Empty;
    public string StickyNote { get; set; } = string.Empty;
    public List<WidgetHabitRow> Habits { get; set; } = new();
    public string CountdownTitle { get; set; } = string.Empty;
    public string CountdownTargetIso { get; set; } = string.Empty;
    public List<string> WorldClockZones { get; set; } = new();
    public string CurrencyTarget { get; set; } = "TRY";
}

/// <summary>
/// Persists user-editable desktop widget state (tasks, notes, sticky note, habits, countdown,
/// world clock slots, currency target) in %APPDATA%\sertachUI\widget-data.json.
/// </summary>
internal sealed class WidgetDataStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly string[] DefaultWorldClockZones =
    {
        "Europe/Istanbul",
        "America/New_York",
        "Asia/Tokyo",
    };

    private readonly string _filePath;
    private readonly object _lock = new();

    public WidgetDataModel Data { get; private set; }
    public event Action? DataChanged;

    public WidgetDataStore()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "sertachUI");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "widget-data.json");
        Data = Load();
        EnsureDefaults();
    }

    private WidgetDataModel Load()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                string json = File.ReadAllText(_filePath, Encoding.UTF8);
                var parsed = JsonSerializer.Deserialize<WidgetDataModel>(json, JsonOpts);
                if (parsed != null) return parsed;
            }
        }
        catch (Exception ex)
        {
            ShellLogger.Error("WidgetDataStore load failed", ex);
        }
        return new WidgetDataModel();
    }

    private void EnsureDefaults()
    {
        if (Data.WorldClockZones == null || Data.WorldClockZones.Count < 3)
        {
            Data.WorldClockZones = new List<string>(DefaultWorldClockZones);
        }
        if (string.IsNullOrWhiteSpace(Data.CountdownTargetIso))
        {
            Data.CountdownTargetIso = new DateTime(DateTime.Now.Year + 1, 1, 1).ToString("yyyy-MM-dd");
        }
        if (string.IsNullOrWhiteSpace(Data.CurrencyTarget))
        {
            Data.CurrencyTarget = "TRY";
        }
        if (Data.Habits == null || Data.Habits.Count == 0)
        {
            Data.Habits = new List<WidgetHabitRow>
            {
                new() { Id = "h1", Name = Loc.T("widgets.habit1"), Days = new[] { true, true, false, false, false, false, false } },
                new() { Id = "h2", Name = Loc.T("widgets.habit2"), Days = new[] { true, false, false, false, false, false, false } },
                new() { Id = "h3", Name = Loc.T("widgets.habit3"), Days = new[] { false, false, false, false, false, false, false } },
            };
        }
        else
        {
            foreach (var h in Data.Habits)
            {
                if (h.Days == null || h.Days.Length != 7)
                {
                    var fixedDays = new bool[7];
                    if (h.Days != null)
                    {
                        Array.Copy(h.Days, fixedDays, Math.Min(7, h.Days.Length));
                    }
                    h.Days = fixedDays;
                }
            }
        }
        Data.Tasks ??= new List<WidgetTaskItem>();
    }

    public void Save()
    {
        try
        {
            string json;
            lock (_lock)
            {
                json = JsonSerializer.Serialize(Data, JsonOpts);
                string tmp = _filePath + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                File.Move(tmp, _filePath, overwrite: true);
            }
            DataChanged?.Invoke();
        }
        catch (Exception ex)
        {
            ShellLogger.Error("WidgetDataStore save failed", ex);
        }
    }
}
