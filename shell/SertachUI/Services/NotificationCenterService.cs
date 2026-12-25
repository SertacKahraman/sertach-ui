using Microsoft.Win32;

namespace SertachUI.Services;

internal sealed record CapturedNotification(
    Guid Id,
    string AppName,
    string Title,
    string Body,
    DateTime ReceivedUtc);

/// <summary>
/// Event-driven Notification Center store & Do Not Disturb controller (0% idle CPU).
/// Mirrors Windows 11's global toast toggle in HKCU and keeps up to 30 captured notifications.
/// </summary>
internal sealed class NotificationCenterService
{
    private const int MaxItems = 30;
    private const string WinNotifRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    private const string WinToastValueName = "NOC_GLOBAL_SETTING_TOASTS_ENABLED";

    private readonly object _lock = new();
    private readonly List<CapturedNotification> _items = new();
    private bool _doNotDisturb;
    private int _unreadCount;

    public event Action? Changed;

    public NotificationCenterService()
    {
        _doNotDisturb = ReadWindowsDndState();
    }

    public bool DoNotDisturb
    {
        get { lock (_lock) return _doNotDisturb; }
    }

    public int UnreadCount
    {
        get { lock (_lock) return _unreadCount; }
    }

    public IReadOnlyList<CapturedNotification> Items
    {
        get { lock (_lock) return _items.ToList(); }
    }

    public void AddNotification(string appName, string title, string body, bool isPanelOpen = false)
    {
        string cleanApp = (appName ?? string.Empty).Trim();
        string cleanTitle = (title ?? string.Empty).Trim();
        string cleanBody = (body ?? string.Empty).Trim();

        if (string.IsNullOrEmpty(cleanTitle) && string.IsNullOrEmpty(cleanBody)) return;
        if (string.IsNullOrEmpty(cleanTitle)) { cleanTitle = cleanBody; cleanBody = string.Empty; }
        if (string.Equals(cleanTitle, cleanBody, StringComparison.OrdinalIgnoreCase)) cleanBody = string.Empty;

        lock (_lock)
        {
            var item = new CapturedNotification(
                Guid.NewGuid(),
                cleanApp,
                cleanTitle,
                cleanBody,
                DateTime.UtcNow);
            _items.Insert(0, item);
            if (_items.Count > MaxItems)
            {
                _items.RemoveRange(MaxItems, _items.Count - MaxItems);
            }
            if (!isPanelOpen && !_doNotDisturb)
            {
                _unreadCount = Math.Min(99, _unreadCount + 1);
            }
        }
        Changed?.Invoke();
    }

    public void Dismiss(Guid id)
    {
        bool removed;
        lock (_lock)
        {
            removed = _items.RemoveAll(n => n.Id == id) > 0;
        }
        if (removed) Changed?.Invoke();
    }

    public void ClearAll()
    {
        bool hadAny;
        lock (_lock)
        {
            hadAny = _items.Count > 0 || _unreadCount > 0;
            _items.Clear();
            _unreadCount = 0;
        }
        if (hadAny) Changed?.Invoke();
    }

    public void MarkAllRead()
    {
        bool changed;
        lock (_lock)
        {
            changed = _unreadCount != 0;
            _unreadCount = 0;
        }
        if (changed) Changed?.Invoke();
    }

    public void ToggleDoNotDisturb() => SetDoNotDisturb(!DoNotDisturb);

    public void SetDoNotDisturb(bool enabled)
    {
        bool changed;
        lock (_lock)
        {
            changed = _doNotDisturb != enabled;
            _doNotDisturb = enabled;
            if (enabled) _unreadCount = 0;
        }

        WriteWindowsDndState(enabled);
        if (changed) Changed?.Invoke();
    }

    public static string FormatRelativeTime(DateTime utc)
    {
        var diff = DateTime.UtcNow - utc;
        if (diff.TotalSeconds < 60) return Loc.T("notif.justNow");
        if (diff.TotalMinutes < 60) return Loc.T("notif.minsAgo", (int)diff.TotalMinutes);
        return Loc.T("notif.hoursAgo", Math.Max(1, (int)diff.TotalHours));
    }

    private static bool ReadWindowsDndState()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(WinNotifRegPath);
            if (key?.GetValue(WinToastValueName) is int val)
            {
                return val == 0;
            }
        }
        catch { }
        return false;
    }

    private static void WriteWindowsDndState(bool dndEnabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(WinNotifRegPath, writable: true);
            key?.SetValue(WinToastValueName, dndEnabled ? 0 : 1, RegistryValueKind.DWord);
        }
        catch { }
    }
}
