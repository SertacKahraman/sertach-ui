using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using SertachUI.Native;

namespace SertachUI.Services;

public enum ClipboardItemKind
{
    Text,
    Link,
    Color,
    Files,
    Image,
}

public sealed class ClipboardEntry
{
    public string Id { get; set; } = string.Empty;
    public ClipboardItemKind Kind { get; set; }
    public string ContentHash { get; set; } = string.Empty;
    public string? Text { get; set; }
    public string? ColorHex { get; set; }
    public List<string>? FilePaths { get; set; }
    public string? ImagePath { get; set; }
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public bool IsPinned { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public sealed class StashFileEntry
{
    public string Id { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsImage { get; set; }
    public DateTime AddedUtc { get; set; }
}

/// <summary>
/// Shared local clipboard history and temporary file-stash store powering Faz 2 (Win+V),
/// Faz 3 (Dynamic Island Drop Shelf), and Faz 4 (Screenshot fly-in & quick annotation).
/// Stores images strictly on disk under %LOCALAPPDATA%\sertachUI\stash (zero resident bitmaps in RAM).
/// </summary>
internal sealed class ClipboardStashService : IDisposable
{
    private const int MaxUnpinnedImages = 60;
    private const int MaxUnpinnedOther = 150;
    private const int MaxTextBytes = 64 * 1024;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
    };

    private static readonly Regex HexColorRegex = new(
        @"^#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$",
        RegexOptions.Compiled);

    private static readonly Regex RgbColorRegex = new(
        @"^rgba?\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})(?:\s*,\s*(?:0|1|0?\.\d+))?\s*\)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".ico",
    };

    private readonly object _lock = new();
    private readonly string _rootDir;
    private readonly string _imagesDir;
    private readonly string _historyPath;
    private readonly List<ClipboardEntry> _entries = new();
    private readonly List<StashFileEntry> _stash = new();

    private readonly uint _fmtExclude;
    private readonly uint _fmtCanInclude;
    private bool _enabled = true;
    private DateTime _suppressUntilUtc = DateTime.MinValue;
    private bool _disposed;

    public event Action? HistoryChanged;
    public event Action? StashChanged;
    public event Action<ClipboardEntry>? ImageCaptured;

    public bool IsSelfWriteSuppressed => DateTime.UtcNow < _suppressUntilUtc;
    public string StashDirectory => _rootDir;
    public string ImagesDirectory => _imagesDir;

    public ClipboardStashService()
    {
        _rootDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "sertachUI",
            "stash");
        _imagesDir = Path.Combine(_rootDir, "img");
        _historyPath = Path.Combine(_rootDir, "history.json");

        try
        {
            Directory.CreateDirectory(_imagesDir);
        }
        catch { }

        _fmtExclude = Win32Native.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
        _fmtCanInclude = Win32Native.RegisterClipboardFormat("CanIncludeInClipboardHistory");

        LoadHistory();
    }

    public void SetEnabled(bool enabled)
    {
        _enabled = enabled;
    }

    public void SuppressNextSelfWrite(int durationMs = 900)
    {
        _suppressUntilUtc = DateTime.UtcNow.AddMilliseconds(Math.Max(150, durationMs));
    }

    public IReadOnlyList<ClipboardEntry> GetItems()
    {
        lock (_lock)
        {
            return _entries
                .OrderByDescending(e => e.IsPinned)
                .ThenByDescending(e => e.UpdatedUtc)
                .ToList();
        }
    }

    public IReadOnlyList<StashFileEntry> StashItems
    {
        get
        {
            lock (_lock)
            {
                return _stash.ToList();
            }
        }
    }

    public ClipboardEntry? CaptureFromClipboard(bool allowImageWhenHistoryDisabled = false)
    {
        if (_disposed || IsSelfWriteSuppressed) return null;
        if (!_enabled && !allowImageWhenHistoryDisabled) return null;
        if (ShouldIgnoreCurrentClipboard()) return null;

        try
        {
            if (System.Windows.Clipboard.ContainsImage())
            {
                var source = System.Windows.Clipboard.GetImage();
                if (source != null)
                {
                    return SaveImageEntry(source, persistToHistory: _enabled, fireCapturedEvent: true);
                }
            }

            if (!_enabled) return null;

            if (System.Windows.Clipboard.ContainsFileDropList())
            {
                var drop = System.Windows.Clipboard.GetFileDropList();
                if (drop != null && drop.Count > 0)
                {
                    var paths = new List<string>(drop.Count);
                    foreach (string? p in drop)
                    {
                        if (!string.IsNullOrWhiteSpace(p)) paths.Add(p);
                    }
                    if (paths.Count > 0)
                    {
                        return UpsertFilesEntry(paths);
                    }
                }
            }

            if (System.Windows.Clipboard.ContainsText())
            {
                string raw = System.Windows.Clipboard.GetText() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    if (raw.Length > MaxTextBytes) raw = raw[..MaxTextBytes];
                    return UpsertTextEntry(raw);
                }
            }
        }
        catch
        {
            // Clipboard may momentarily be locked by another application
        }

        return null;
    }

    public ClipboardEntry? SaveAnnotatedImage(BitmapSource source)
    {
        if (_disposed || source == null) return null;
        var entry = SaveImageEntry(source, persistToHistory: _enabled, fireCapturedEvent: false);
        if (entry != null)
        {
            CopyToClipboard(entry);
        }
        return entry;
    }

    private ClipboardEntry? SaveImageEntry(BitmapSource source, bool persistToHistory = true, bool fireCapturedEvent = true)
    {
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            byte[] pngBytes = ms.ToArray();
            if (pngBytes.Length == 0) return null;

            string hash = ComputeSha256Hex(pngBytes);
            string folder = Path.Combine(_imagesDir, hash[..16]);
            string filePath = Path.Combine(folder, $"clip_{hash[..8]}.png");

            if (!File.Exists(filePath))
            {
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(filePath, pngBytes);
            }

            var now = DateTime.UtcNow;
            ClipboardEntry entry;
            if (persistToHistory)
            {
                lock (_lock)
                {
                    var existing = _entries.FirstOrDefault(e => e.Kind == ClipboardItemKind.Image && e.ContentHash == hash);
                    if (existing != null)
                    {
                        existing.UpdatedUtc = now;
                        existing.ImagePath = filePath;
                        existing.ImageWidth = source.PixelWidth;
                        existing.ImageHeight = source.PixelHeight;
                        entry = existing;
                    }
                    else
                    {
                        entry = new ClipboardEntry
                        {
                            Id = Guid.NewGuid().ToString("N"),
                            Kind = ClipboardItemKind.Image,
                            ContentHash = hash,
                            ImagePath = filePath,
                            ImageWidth = source.PixelWidth,
                            ImageHeight = source.PixelHeight,
                            CreatedUtc = now,
                            UpdatedUtc = now,
                        };
                        _entries.Add(entry);
                    }
                    PruneLocked();
                }

                SaveHistory();
                HistoryChanged?.Invoke();
            }
            else
            {
                entry = new ClipboardEntry
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Kind = ClipboardItemKind.Image,
                    ContentHash = hash,
                    ImagePath = filePath,
                    ImageWidth = source.PixelWidth,
                    ImageHeight = source.PixelHeight,
                    CreatedUtc = now,
                    UpdatedUtc = now,
                };
            }

            if (fireCapturedEvent) ImageCaptured?.Invoke(entry);
            return entry;
        }
        catch
        {
            return null;
        }
    }

    private ClipboardEntry UpsertFilesEntry(List<string> paths)
    {
        string joined = string.Join("\n", paths.Select(p => p.ToLowerInvariant()));
        string hash = ComputeSha256Hex(Encoding.UTF8.GetBytes("files:" + joined));
        var now = DateTime.UtcNow;
        ClipboardEntry entry;

        lock (_lock)
        {
            var existing = _entries.FirstOrDefault(e => e.Kind == ClipboardItemKind.Files && e.ContentHash == hash);
            if (existing != null)
            {
                existing.UpdatedUtc = now;
                existing.FilePaths = paths;
                entry = existing;
            }
            else
            {
                entry = new ClipboardEntry
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Kind = ClipboardItemKind.Files,
                    ContentHash = hash,
                    FilePaths = paths,
                    Text = string.Join(", ", paths.Select(Path.GetFileName)),
                    CreatedUtc = now,
                    UpdatedUtc = now,
                };
                _entries.Add(entry);
            }
            PruneLocked();
        }

        SaveHistory();
        HistoryChanged?.Invoke();
        return entry;
    }

    private ClipboardEntry UpsertTextEntry(string text)
    {
        string trimmed = text.Trim();
        var (kind, colorHex) = ClassifyText(trimmed);
        string hash = ComputeSha256Hex(Encoding.UTF8.GetBytes($"{kind}:{text}"));
        var now = DateTime.UtcNow;
        ClipboardEntry entry;

        lock (_lock)
        {
            var existing = _entries.FirstOrDefault(e => e.Kind == kind && e.ContentHash == hash);
            if (existing != null)
            {
                existing.UpdatedUtc = now;
                existing.Text = text;
                existing.ColorHex = colorHex;
                entry = existing;
            }
            else
            {
                entry = new ClipboardEntry
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Kind = kind,
                    ContentHash = hash,
                    Text = text,
                    ColorHex = colorHex,
                    CreatedUtc = now,
                    UpdatedUtc = now,
                };
                _entries.Add(entry);
            }
            PruneLocked();
        }

        SaveHistory();
        HistoryChanged?.Invoke();
        return entry;
    }

    public void TogglePin(string id)
    {
        bool changed = false;
        lock (_lock)
        {
            var entry = _entries.FirstOrDefault(e => e.Id == id);
            if (entry != null)
            {
                entry.IsPinned = !entry.IsPinned;
                changed = true;
            }
        }
        if (changed)
        {
            SaveHistory();
            HistoryChanged?.Invoke();
        }
    }

    public void RemoveItem(string id)
    {
        string? imageToDelete = null;
        bool changed = false;
        lock (_lock)
        {
            int idx = _entries.FindIndex(e => e.Id == id);
            if (idx >= 0)
            {
                var removed = _entries[idx];
                _entries.RemoveAt(idx);
                changed = true;
                if (removed.Kind == ClipboardItemKind.Image
                    && !string.IsNullOrWhiteSpace(removed.ImagePath)
                    && !_entries.Any(e => string.Equals(e.ImagePath, removed.ImagePath, StringComparison.OrdinalIgnoreCase)))
                {
                    imageToDelete = removed.ImagePath;
                }
            }
        }

        if (imageToDelete != null) TryDeleteImageAndParent(imageToDelete);
        if (changed)
        {
            SaveHistory();
            HistoryChanged?.Invoke();
        }
    }

    public void ClearUnpinned()
    {
        var imagesToDelete = new List<string>();
        bool changed = false;
        lock (_lock)
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (_entries[i].IsPinned) continue;
                var removed = _entries[i];
                _entries.RemoveAt(i);
                changed = true;
                if (removed.Kind == ClipboardItemKind.Image && !string.IsNullOrWhiteSpace(removed.ImagePath))
                {
                    imagesToDelete.Add(removed.ImagePath);
                }
            }
        }

        foreach (string path in imagesToDelete) TryDeleteImageAndParent(path);
        if (changed)
        {
            SaveHistory();
            HistoryChanged?.Invoke();
        }
    }

    public void ClearAll()
    {
        var imagesToDelete = new List<string>();
        lock (_lock)
        {
            foreach (var item in _entries)
            {
                if (item.Kind == ClipboardItemKind.Image && !string.IsNullOrWhiteSpace(item.ImagePath))
                {
                    imagesToDelete.Add(item.ImagePath);
                }
            }
            _entries.Clear();
        }

        foreach (string path in imagesToDelete) TryDeleteImageAndParent(path);
        SaveHistory();
        HistoryChanged?.Invoke();
    }

    public bool CopyToClipboard(ClipboardEntry item)
    {
        try
        {
            SuppressNextSelfWrite(900);
            bool copied = false;

            switch (item.Kind)
            {
                case ClipboardItemKind.Image:
                {
                    if (string.IsNullOrWhiteSpace(item.ImagePath) || !File.Exists(item.ImagePath)) return false;
                    byte[] bytes = File.ReadAllBytes(item.ImagePath);
                    using var ms = new MemoryStream(bytes);
                    using var tempImg = System.Drawing.Image.FromStream(ms);
                    var bmpCopy = new System.Drawing.Bitmap(tempImg);
                    var wfData = new System.Windows.Forms.DataObject();
                    wfData.SetData(System.Windows.Forms.DataFormats.Bitmap, true, bmpCopy);
                    wfData.SetFileDropList(new StringCollection { item.ImagePath });
                    System.Windows.Forms.Clipboard.SetDataObject(wfData, true);
                    copied = true;
                    break;
                }

                case ClipboardItemKind.Files:
                {
                    if (item.FilePaths == null || item.FilePaths.Count == 0) return false;
                    var files = new StringCollection();
                    foreach (string p in item.FilePaths)
                    {
                        if (!string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)))
                        {
                            files.Add(p);
                        }
                    }
                    if (files.Count == 0) return false;
                    System.Windows.Clipboard.SetFileDropList(files);
                    copied = true;
                    break;
                }

                default:
                {
                    if (string.IsNullOrEmpty(item.Text)) return false;
                    System.Windows.Clipboard.SetText(item.Text);
                    copied = true;
                    break;
                }
            }

            if (!copied) return false;

            lock (_lock)
            {
                var live = _entries.FirstOrDefault(e => e.Id == item.Id);
                if (live != null) live.UpdatedUtc = DateTime.UtcNow;
            }
            SaveHistory();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task PasteItemAsync(ClipboardEntry item, IntPtr targetHwnd, WindowTrackerService tracker)
    {
        if (!CopyToClipboard(item)) return;
        if (targetHwnd == IntPtr.Zero || !Win32Native.IsWindow(targetHwnd)) return;

        tracker.ForceFocusWindow(targetHwnd);
        await Task.Delay(55);

        // Wait until physical modifier/Enter keys are released so we never send a stuck combo
        var deadline = DateTime.UtcNow.AddMilliseconds(350);
        while (DateTime.UtcNow < deadline && IsAnyPasteBlockingKeyDown())
        {
            await Task.Delay(15);
        }

        if (Win32Native.GetForegroundWindow() == targetHwnd)
        {
            Win32Native.SendKeyCombo(Win32Native.VK_CONTROL, Win32Native.VK_V);
        }
    }

    public static System.Windows.DataObject? CreateDragDataObject(ClipboardEntry item)
    {
        try
        {
            switch (item.Kind)
            {
                case ClipboardItemKind.Image:
                    if (string.IsNullOrWhiteSpace(item.ImagePath) || !File.Exists(item.ImagePath)) return null;
                    return new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, new[] { item.ImagePath });

                case ClipboardItemKind.Files:
                    if (item.FilePaths == null || item.FilePaths.Count == 0) return null;
                    var valid = item.FilePaths
                        .Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)))
                        .ToArray();
                    if (valid.Length == 0) return null;
                    return new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, valid);

                default:
                    if (string.IsNullOrEmpty(item.Text)) return null;
                    return new System.Windows.DataObject(System.Windows.DataFormats.UnicodeText, item.Text);
            }
        }
        catch
        {
            return null;
        }
    }

    public static BitmapImage? LoadThumbnailBitmap(string path, int decodeWidth = 340)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    // ─── File Stash API (Faz 3: Dynamic Island Drop Shelf) ───────────────────

    public void AddStashPaths(IEnumerable<string> paths)
    {
        bool changed = false;
        var now = DateTime.UtcNow;
        lock (_lock)
        {
            foreach (string raw in paths)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                if (!File.Exists(raw) && !Directory.Exists(raw)) continue;
                if (_stash.Any(s => string.Equals(s.Path, raw, StringComparison.OrdinalIgnoreCase))) continue;

                string trimmed = raw.TrimEnd('\\', '/');
                string ext = Path.GetExtension(trimmed);
                string displayName = (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
                    ? Path.GetFileNameWithoutExtension(trimmed)
                    : Path.GetFileName(trimmed);
                _stash.Add(new StashFileEntry
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Path = raw,
                    Name = displayName,
                    IsImage = ImageExtensions.Contains(ext),
                    AddedUtc = now,
                });
                changed = true;
            }
        }
        if (changed) StashChanged?.Invoke();
    }

    public void RemoveStashItem(string id)
    {
        bool changed = false;
        lock (_lock)
        {
            int idx = _stash.FindIndex(s => s.Id == id);
            if (idx >= 0)
            {
                _stash.RemoveAt(idx);
                changed = true;
            }
        }
        if (changed) StashChanged?.Invoke();
    }

    public void ClearStash()
    {
        bool changed;
        lock (_lock)
        {
            changed = _stash.Count > 0;
            _stash.Clear();
        }
        if (changed) StashChanged?.Invoke();
    }

    // ─── Privacy & Helpers ───────────────────────────────────────────────────

    private bool ShouldIgnoreCurrentClipboard()
    {
        try
        {
            if (_fmtExclude != 0 && Win32Native.IsClipboardFormatAvailable(_fmtExclude))
            {
                return true;
            }

            if (_fmtCanInclude != 0 && Win32Native.IsClipboardFormatAvailable(_fmtCanInclude))
            {
                if (Win32Native.OpenClipboard(IntPtr.Zero))
                {
                    try
                    {
                        IntPtr handle = Win32Native.GetClipboardData(_fmtCanInclude);
                        if (handle != IntPtr.Zero)
                        {
                            IntPtr ptr = Win32Native.GlobalLock(handle);
                            if (ptr != IntPtr.Zero)
                            {
                                try
                                {
                                    int canInclude = Marshal.ReadInt32(ptr);
                                    if (canInclude == 0) return true;
                                }
                                finally
                                {
                                    Win32Native.GlobalUnlock(handle);
                                }
                            }
                        }
                    }
                    finally
                    {
                        Win32Native.CloseClipboard();
                    }
                }
            }
        }
        catch { }

        return false;
    }

    private static (ClipboardItemKind Kind, string? ColorHex) ClassifyText(string trimmed)
    {
        if (trimmed.Length <= 48 && HexColorRegex.IsMatch(trimmed))
        {
            return (ClipboardItemKind.Color, NormalizeHex(trimmed));
        }

        if (trimmed.Length <= 48)
        {
            var rgbMatch = RgbColorRegex.Match(trimmed);
            if (rgbMatch.Success
                && int.TryParse(rgbMatch.Groups[1].Value, out int r)
                && int.TryParse(rgbMatch.Groups[2].Value, out int g)
                && int.TryParse(rgbMatch.Groups[3].Value, out int b)
                && r <= 255 && g <= 255 && b <= 255)
            {
                return (ClipboardItemKind.Color, $"#{r:X2}{g:X2}{b:X2}");
            }
        }

        if (!trimmed.Contains('\n') && !trimmed.Contains(' ')
            && (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            && Uri.TryCreate(trimmed, UriKind.Absolute, out _))
        {
            return (ClipboardItemKind.Link, null);
        }

        return (ClipboardItemKind.Text, null);
    }

    private static string NormalizeHex(string raw)
    {
        string h = raw.Trim();
        if (h.Length == 4 && h[0] == '#')
        {
            return $"#{h[1]}{h[1]}{h[2]}{h[2]}{h[3]}{h[3]}".ToUpperInvariant();
        }
        return h.ToUpperInvariant();
    }

    private static bool IsAnyPasteBlockingKeyDown()
    {
        return (Win32Native.GetAsyncKeyState(Win32Native.VK_RETURN) & 0x8000) != 0
            || (Win32Native.GetAsyncKeyState(Win32Native.VK_LWIN) & 0x8000) != 0
            || (Win32Native.GetAsyncKeyState(Win32Native.VK_RWIN) & 0x8000) != 0
            || (Win32Native.GetAsyncKeyState(Win32Native.VK_CONTROL) & 0x8000) != 0
            || (Win32Native.GetAsyncKeyState(Win32Native.VK_SHIFT) & 0x8000) != 0
            || (Win32Native.GetAsyncKeyState(Win32Native.VK_MENU) & 0x8000) != 0;
    }

    private void PruneLocked()
    {
        var unpinnedImages = _entries
            .Where(e => !e.IsPinned && e.Kind == ClipboardItemKind.Image)
            .OrderByDescending(e => e.UpdatedUtc)
            .ToList();
        if (unpinnedImages.Count > MaxUnpinnedImages)
        {
            foreach (var stale in unpinnedImages.Skip(MaxUnpinnedImages))
            {
                _entries.Remove(stale);
                if (!string.IsNullOrWhiteSpace(stale.ImagePath))
                {
                    TryDeleteImageAndParent(stale.ImagePath);
                }
            }
        }

        var unpinnedOther = _entries
            .Where(e => !e.IsPinned && e.Kind != ClipboardItemKind.Image)
            .OrderByDescending(e => e.UpdatedUtc)
            .ToList();
        if (unpinnedOther.Count > MaxUnpinnedOther)
        {
            foreach (var stale in unpinnedOther.Skip(MaxUnpinnedOther))
            {
                _entries.Remove(stale);
            }
        }
    }

    private void TryDeleteImageAndParent(string imagePath)
    {
        try
        {
            if (File.Exists(imagePath)) File.Delete(imagePath);
            string? dir = Path.GetDirectoryName(imagePath);
            if (!string.IsNullOrWhiteSpace(dir)
                && dir.StartsWith(_imagesDir, StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(dir)
                && !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir);
            }
        }
        catch { }
    }

    private void LoadHistory()
    {
        try
        {
            if (!File.Exists(_historyPath)) return;
            var items = JsonSerializer.Deserialize<List<ClipboardEntry>>(File.ReadAllText(_historyPath), JsonOpts);
            if (items == null) return;

            lock (_lock)
            {
                _entries.Clear();
                foreach (var item in items)
                {
                    if (item.Kind == ClipboardItemKind.Image
                        && (string.IsNullOrWhiteSpace(item.ImagePath) || !File.Exists(item.ImagePath)))
                    {
                        continue;
                    }
                    _entries.Add(item);
                }
            }
        }
        catch
        {
            lock (_lock) _entries.Clear();
        }
    }

    private void SaveHistory()
    {
        try
        {
            Directory.CreateDirectory(_rootDir);
            string json;
            lock (_lock)
            {
                json = JsonSerializer.Serialize(_entries, JsonOpts);
            }
            string tmp = _historyPath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tmp, _historyPath, overwrite: true);
        }
        catch { }
    }

    private static string ComputeSha256Hex(byte[] bytes)
    {
        byte[] hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public void Dispose()
    {
        _disposed = true;
    }
}
