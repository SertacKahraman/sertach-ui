using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SertachUI.Models;
using SertachUI.Native;

namespace SertachUI.Services;

internal enum LauncherItemKind
{
    App,
    File,
    Folder,
    Setting,
    Command,
    Calculator,
    Web,
}

internal sealed class LauncherEntry
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Subtitle { get; init; }
    public required string TargetPath { get; init; }
    public string? AppsFolderId { get; init; }
    public string? Arguments { get; init; }
    public required LauncherItemKind Kind { get; init; }
    public string? FallbackGlyph { get; init; }
    public string? CommandKey { get; init; }
    public string? IconCacheKey { get; init; }
    public string? SearchKeywords { get; init; }
    public DateTime LastUsedUtc { get; init; }
}

/// <summary>
/// High-performance background STA indexer for the 2-column Spotlight / Raycast Launcher.
/// Uses shell:AppsFolder + IShellItemImageFactory so every Windows 11 app (Paint, Calculator,
/// Settings, Terminal, Photos, Store, WhatsApp, Notepad, etc.) uses its genuine native OS icon,
/// merges Start Menu .lnk shortcuts and Registry App Paths, pre-caches Home icons off the UI thread,
/// and provides Turkish/diacritic-insensitive fuzzy + acronym + alias search ranking.
/// </summary>
internal sealed class LauncherIndexService
{
    private const int MaxIconCacheEntries = 64;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(90);

    private readonly object _indexLock = new();
    private readonly ConcurrentDictionary<string, BitmapSource?> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<string> _iconCacheOrder = new();
    private readonly ConcurrentDictionary<string, Task<ImageSource?>> _inflightIcons = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<(LauncherEntry Entry, string Key, TaskCompletionSource<ImageSource?> Tcs)> _iconQueue = new();
    private int _iconWorkerRunning;

    private static readonly HashSet<string> SharedExtensionIcons = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx",
        ".txt", ".zip", ".rar", ".7z", ".mp3", ".wav", ".mp4", ".mkv",
        ".json", ".xml", ".csv", ".cs", ".js", ".ts", ".py", ".html", ".css", ".md",
    };

    private List<LauncherEntry> _apps = new();
    private List<LauncherEntry> _settingsAndCommands = new();
    private List<LauncherEntry> _filesAndFolders = new();
    private List<LauncherEntry> _recentItems = new();
    private DateTime _lastIndexedUtc = DateTime.MinValue;
    private int _indexing;

    public int IndexGeneration { get; private set; }
    public event Action? IndexUpdated;

    public IReadOnlyList<LauncherEntry> GetAllApps()
    {
        lock (_indexLock)
        {
            return _apps.OrderBy(a => a.Name, StringComparer.Create(Loc.Culture, ignoreCase: true)).ToList();
        }
    }

    public IReadOnlyList<LauncherEntry> GetRecentItems(int maxCount = 4)
    {
        lock (_indexLock)
        {
            return _recentItems.Take(Math.Max(0, maxCount)).ToList();
        }
    }

    public IReadOnlyList<LauncherEntry> GetStartPinnedApps(IReadOnlyList<DockAppDto> dockApps, PinnedAppsStore pinnedStore)
    {
        _ = dockApps;
        List<LauncherEntry> snapshot;
        lock (_indexLock)
        {
            snapshot = new List<LauncherEntry>(_apps);
        }

        var result = new List<LauncherEntry>(24);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (pinnedStore.Settings.StartPinnedAppIds is { } customIds)
        {
            foreach (string rawId in customIds)
            {
                if (string.IsNullOrWhiteSpace(rawId)) continue;
                var match = snapshot.FirstOrDefault(a =>
                    a.Id.Equals(rawId, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(a.AppsFolderId) && a.AppsFolderId.Equals(rawId, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrEmpty(a.TargetPath) && a.TargetPath.Equals(rawId, StringComparison.OrdinalIgnoreCase)));
                if (match != null && seen.Add(match.Id))
                {
                    result.Add(match);
                }
            }
            return result;
        }

        // First run default: 18 apps actually installed on this machine
        foreach (var pin in pinnedStore.PinnedApps)
        {
            if (result.Count >= 18) break;
            if (string.IsNullOrWhiteSpace(pin.ExecutablePath)) continue;

            string exeStem = Path.GetFileNameWithoutExtension(pin.ExecutablePath);
            string displayName = exeStem.Equals("explorer", StringComparison.OrdinalIgnoreCase)
                ? Loc.T("system.fileExplorer")
                : pin.Name;

            var matched = snapshot.FirstOrDefault(a =>
                (!string.IsNullOrEmpty(a.TargetPath) && a.TargetPath.Equals(pin.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                || NormalizeForSearch(a.Name) == NormalizeForSearch(displayName)
                || (exeStem.Equals("explorer", StringComparison.OrdinalIgnoreCase) && a.TargetPath.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)));

            if (matched != null)
            {
                if (seen.Add(NormalizeForSearch(matched.Name)))
                {
                    result.Add(matched);
                }
                continue;
            }

            if (!seen.Add(NormalizeForSearch(displayName))) continue;
            result.Add(new LauncherEntry
            {
                Id = $"pin:{pin.Id}",
                Name = displayName,
                Subtitle = Loc.T("launcher.kind.app"),
                TargetPath = pin.ExecutablePath,
                Arguments = pin.Arguments,
                Kind = LauncherItemKind.App,
                FallbackGlyph = "\uE71D",
                IconCacheKey = pin.ExecutablePath,
                SearchKeywords = BuildKeywords(displayName, pin.ExecutablePath, null),
            });
        }

        string[] preferredKeys =
        {
            "explorer.exe",
            "immersivecontrolpanel",
            "microsoft.windowsstore",
            "photos",
            "microsoft.windowscalculator",
            "microsoft.windowsnotepad",
            "microsoft.paint",
            "microsoft.windowsterminal",
            "taskmgr.exe",
            "snippingtool",
            "windowsalarms",
            "zunemusic",
            "microsoft.edge",
            "chrome",
            "firefox",
            "brave",
            "microsoft.todos",
            "microsoft.windowscommunicationsapps",
        };

        foreach (string key in preferredKeys)
        {
            if (result.Count >= 18) break;
            var match = snapshot.FirstOrDefault(a =>
                (a.AppsFolderId != null && a.AppsFolderId.Contains(key, StringComparison.OrdinalIgnoreCase))
                || Path.GetFileName(a.TargetPath).Equals(key, StringComparison.OrdinalIgnoreCase)
                || NormalizeForSearch(a.Name).Contains(key, StringComparison.OrdinalIgnoreCase));
            if (match != null && seen.Add(NormalizeForSearch(match.Name)))
            {
                result.Add(match);
            }
        }

        foreach (var app in snapshot.OrderByDescending(a => !string.IsNullOrEmpty(a.AppsFolderId)))
        {
            if (result.Count >= 18) break;
            if (seen.Add(NormalizeForSearch(app.Name)))
            {
                result.Add(app);
            }
        }

        return result;
    }

    public bool IsPinnedToStart(LauncherEntry entry, IReadOnlyList<DockAppDto> dockApps, PinnedAppsStore pinnedStore)
    {
        var current = GetStartPinnedApps(dockApps, pinnedStore);
        return current.Any(a =>
            a.Id.Equals(entry.Id, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrEmpty(a.AppsFolderId) && !string.IsNullOrEmpty(entry.AppsFolderId)
                && a.AppsFolderId.Equals(entry.AppsFolderId, StringComparison.OrdinalIgnoreCase)));
    }

    public bool ToggleStartPin(LauncherEntry entry, IReadOnlyList<DockAppDto> dockApps, PinnedAppsStore pinnedStore)
    {
        if (pinnedStore.Settings.StartPinnedAppIds == null)
        {
            pinnedStore.Settings.StartPinnedAppIds = GetStartPinnedApps(dockApps, pinnedStore)
                .Select(a => a.Id)
                .ToList();
        }

        var list = pinnedStore.Settings.StartPinnedAppIds;
        int idx = list.FindIndex(id =>
            id.Equals(entry.Id, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrEmpty(entry.AppsFolderId) && id.Equals(entry.AppsFolderId, StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrEmpty(entry.TargetPath) && id.Equals(entry.TargetPath, StringComparison.OrdinalIgnoreCase)));

        bool pinned;
        if (idx >= 0)
        {
            list.RemoveAt(idx);
            pinned = false;
        }
        else
        {
            list.Add(entry.Id);
            pinned = true;
        }

        pinnedStore.SaveSettings();
        return pinned;
    }

    public void ReorderStartPinned(int fromIndex, int toIndex, IReadOnlyList<DockAppDto> dockApps, PinnedAppsStore pinnedStore)
    {
        if (pinnedStore.Settings.StartPinnedAppIds == null)
        {
            pinnedStore.Settings.StartPinnedAppIds = GetStartPinnedApps(dockApps, pinnedStore)
                .Select(a => a.Id)
                .ToList();
        }

        var list = pinnedStore.Settings.StartPinnedAppIds;
        if (fromIndex < 0 || fromIndex >= list.Count || toIndex < 0 || toIndex >= list.Count || fromIndex == toIndex)
        {
            return;
        }

        string moved = list[fromIndex];
        list.RemoveAt(fromIndex);
        list.Insert(toIndex, moved);
        pinnedStore.SaveSettings();
    }

    public void WarmUpAsync(PinnedAppsStore? pinnedStore = null)
    {
        if (DateTime.UtcNow - _lastIndexedUtc < RefreshInterval && _apps.Count > 0) return;
        if (Interlocked.CompareExchange(ref _indexing, 1, 0) != 0) return;

        var thread = new Thread(() =>
        {
            try
            {
                RebuildIndexInternal(pinnedStore);
            }
            catch (Exception ex)
            {
                ShellLogger.Error("LauncherIndexService failed during STA rebuild.", ex);
            }
            finally
            {
                Interlocked.Exchange(ref _indexing, 0);
            }
        })
        {
            IsBackground = true,
            Name = "LauncherIndexSTA",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public void EnsureFreshAsync(PinnedAppsStore? pinnedStore = null) => WarmUpAsync(pinnedStore);

    public void InvalidateLocalizedEntries()
    {
        lock (_indexLock)
        {
            _settingsAndCommands = BuildSettingsAndCommands();
            IndexGeneration++;
        }
    }

    public IReadOnlyList<LauncherEntry> GetPinnedHomeApps(IReadOnlyList<DockAppDto> dockApps, PinnedAppsStore pinnedStore)
    {
        _ = dockApps;
        List<LauncherEntry> snapshot;
        lock (_indexLock)
        {
            snapshot = new List<LauncherEntry>(_apps);
        }

        var result = new List<LauncherEntry>(12);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. User's pinned Dock apps first (preferring matching AppsFolder entry for genuine Win11 icon)
        foreach (var pin in pinnedStore.PinnedApps)
        {
            if (result.Count >= 12) break;
            if (string.IsNullOrWhiteSpace(pin.ExecutablePath)) continue;

            string exeStem = Path.GetFileNameWithoutExtension(pin.ExecutablePath);
            string displayName = exeStem.Equals("explorer", StringComparison.OrdinalIgnoreCase)
                ? Loc.T("system.fileExplorer")
                : pin.Name;

            var matched = snapshot.FirstOrDefault(a =>
                (!string.IsNullOrEmpty(a.TargetPath) && a.TargetPath.Equals(pin.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                || NormalizeForSearch(a.Name) == NormalizeForSearch(displayName)
                || (exeStem.Equals("explorer", StringComparison.OrdinalIgnoreCase) && a.TargetPath.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)));

            if (matched != null)
            {
                if (seen.Add(NormalizeForSearch(matched.Name)))
                {
                    result.Add(matched);
                }
                continue;
            }

            if (!seen.Add(NormalizeForSearch(displayName))) continue;
            result.Add(new LauncherEntry
            {
                Id = $"pin:{pin.Id}",
                Name = displayName,
                Subtitle = Loc.T("launcher.kind.app"),
                TargetPath = pin.ExecutablePath,
                Arguments = pin.Arguments,
                Kind = LauncherItemKind.App,
                FallbackGlyph = "\uE71D",
                IconCacheKey = pin.ExecutablePath,
                SearchKeywords = BuildKeywords(displayName, pin.ExecutablePath, null),
            });
        }

        // 2. Fill remaining slots with official Windows apps from AppsFolder
        string[] preferredKeys =
        {
            "immersivecontrolpanel",
            "microsoft.windowscalculator",
            "microsoft.paint",
            "microsoft.windowsnotepad",
            "microsoft.windowsterminal",
            "microsoft.windowsstore",
            "photos",
            "taskmgr.exe",
            "explorer.exe",
        };

        foreach (string key in preferredKeys)
        {
            if (result.Count >= 12) break;
            var match = snapshot.FirstOrDefault(a =>
                (a.AppsFolderId != null && a.AppsFolderId.Contains(key, StringComparison.OrdinalIgnoreCase))
                || Path.GetFileName(a.TargetPath).Equals(key, StringComparison.OrdinalIgnoreCase));
            if (match != null && seen.Add(NormalizeForSearch(match.Name)))
            {
                result.Add(match);
            }
        }

        foreach (var app in snapshot)
        {
            if (result.Count >= 12) break;
            if (seen.Add(NormalizeForSearch(app.Name)))
            {
                result.Add(app);
            }
        }

        return result;
    }

    public IReadOnlyList<LauncherEntry> Search(string rawQuery, int maxResults = 16, CurrencyRatesCache? currencyCache = null)
    {
        string query = (rawQuery ?? string.Empty).Trim();
        var results = new List<LauncherEntry>(maxResults);
        if (string.IsNullOrEmpty(query)) return results;

        if (TryEvaluateMath(query, out string calcValue))
        {
            results.Add(new LauncherEntry
            {
                Id = "calc:result",
                Name = calcValue,
                Subtitle = $"{query}  =  {Loc.T("launcher.kind.calc")}",
                TargetPath = calcValue,
                Kind = LauncherItemKind.Calculator,
                FallbackGlyph = "\uE8EF",
                IconCacheKey = "glyph:calc",
            });
        }
        else if (LauncherConverterService.TryConvert(query, currencyCache, out var conv))
        {
            results.Add(new LauncherEntry
            {
                Id = "convert:result",
                Name = conv.DisplayValue,
                Subtitle = conv.Subtitle,
                TargetPath = conv.CopyValue,
                Kind = LauncherItemKind.Calculator,
                FallbackGlyph = conv.Glyph,
                IconCacheKey = "glyph:calc",
            });
        }

        string normQuery = NormalizeForSearch(query);
        if (string.IsNullOrEmpty(normQuery)) return results;

        List<LauncherEntry> apps;
        List<LauncherEntry> settings;
        List<LauncherEntry> files;
        lock (_indexLock)
        {
            apps = _apps;
            settings = _settingsAndCommands;
            files = _filesAndFolders;
        }

        var scored = new List<(LauncherEntry Entry, int Score)>(96);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void ScoreCollection(IReadOnlyList<LauncherEntry> list, int baseWeight)
        {
            foreach (var entry in list)
            {
                int matchScore = ComputeMatchScore(entry, normQuery);
                if (matchScore <= 0) continue;
                string dedup = $"{entry.Kind}:{NormalizeForSearch(entry.Name)}";
                if (!seen.Add(dedup)) continue;
                scored.Add((entry, baseWeight + matchScore));
            }
        }

        ScoreCollection(apps, 400);
        ScoreCollection(settings, 280);
        ScoreCollection(files, 140);

        scored.Sort((a, b) =>
        {
            int cmp = b.Score.CompareTo(a.Score);
            if (cmp != 0) return cmp;
            return string.Compare(a.Entry.Name, b.Entry.Name, StringComparison.OrdinalIgnoreCase);
        });

        int take = Math.Max(0, maxResults - results.Count - 1);
        for (int i = 0; i < scored.Count && i < take; i++)
        {
            results.Add(scored[i].Entry);
        }

        string encoded = Uri.EscapeDataString(query);
        results.Add(new LauncherEntry
        {
            Id = "web:search",
            Name = Loc.T("launcher.searchWeb", query),
            Subtitle = "Google",
            TargetPath = $"https://www.google.com/search?q={encoded}",
            Kind = LauncherItemKind.Web,
            FallbackGlyph = "\uE774",
            IconCacheKey = "glyph:web",
        });

        return results;
    }

    public List<LauncherEntry> SearchLocalFiles(string rawQuery, int maxResults = 6, CancellationToken ct = default)
    {
        string query = (rawQuery ?? string.Empty).Trim();
        string normQuery = NormalizeForSearch(query);
        if (normQuery.Length < 2) return new List<LauncherEntry>();

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.Combine(userProfile, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        ];

        var skippedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "node_modules", ".git", "bin", "obj", ".vs", "$RECYCLE.BIN",
        };

        var scored = new List<(LauncherEntry Entry, int Score)>(32);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void ScanDir(string dir, int depth, ref int remaining)
        {
            if (ct.IsCancellationRequested || remaining <= 0 || depth > 2) return;
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(dir);
            }
            catch
            {
                return;
            }

            foreach (string fullPath in entries)
            {
                if (ct.IsCancellationRequested || remaining <= 0) return;
                remaining--;

                string name = Path.GetFileName(fullPath);
                if (string.IsNullOrEmpty(name) || name.StartsWith('.')) continue;

                FileAttributes attrs;
                try
                {
                    attrs = File.GetAttributes(fullPath);
                }
                catch
                {
                    continue;
                }

                if ((attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                bool isDir = (attrs & FileAttributes.Directory) != 0;
                if (isDir && skippedDirs.Contains(name)) continue;

                string normName = NormalizeForSearch(name);
                if (normName.Contains(normQuery, StringComparison.Ordinal) && seenPaths.Add(fullPath))
                {
                    string parent = Path.GetFileName(Path.GetDirectoryName(fullPath) ?? string.Empty);
                    var entry = new LauncherEntry
                    {
                        Id = $"lfile:{fullPath}",
                        Name = name,
                        Subtitle = string.IsNullOrEmpty(parent) ? Loc.T(isDir ? "launcher.kind.folder" : "launcher.kind.file") : parent,
                        TargetPath = fullPath,
                        Kind = isDir ? LauncherItemKind.Folder : LauncherItemKind.File,
                        FallbackGlyph = isDir ? "\uE8B7" : "\uE8A5",
                        IconCacheKey = isDir ? "folder:generic" : fullPath,
                    };
                    int score = ComputeMatchScore(entry, normQuery);
                    if (score > 0) scored.Add((entry, score));
                }

                if (isDir && depth < 2)
                {
                    ScanDir(fullPath, depth + 1, ref remaining);
                }
            }
        }

        foreach (string root in roots)
        {
            if (ct.IsCancellationRequested) break;
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            int budget = 400;
            ScanDir(root, 0, ref budget);
        }

        scored.Sort((a, b) => b.Score.CompareTo(a.Score));
        return scored.Take(Math.Max(1, maxResults)).Select(x => x.Entry).ToList();
    }

    public ImageSource? TryGetCachedIcon(LauncherEntry entry)
    {
        if (UsesGlyphOnly(entry)) return null;
        string key = GetIconKey(entry);
        if (string.IsNullOrWhiteSpace(key)) return null;
        return _iconCache.TryGetValue(key, out var cached) ? cached : null;
    }

    public bool IsKnownMissingIcon(LauncherEntry entry)
    {
        if (UsesGlyphOnly(entry)) return false;
        string key = GetIconKey(entry);
        if (string.IsNullOrWhiteSpace(key)) return true;
        return _iconCache.TryGetValue(key, out var cached) && cached == null;
    }

    public Task<ImageSource?> GetIconAsync(LauncherEntry entry)
    {
        if (UsesGlyphOnly(entry)) return Task.FromResult<ImageSource?>(null);
        string key = GetIconKey(entry);
        if (string.IsNullOrWhiteSpace(key)) return Task.FromResult<ImageSource?>(null);

        if (_iconCache.TryGetValue(key, out var cached))
        {
            return Task.FromResult<ImageSource?>(cached);
        }

        return _inflightIcons.GetOrAdd(key, static (k, state) =>
        {
            var (self, item) = state;
            var tcs = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
            self._iconQueue.Enqueue((item, k, tcs));
            self.EnsureIconWorkerRunning();
            return tcs.Task;
        }, (this, entry));
    }

    private void EnsureIconWorkerRunning()
    {
        if (Interlocked.CompareExchange(ref _iconWorkerRunning, 1, 0) != 0) return;

        var sta = new Thread(() =>
        {
            try
            {
                while (true)
                {
                    while (_iconQueue.TryDequeue(out var job))
                    {
                        try
                        {
                            var bmp = ExtractEntryIconSta(job.Entry);
                            StoreIcon(job.Key, bmp);
                            job.Tcs.TrySetResult(bmp);
                        }
                        catch
                        {
                            StoreIcon(job.Key, null);
                            job.Tcs.TrySetResult(null);
                        }
                        finally
                        {
                            _inflightIcons.TryRemove(job.Key, out _);
                        }
                    }

                    Interlocked.Exchange(ref _iconWorkerRunning, 0);
                    if (_iconQueue.IsEmpty || Interlocked.CompareExchange(ref _iconWorkerRunning, 1, 0) != 0)
                    {
                        break;
                    }
                }
            }
            catch
            {
                Interlocked.Exchange(ref _iconWorkerRunning, 0);
            }
        })
        {
            IsBackground = true,
            Name = "LauncherIconQueueSTA",
        };
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
    }

    private static bool UsesGlyphOnly(LauncherEntry entry) =>
        entry.Kind is LauncherItemKind.Calculator or LauncherItemKind.Web or LauncherItemKind.Command
        || (entry.Kind == LauncherItemKind.Setting && string.IsNullOrEmpty(entry.AppsFolderId));

    private static string GetIconKey(LauncherEntry entry)
    {
        if (entry.Kind == LauncherItemKind.File && !string.IsNullOrWhiteSpace(entry.TargetPath))
        {
            string ext = Path.GetExtension(entry.TargetPath);
            if (!string.IsNullOrEmpty(ext) && SharedExtensionIcons.Contains(ext))
            {
                return $"ext:{ext.ToLowerInvariant()}";
            }
        }
        return entry.IconCacheKey ?? (!string.IsNullOrEmpty(entry.AppsFolderId) ? $"apps:{entry.AppsFolderId}" : entry.TargetPath);
    }

    private void StoreIcon(string key, BitmapSource? bmp)
    {
        if (_iconCache.TryAdd(key, bmp))
        {
            _iconCacheOrder.Enqueue(key);
        }
        else
        {
            _iconCache[key] = bmp;
        }
        while (_iconCache.Count > MaxIconCacheEntries && _iconCacheOrder.TryDequeue(out string? oldKey))
        {
            _iconCache.TryRemove(oldKey, out _);
        }
    }

    private void RebuildIndexInternal(PinnedAppsStore? pinnedStore)
    {
        string kindApp = Loc.T("launcher.kind.app");
        var apps = new List<LauncherEntry>(180);
        var seenApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Build lookup of Start Menu .lnk shortcuts by normalized name so AppsFolder entries
        // can also support "Run as administrator" and "Open file location".
        var lnkByNormName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var allLnks = new List<(string Name, string Path)>(120);

        string[] startMenuRoots =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
        };
        foreach (string root in startMenuRoots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (string file in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (IsJunkAppName(name)) continue;
                    string norm = NormalizeForSearch(name);
                    lnkByNormName.TryAdd(norm, file);
                    allLnks.Add((name, file));
                }
            }
            catch { }
        }

        // 1. Enumerate ALL genuine Windows 11 apps (Win32 + UWP + MSIX + Settings + Paint + Calc + Terminal)
        int appsFolderCount = 0;
        var eagerIconItems = new List<LauncherEntry>(28);
        try
        {
            Guid fid = Win32Native.FOLDERID_AppsFolder;
            Guid iidItem = Win32Native.IID_IShellItem;
            if (Win32Native.SHGetKnownFolderItem(ref fid, 0, IntPtr.Zero, ref iidItem, out object? folderObj) == 0 && folderObj is Win32Native.IShellItem folder)
            {
                try
                {
                    Guid bhid = Win32Native.BHID_EnumItems;
                    Guid iidEnum = Win32Native.IID_IEnumShellItems;
                    if (folder.BindToHandler(IntPtr.Zero, ref bhid, ref iidEnum, out object? enumObj) == 0 && enumObj is Win32Native.IEnumShellItems enumerator)
                    {
                        try
                        {
                            var arr = new Win32Native.IShellItem[1];
                            while (enumerator.Next(1, arr, out uint fetched) == 0 && fetched == 1)
                            {
                                var item = arr[0];
                                try
                                {
                                    item.GetDisplayName(Win32Native.SIGDN_NORMALDISPLAY, out string? name);
                                    item.GetDisplayName(Win32Native.SIGDN_DESKTOPABSOLUTEPARSING, out string? parsing);
                                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(parsing)) continue;
                                    if (IsJunkAppName(name) || IsJunkParsingName(parsing)) continue;

                                    string norm = NormalizeForSearch(name);
                                    if (!seenApps.Add(norm)) continue;

                                    lnkByNormName.TryGetValue(norm, out string? matchedLnk);
                                    string cacheKey = $"apps:{parsing}";

                                    var entry = new LauncherEntry
                                    {
                                        Id = $"apps:{parsing}",
                                        Name = name.Trim(),
                                        Subtitle = kindApp,
                                        TargetPath = matchedLnk ?? string.Empty,
                                        AppsFolderId = parsing,
                                        Kind = LauncherItemKind.App,
                                        FallbackGlyph = "\uE71D",
                                        IconCacheKey = cacheKey,
                                        SearchKeywords = BuildKeywords(name, matchedLnk, parsing),
                                    };
                                    apps.Add(entry);
                                    appsFolderCount++;

                                    // Eagerly extract genuine icons for common Windows apps right on this STA thread!
                                    if (IsPriorityPrewarmApp(parsing, name) && item is Win32Native.IShellItemImageFactory factory)
                                    {
                                        var bmp = ExtractFromImageFactory(factory, 48);
                                        if (bmp != null) StoreIcon(cacheKey, bmp);
                                    }
                                    else if (eagerIconItems.Count < 16)
                                    {
                                        eagerIconItems.Add(entry);
                                    }
                                }
                                finally
                                {
                                    if (Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
                                }
                            }
                        }
                        finally
                        {
                            if (Marshal.IsComObject(enumerator)) Marshal.ReleaseComObject(enumerator);
                        }
                    }
                }
                finally
                {
                    if (Marshal.IsComObject(folder)) Marshal.ReleaseComObject(folder);
                }
            }
        }
        catch (Exception ex)
        {
            ShellLogger.Error("LauncherIndexService shell:AppsFolder enumeration failed.", ex);
        }

        // 2. Merge remaining Start Menu .lnk shortcuts not already present
        foreach (var (name, path) in allLnks)
        {
            string norm = NormalizeForSearch(name);
            if (!seenApps.Add(norm)) continue;
            apps.Add(new LauncherEntry
            {
                Id = $"lnk:{path}",
                Name = name,
                Subtitle = kindApp,
                TargetPath = path,
                Kind = LauncherItemKind.App,
                FallbackGlyph = "\uE71D",
                IconCacheKey = path,
                SearchKeywords = BuildKeywords(name, path, null),
            });
        }

        // 3. Merge Registry App Paths (finds installed Win32 tools missing from Start Menu)
        MergeAppPathsFromRegistry(Registry.LocalMachine, apps, seenApps, kindApp);
        MergeAppPathsFromRegistry(Registry.CurrentUser, apps, seenApps, kindApp);

        // 4. Guarantee Explorer & Task Manager exist with genuine native icons
        void EnsureSystemApp(string name, string exe, string keywords)
        {
            string norm = NormalizeForSearch(name);
            var existing = apps.FirstOrDefault(a =>
                Path.GetFileName(a.TargetPath).Equals(exe, StringComparison.OrdinalIgnoreCase)
                || NormalizeForSearch(a.Name) == norm);
            if (existing != null)
            {
                if (TryGetCachedIcon(existing) == null)
                {
                    var bmp = ExtractEntryIconSta(existing);
                    if (bmp != null) StoreIcon(GetIconKey(existing), bmp);
                }
                return;
            }

            var entry = new LauncherEntry
            {
                Id = $"sys:{exe}",
                Name = name,
                Subtitle = kindApp,
                TargetPath = exe,
                Kind = LauncherItemKind.App,
                FallbackGlyph = "\uE8B7",
                IconCacheKey = exe,
                SearchKeywords = NormalizeForSearch(keywords),
            };
            apps.Add(entry);
            seenApps.Add(norm);
            var icon = ExtractEntryIconSta(entry);
            if (icon != null) StoreIcon(GetIconKey(entry), icon);
        }

        EnsureSystemApp(Loc.T("system.fileExplorer"), "explorer.exe", "explorer files dosya gezgini folder");
        EnsureSystemApp(Loc.T("flyout.searchItemTaskManager"), "taskmgr.exe", "taskmgr task manager gorev yoneticisi");

        var settings = BuildSettingsAndCommands();
        var files = BuildFilesAndFoldersIndex();
        var recent = BuildRecentItemsIndex(files);

        // Pre-cache icons for Home pinned tiles + Recent 2x2 grid on this STA thread (0ms UI open!)
        lock (_indexLock)
        {
            _apps = apps;
            _settingsAndCommands = settings;
            _filesAndFolders = files;
            _recentItems = recent;
            _lastIndexedUtc = DateTime.UtcNow;
            IndexGeneration++;
        }

        if (pinnedStore != null)
        {
            foreach (var pinEntry in GetStartPinnedApps(Array.Empty<DockAppDto>(), pinnedStore).Take(18))
            {
                if (UsesGlyphOnly(pinEntry) || TryGetCachedIcon(pinEntry) != null) continue;
                var bmp = ExtractEntryIconSta(pinEntry);
                if (bmp != null) StoreIcon(GetIconKey(pinEntry), bmp);
            }
        }

        foreach (var rec in recent.Take(6))
        {
            if (UsesGlyphOnly(rec) || TryGetCachedIcon(rec) != null) continue;
            var bmp = ExtractEntryIconSta(rec);
            if (bmp != null) StoreIcon(GetIconKey(rec), bmp);
        }

        ShellLogger.Info($"LauncherIndexService indexed {apps.Count} apps (AppsFolder={appsFolderCount}), {files.Count} files.");
        IndexUpdated?.Invoke();
    }

    private static void MergeAppPathsFromRegistry(
        RegistryKey root,
        List<LauncherEntry> apps,
        HashSet<string> seenApps,
        string kindApp)
    {
        try
        {
            using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
            if (key == null) return;

            foreach (string subName in key.GetSubKeyNames())
            {
                if (!subName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    using var sub = key.OpenSubKey(subName);
                    string? exePath = sub?.GetValue(null) as string;
                    if (string.IsNullOrWhiteSpace(exePath)) continue;
                    exePath = exePath.Trim('"');
                    if (!File.Exists(exePath)) continue;

                    string stem = Path.GetFileNameWithoutExtension(subName);
                    if (string.IsNullOrWhiteSpace(stem) || stem.Length < 2) continue;
                    string norm = NormalizeForSearch(stem);
                    if (!seenApps.Add(norm)) continue;

                    apps.Add(new LauncherEntry
                    {
                        Id = $"reg:{exePath}",
                        Name = stem,
                        Subtitle = kindApp,
                        TargetPath = exePath,
                        Kind = LauncherItemKind.App,
                        FallbackGlyph = "\uE71D",
                        IconCacheKey = exePath,
                        SearchKeywords = BuildKeywords(stem, exePath, null),
                    });
                }
                catch { }
            }
        }
        catch { }
    }

    private static bool IsJunkAppName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        return name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Kaldır", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Readme", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Release Notes", StringComparison.OrdinalIgnoreCase)
            || name.Contains("License", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Documentation", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Website", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsJunkParsingName(string parsing) =>
        parsing.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
        || parsing.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)
        || parsing.EndsWith(".url", StringComparison.OrdinalIgnoreCase)
        || parsing.EndsWith(".chm", StringComparison.OrdinalIgnoreCase)
        || parsing.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
        || parsing.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);

    private static bool IsPriorityPrewarmApp(string parsing, string name)
    {
        string p = parsing.ToLowerInvariant();
        string n = name.ToLowerInvariant();
        return p.Contains("immersivecontrolpanel")
            || p.Contains("windowscalculator")
            || p.Contains("microsoft.paint")
            || p.Contains("windowsnotepad")
            || p.Contains("windowsterminal")
            || p.Contains("windowsstore")
            || p.Contains("photos")
            || p.Contains("whatsapp")
            || p.Contains("spotify")
            || p.Contains("discord")
            || n.Contains("chrome")
            || n.Contains("edge")
            || n.Contains("code");
    }

    private static string BuildKeywords(string name, string? path, string? appsFolderId)
    {
        var sb = new StringBuilder(96);
        string normName = NormalizeForSearch(name);
        sb.Append(normName);

        string combined = $"{normName} {path} {appsFolderId}".ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(path))
        {
            sb.Append(' ').Append(NormalizeForSearch(Path.GetFileNameWithoutExtension(path)));
        }

        if (combined.Contains("immersivecontrolpanel") || combined.Contains("ayarlar") || combined.Contains("settings"))
            sb.Append(" settings ayarlar control panel sistem");
        if (combined.Contains("calculator") || combined.Contains("hesap"))
            sb.Append(" calc calculator hesap makinesi math");
        if (combined.Contains("paint"))
            sb.Append(" paint mspaint cizim draw");
        if (combined.Contains("notepad") || combined.Contains("not defteri"))
            sb.Append(" notepad not defteri txt text editor");
        if (combined.Contains("terminal") || combined.Contains("wt.exe"))
            sb.Append(" terminal wt cmd powershell console bash");
        if (combined.Contains("whatsapp"))
            sb.Append(" whatsapp wp message mesaj");
        if (combined.Contains("visual studio code") || combined.Contains("\\code.exe"))
            sb.Append(" vscode code vs visual studio");
        if (combined.Contains("photos") || combined.Contains("fotograf"))
            sb.Append(" photos fotograf resim image viewer");
        if (combined.Contains("windowsstore") || combined.Contains("microsoft store"))
            sb.Append(" store magaza microsoft app");
        if (combined.Contains("taskmgr") || combined.Contains("gorev yonetici"))
            sb.Append(" taskmgr task manager gorev yoneticisi cpu ram");
        if (combined.Contains("explorer"))
            sb.Append(" explorer files dosya gezgini folder");

        return sb.ToString();
    }

    private static BitmapSource? ExtractEntryIconSta(LauncherEntry entry)
    {
        // Stage 1: Official Windows 11 native icon via shell:AppsFolder + IShellItemImageFactory
        if (!string.IsNullOrEmpty(entry.AppsFolderId))
        {
            try
            {
                Guid iid = Win32Native.IID_IShellItemImageFactory;
                string parsing = entry.AppsFolderId.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                    ? entry.AppsFolderId
                    : $"shell:AppsFolder\\{entry.AppsFolderId}";
                if (Win32Native.SHCreateItemFromParsingName(parsing, IntPtr.Zero, ref iid, out object? obj) == 0
                    && obj is Win32Native.IShellItemImageFactory factory)
                {
                    try
                    {
                        var bmp = ExtractFromImageFactory(factory, 48);
                        if (bmp != null) return bmp;
                    }
                    finally
                    {
                        if (Marshal.IsComObject(factory)) Marshal.ReleaseComObject(factory);
                    }
                }
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(entry.TargetPath))
        {
            string resolved = ResolveExecutablePath(entry.TargetPath);

            // Stage 2: Direct IShellItemImageFactory on real files/folders/exes/shortcuts (best quality for PDFs, docs, etc.)
            if (File.Exists(resolved) || Directory.Exists(resolved))
            {
                try
                {
                    Guid iid = Win32Native.IID_IShellItemImageFactory;
                    if (Win32Native.SHCreateItemFromParsingName(resolved, IntPtr.Zero, ref iid, out object? obj) == 0
                        && obj is Win32Native.IShellItemImageFactory factory)
                    {
                        try
                        {
                            var bmp = ExtractFromImageFactory(factory, 64);
                            if (bmp != null) return bmp;
                        }
                        finally
                        {
                            if (Marshal.IsComObject(factory)) Marshal.ReleaseComObject(factory);
                        }
                    }
                }
                catch { }

                // Stage 3: Clean 48px system shell icon via shared IImageList (zero .lnk arrow overlay!)
                try
                {
                    IntPtr idxRes = Win32Native.SHGetFileInfo(
                        resolved,
                        0,
                        out var shfiIdx,
                        (uint)Marshal.SizeOf<Win32Native.SHFILEINFO>(),
                        Win32Native.SHGFI_SYSICONINDEX);

                    if (idxRes != IntPtr.Zero)
                    {
                        var bmp = TryExtractCleanSystemIcon(shfiIdx.iIcon);
                        if (bmp != null) return bmp;
                    }

                    IntPtr ok = Win32Native.SHGetFileInfo(
                        resolved,
                        0,
                        out var shfi,
                        (uint)Marshal.SizeOf<Win32Native.SHFILEINFO>(),
                        Win32Native.SHGFI_ICON | Win32Native.SHGFI_LARGEICON);

                    if (ok != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
                    {
                        try
                        {
                            var bmp = Imaging.CreateBitmapSourceFromHIcon(
                                shfi.hIcon,
                                Int32Rect.Empty,
                                BitmapSizeOptions.FromEmptyOptions());
                            bmp.Freeze();
                            return bmp;
                        }
                        finally
                        {
                            Win32Native.DestroyIcon(shfi.hIcon);
                        }
                    }
                }
                catch { }
            }

            // Stage 4: Guaranteed Windows file-type icon fallback via SHGFI_USEFILEATTRIBUTES
            if (entry.Kind == LauncherItemKind.File)
            {
                string ext = Path.GetExtension(entry.TargetPath);
                if (!string.IsNullOrEmpty(ext))
                {
                    var extBmp = ExtractFileExtensionIcon(ext);
                    if (extBmp != null) return extBmp;
                }
            }
        }

        return null;
    }

    private static BitmapSource? ExtractFileExtensionIcon(string extension)
    {
        try
        {
            IntPtr ok = Win32Native.SHGetFileInfo(
                extension,
                Win32Native.FILE_ATTRIBUTE_NORMAL,
                out var shfi,
                (uint)Marshal.SizeOf<Win32Native.SHFILEINFO>(),
                Win32Native.SHGFI_USEFILEATTRIBUTES | Win32Native.SHGFI_ICON | Win32Native.SHGFI_LARGEICON);

            if (ok != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
            {
                try
                {
                    var bmp = Imaging.CreateBitmapSourceFromHIcon(
                        shfi.hIcon,
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromEmptyOptions());
                    bmp.Freeze();
                    return bmp;
                }
                finally
                {
                    Win32Native.DestroyIcon(shfi.hIcon);
                }
            }
        }
        catch { }
        return null;
    }

    private static BitmapSource? ExtractFromImageFactory(Win32Native.IShellItemImageFactory factory, int size)
    {
        var sz = new Win32Native.PSIZE { x = size, y = size };
        int hr = factory.GetImage(sz, Win32Native.SIIGBF_ICONONLY | Win32Native.SIIGBF_RESIZETOFIT, out IntPtr hBmp);
        if (hr != 0 || hBmp == IntPtr.Zero)
        {
            hr = factory.GetImage(sz, Win32Native.SIIGBF_RESIZETOFIT | Win32Native.SIIGBF_BIGGERSIZEOK, out hBmp);
        }
        if (hr != 0 || hBmp == IntPtr.Zero) return null;

        try
        {
            var source = Imaging.CreateBitmapSourceFromHBitmap(
                hBmp,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            Win32Native.DeleteObject(hBmp);
        }
    }

    private static List<LauncherEntry> BuildSettingsAndCommands()
    {
        string kindSetting = Loc.T("launcher.kind.setting");
        string kindCommand = Loc.T("launcher.kind.command");
        return new List<LauncherEntry>
        {
            new() { Id = "cmd:settings", Name = Loc.T("topbar.sertachUISettingsTooltip"), Subtitle = kindCommand, TargetPath = "cmd:settings", CommandKey = "settings", Kind = LauncherItemKind.Command, FallbackGlyph = "\uE713", SearchKeywords = "sertach settings ayarlar" },
            new() { Id = "cmd:widgets", Name = Loc.T("widgetLib.modalTitle"), Subtitle = kindCommand, TargetPath = "cmd:widgets", CommandKey = "widgets", Kind = LauncherItemKind.Command, FallbackGlyph = "\uE74C", SearchKeywords = "widget gallery kutuphane" },
            new() { Id = "cmd:toggleTheme", Name = Loc.T("launcher.cmd.toggleTheme"), Subtitle = kindCommand, TargetPath = "cmd:toggleTheme", CommandKey = "toggleTheme", Kind = LauncherItemKind.Command, FallbackGlyph = "\uE793", SearchKeywords = "theme tema dark light koyu acik" },
            new() { Id = "cmd:lock", Name = Loc.T("launcher.power.lock"), Subtitle = kindCommand, TargetPath = "cmd:lock", CommandKey = "lock", Kind = LauncherItemKind.Command, FallbackGlyph = "\uE72E", SearchKeywords = "lock kilitle" },
            new() { Id = "cmd:sleep", Name = Loc.T("launcher.power.sleep"), Subtitle = kindCommand, TargetPath = "cmd:sleep", CommandKey = "sleep", Kind = LauncherItemKind.Command, FallbackGlyph = "\uE708", SearchKeywords = "sleep uyku" },

            new() { Id = "set:display", Name = Loc.T("flyout.searchItemDisplaySettings"), Subtitle = kindSetting, TargetPath = "ms-settings:display", Kind = LauncherItemKind.Setting, FallbackGlyph = "\uE7F4", SearchKeywords = "display screen ekran cozunurluk" },
            new() { Id = "set:wifi", Name = Loc.T("flyout.searchItemWifiSettings"), Subtitle = kindSetting, TargetPath = "ms-settings:network-wifi", Kind = LauncherItemKind.Setting, FallbackGlyph = "\uE701", SearchKeywords = "wifi network internet ag" },
            new() { Id = "set:bt", Name = Loc.T("flyout.searchItemBluetooth"), Subtitle = kindSetting, TargetPath = "ms-settings:bluetooth", Kind = LauncherItemKind.Setting, FallbackGlyph = "\uE702", SearchKeywords = "bluetooth cihaz devices" },
            new() { Id = "set:sound", Name = Loc.T("flyout.searchItemSoundSettings"), Subtitle = kindSetting, TargetPath = "ms-settings:sound", Kind = LauncherItemKind.Setting, FallbackGlyph = "\uE767", SearchKeywords = "sound audio volume ses" },
            new() { Id = "set:power", Name = Loc.T("flyout.searchItemPowerSettings"), Subtitle = kindSetting, TargetPath = "ms-settings:powersleep", Kind = LauncherItemKind.Setting, FallbackGlyph = "\uE83F", SearchKeywords = "power battery guc pil" },
            new() { Id = "set:pers", Name = Loc.T("flyout.searchItemPersonalization"), Subtitle = kindSetting, TargetPath = "ms-settings:personalization", Kind = LauncherItemKind.Setting, FallbackGlyph = "\uE771", SearchKeywords = "personalization wallpaper kisisellestirme duvar" },
            new() { Id = "set:apps", Name = Loc.T("launcher.action.uninstall"), Subtitle = kindSetting, TargetPath = "ms-settings:appsfeatures", Kind = LauncherItemKind.Setting, FallbackGlyph = "\uE74D", SearchKeywords = "uninstall apps kaldir uygulamalar" },
            new() { Id = "set:storage", Name = Loc.T("launcher.set.storage"), Subtitle = kindSetting, TargetPath = "ms-settings:storagesense", Kind = LauncherItemKind.Setting, FallbackGlyph = "\uEDA2", SearchKeywords = "storage disk depolama" },
        };
    }

    private static List<LauncherEntry> BuildFilesAndFoldersIndex()
    {
        var results = new List<LauncherEntry>(200);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        (string Path, string Label)[] roots =
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Loc.T("system.desktop")),
            (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Loc.T("launcher.kind.documents")),
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), Loc.T("launcher.kind.downloads")),
        };

        foreach (var (root, label) in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            try
            {
                foreach (string entryPath in Directory.EnumerateFileSystemEntries(root))
                {
                    if (results.Count >= 300) return results;
                    string rawName = Path.GetFileName(entryPath);
                    if (string.IsNullOrWhiteSpace(rawName)
                        || rawName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
                        || rawName.StartsWith('.'))
                    {
                        continue;
                    }

                    bool isDir = Directory.Exists(entryPath);
                    if (!seen.Add(entryPath)) continue;

                    DateTime lastWrite = DateTime.MinValue;
                    try
                    {
                        lastWrite = isDir ? Directory.GetLastWriteTimeUtc(entryPath) : File.GetLastWriteTimeUtc(entryPath);
                    }
                    catch { }

                    results.Add(new LauncherEntry
                    {
                        Id = $"fs:{entryPath}",
                        Name = rawName,
                        Subtitle = label,
                        TargetPath = entryPath,
                        Kind = isDir ? LauncherItemKind.Folder : LauncherItemKind.File,
                        FallbackGlyph = isDir ? "\uE8B7" : "\uE7C3",
                        IconCacheKey = entryPath,
                        LastUsedUtc = lastWrite,
                    });
                }
            }
            catch { }
        }

        return results;
    }

    private static List<LauncherEntry> BuildRecentItemsIndex(List<LauncherEntry> indexedFiles)
    {
        var list = new List<LauncherEntry>(18);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string recentSub = Loc.T("launcher.openedRecently");
        string downloadsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (Directory.Exists(downloadsDir))
        {
            var name = Path.GetFileName(downloadsDir);
            if (seen.Add(name))
            {
                list.Add(new LauncherEntry
                {
                    Id = $"recent:{downloadsDir}",
                    Name = Loc.T("launcher.kind.downloads"),
                    Subtitle = recentSub,
                    TargetPath = downloadsDir,
                    Kind = LauncherItemKind.Folder,
                    FallbackGlyph = "\uE896",
                    IconCacheKey = downloadsDir,
                });
            }
        }

        foreach (var file in indexedFiles.OrderByDescending(f => f.LastUsedUtc))
        {
            if (list.Count >= 18) break;
            if (!seen.Add(file.Name)) continue;
            list.Add(new LauncherEntry
            {
                Id = $"recent:{file.TargetPath}",
                Name = file.Name,
                Subtitle = recentSub,
                TargetPath = file.TargetPath,
                Kind = file.Kind,
                FallbackGlyph = file.FallbackGlyph,
                IconCacheKey = file.IconCacheKey,
                LastUsedUtc = file.LastUsedUtc,
            });
        }

        return list;
    }

    public static string NormalizeForSearch(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        string s = text.Replace('ı', 'i').Replace('İ', 'i').Replace('I', 'i')
                       .Replace('ğ', 'g').Replace('Ğ', 'g')
                       .Replace('ü', 'u').Replace('Ü', 'u')
                       .Replace('ş', 's').Replace('Ş', 's')
                       .Replace('ö', 'o').Replace('Ö', 'o')
                       .Replace('ç', 'c').Replace('Ç', 'c')
                       .ToLowerInvariant();

        string decomposed = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (char ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(ch);
            }
        }
        return sb.ToString();
    }

    private static int ComputeMatchScore(LauncherEntry entry, string normQuery)
    {
        string normName = NormalizeForSearch(entry.Name);
        if (string.IsNullOrEmpty(normName)) return 0;

        int brevityBonus = Math.Max(0, 30 - normName.Length);

        if (normName == normQuery) return 550;
        if (normName.StartsWith(normQuery, StringComparison.Ordinal)) return 360 + brevityBonus;

        int idx = normName.IndexOf(normQuery, StringComparison.Ordinal);
        if (idx > 0)
        {
            char before = normName[idx - 1];
            if (before is ' ' or '-' or '_' or '.' or '(') return 250 + brevityBonus;
            return 150 + brevityBonus;
        }

        // Acronym / initials match (e.g. "vsc" -> "Visual Studio Code", "hm" -> "Hesap Makinesi")
        if (normQuery.Length >= 2)
        {
            var words = normName.Split(new[] { ' ', '-', '_', '.' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length >= normQuery.Length)
            {
                var acSb = new StringBuilder(words.Length);
                foreach (var w in words) acSb.Append(w[0]);
                string acronym = acSb.ToString();
                if (acronym.StartsWith(normQuery, StringComparison.Ordinal)) return 210 + brevityBonus;
            }
        }

        // Keyword / bilingual alias match (e.g. "calc" -> "Hesap Makinesi", "settings" -> "Ayarlar")
        if (!string.IsNullOrEmpty(entry.SearchKeywords))
        {
            string kw = entry.SearchKeywords;
            int kwIdx = kw.IndexOf(normQuery, StringComparison.Ordinal);
            if (kwIdx == 0 || (kwIdx > 0 && kw[kwIdx - 1] == ' ')) return 230 + brevityBonus;
            if (kwIdx > 0) return 90;
        }

        // Ordered fuzzy subsequence match across name
        if (normQuery.Length >= 2)
        {
            int qi = 0;
            int totalGap = 0;
            int lastMatch = -1;
            for (int ni = 0; ni < normName.Length && qi < normQuery.Length; ni++)
            {
                if (normName[ni] == normQuery[qi])
                {
                    if (lastMatch >= 0) totalGap += (ni - lastMatch - 1);
                    lastMatch = ni;
                    qi++;
                }
            }
            if (qi == normQuery.Length && (double)totalGap / normQuery.Length <= 3.0)
            {
                return Math.Max(40, 95 - totalGap * 6);
            }
        }

        string normSub = NormalizeForSearch(entry.Subtitle);
        if (normSub.Contains(normQuery, StringComparison.Ordinal)) return 45;

        return 0;
    }

    private static BitmapSource? TryExtractCleanSystemIcon(int iconIndex)
    {
        Guid iid = typeof(Win32Native.IImageList).GUID;
        if (Win32Native.SHGetImageList(Win32Native.SHIL_EXTRALARGE, ref iid, out var imageList) != 0 || imageList == null)
        {
            return null;
        }

        IntPtr hIcon = IntPtr.Zero;
        try
        {
            if (imageList.GetIcon(iconIndex, Win32Native.ILD_TRANSPARENT, out hIcon) != 0 || hIcon == IntPtr.Zero)
            {
                return null;
            }

            var bmp = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bmp.Freeze();
            return bmp;
        }
        finally
        {
            if (hIcon != IntPtr.Zero) Win32Native.DestroyIcon(hIcon);
            // Do NOT call Marshal.ReleaseComObject on the process-shared SHGetImageList singleton!
        }
    }

    public static string ResolveExecutablePath(string target)
    {
        if (string.IsNullOrWhiteSpace(target) || target.StartsWith("ms-", StringComparison.OrdinalIgnoreCase) || target.StartsWith("cmd:", StringComparison.OrdinalIgnoreCase))
        {
            return target;
        }
        if (Path.IsPathRooted(target)) return target;

        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string inWin = Path.Combine(winDir, target);
        if (File.Exists(inWin)) return inWin;

        string inSys32 = Path.Combine(Environment.SystemDirectory, target);
        if (File.Exists(inSys32)) return inSys32;

        return target;
    }

    public static bool TryEvaluateMath(string input, out string formattedResult)
    {
        formattedResult = string.Empty;
        string expr = input.Trim().Replace('×', '*').Replace('÷', '/').Replace(',', '.');
        if (expr.Length < 3 || expr.Length > 64) return false;

        bool hasDigit = false;
        bool hasOp = false;
        foreach (char c in expr)
        {
            if (char.IsDigit(c)) hasDigit = true;
            else if (c is '+' or '-' or '*' or '/' or '%') hasOp = true;
            else if (c is '(' or ')' or '.' or ' ') continue;
            else return false;
        }
        if (!hasDigit || !hasOp) return false;

        try
        {
            var parser = new MathParser(expr);
            double value = parser.ParseExpression();
            if (parser.HasRemaining || double.IsNaN(value) || double.IsInfinity(value)) return false;

            formattedResult = Math.Abs(value - Math.Round(value)) < 1e-10 && Math.Abs(value) < 1e15
                ? ((long)Math.Round(value)).ToString("N0", Loc.Culture)
                : value.ToString("0.######", Loc.Culture);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private sealed class MathParser
    {
        private readonly string _s;
        private int _pos;

        public MathParser(string s) => _s = s;
        public bool HasRemaining { get { SkipWs(); return _pos < _s.Length; } }

        private void SkipWs() { while (_pos < _s.Length && _s[_pos] == ' ') _pos++; }

        public double ParseExpression()
        {
            double left = ParseTerm();
            while (true)
            {
                SkipWs();
                if (_pos < _s.Length && _s[_pos] == '+') { _pos++; left += ParseTerm(); }
                else if (_pos < _s.Length && _s[_pos] == '-') { _pos++; left -= ParseTerm(); }
                else return left;
            }
        }

        private double ParseTerm()
        {
            double left = ParseUnary();
            while (true)
            {
                SkipWs();
                if (_pos < _s.Length && _s[_pos] == '*') { _pos++; left *= ParseUnary(); }
                else if (_pos < _s.Length && _s[_pos] == '/')
                {
                    _pos++;
                    double right = ParseUnary();
                    if (Math.Abs(right) < 1e-15) throw new DivideByZeroException();
                    left /= right;
                }
                else if (_pos < _s.Length && _s[_pos] == '%') { _pos++; left %= ParseUnary(); }
                else return left;
            }
        }

        private double ParseUnary()
        {
            SkipWs();
            if (_pos < _s.Length && _s[_pos] == '-') { _pos++; return -ParseUnary(); }
            if (_pos < _s.Length && _s[_pos] == '+') { _pos++; return ParseUnary(); }
            return ParsePrimary();
        }

        private double ParsePrimary()
        {
            SkipWs();
            if (_pos < _s.Length && _s[_pos] == '(')
            {
                _pos++;
                double v = ParseExpression();
                SkipWs();
                if (_pos >= _s.Length || _s[_pos] != ')') throw new FormatException();
                _pos++;
                return v;
            }

            int start = _pos;
            while (_pos < _s.Length && (char.IsDigit(_s[_pos]) || _s[_pos] == '.')) _pos++;
            if (_pos == start) throw new FormatException();
            return double.Parse(_s.AsSpan(start, _pos - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }
}
