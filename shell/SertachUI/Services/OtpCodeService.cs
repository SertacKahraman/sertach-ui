using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.Win32;
using SertachUI.Native;
using Interop.UIAutomationClient;

namespace SertachUI.Services;

internal sealed record OtpDetectedEvent(string Code, string SourceLabel, DateTime DetectedUtc);

/// <summary>
/// 100% event-driven OTP / 2FA verification code detector for Dynamic Island.
/// Watches Windows 11 notification toast popups via a single out-of-context WinEventHook
/// (ShellExperienceHost / ShellHost CoreWindow) and intercepts verification texts copied to clipboard.
/// Zero polling timers, 0% idle CPU.
/// </summary>
internal sealed class OtpCodeService : IDisposable
{
    private const int UiaControlTypePropertyId = 30003;
    private const int UiaTextControlTypeId = 30020;

    private static readonly Regex KeywordRegex = new(
        @"(?i)(?:\b(?:code|codes|kod|kodu|kodun|kodunuz|doğrulama|dogrulama|giriş|giris|onay|şifre|sifre|otp|2fa|pin|verify|verification|login|log\s*in|sign[\s-]?in|passcode|security|auth|authenticator|steam\s+guard|one[\s-]?time|bestätigung|verifizierung|código|codigo|verificación|verificacion|vérification|код|подтвержд\w*)\b|tek\s+kullanımlık|認証|確認コード|验证码|رمز|تحقق)",
        RegexOptions.Compiled);

    private static readonly Regex CodeRegex = new(
        @"(?<![+\d\.\-:/])\b(\d{3}[\s\-]\d{3}|\d{4,8})\b(?!(?:\.(?=\d)|[\d\-:/%₺$€£]))",
        RegexOptions.Compiled);

    private static readonly Regex PrefixedNumericCodeRegex = new(
        @"(?<![A-Za-z0-9+\.\-:/@])\b[A-Z]{1,3}-(\d{4,8})\b(?!(?:\.(?=\d)|[\d\-:/%₺$€£]))",
        RegexOptions.Compiled);

    private static readonly Regex AlphanumericCodeRegex = new(
        @"(?<![A-Za-z0-9+\.\-:/@])\b([A-Z0-9]{3,4}-[A-Z0-9]{3,4}|[A-Z0-9]{5,8})\b(?!(?:\.(?=\d)|[A-Za-z0-9\-:/%₺$€£@]))",
        RegexOptions.Compiled);

    private static readonly HashSet<string> AlphanumericNoiseTokens = new(StringComparer.Ordinal)
    {
        "WIN10", "WIN11", "SHA256", "SHA512", "BASE64", "OAUTH2", "COVID19",
        "TLS12", "TLS13", "HTML5", "UTF16", "UTF32", "HTTP2", "HTTP3",
        "ARM64", "AMD64", "NET10", "DOTNET8", "DOTNET9", "DOTNET10",
        "ES2024", "ES2025", "ES2026",
    };

    private static readonly Regex YearPrefixRegex = new(
        @"(?i)(?::|is|kod\w*|code|otp|pin|passcode)\s*$",
        RegexOptions.Compiled);

    private static readonly Regex ToastXmlRegex = new(
        @"<toast\b[^>]{0,600}>.*?</toast>",
        RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static readonly Regex FallbackTextTagRegex = new(
        @"<text\b[^>]*>(.*?)</text>",
        RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static readonly string[] KnownServices =
    {
        "GitHub", "Google", "Gmail", "Microsoft", "Apple", "Amazon", "Discord",
        "Steam", "Instagram", "Facebook", "Meta", "WhatsApp", "Telegram", "X",
        "Twitter", "LinkedIn", "Slack", "Notion", "OpenAI", "ChatGPT", "Claude",
        "Anthropic", "GitLab", "PayPal", "Stripe", "Binance", "Coinbase", "Epic",
        "Ubisoft", "NVIDIA", "Adobe", "Spotify", "Netflix", "Dropbox", "Cloudflare",
        "Vercel", "Supabase", "e-Devlet", "Papara", "Garanti", "Akbank", "İş Bankası",
        "Ziraat", "Yapı Kredi", "Enpara", "QNB", "Trendyol", "Hepsiburada",
    };

    private readonly Dispatcher _dispatcher;
    private readonly Win32Native.WinEventDelegate _winEventProc;
    private readonly ConcurrentDictionary<uint, bool> _shellPidCache = new();
    private readonly ConcurrentDictionary<IntPtr, DateTime> _recentHwnds = new();

    private IntPtr _winEventHook = IntPtr.Zero;
    private FileSystemWatcher? _wpnWatcher;
    private System.Threading.Timer? _wpnDebounceTimer;
    private ManualResetEvent? _regStopEvent;
    private Thread? _regWatchThread;
    private readonly object _wpnLock = new();
    private readonly object _dedupLock = new();
    private readonly HashSet<string> _seenToastSigs = new(StringComparer.Ordinal);
    private readonly Queue<string> _seenToastOrder = new();
    private const int MaxSeenToastSigs = 512;
    private long _lastWalOffset;
    private uint _lastWalSalt1;
    private uint _lastWalSalt2;
    private string _wpnWalPath = string.Empty;
    private bool _enabled;
    private bool _disposed;
    private string _lastCode = string.Empty;
    private DateTime _lastDetectedUtc = DateTime.MinValue;
    private string _selfCopiedCode = string.Empty;
    private DateTime _selfCopiedUtc = DateTime.MinValue;
    private string _lastToastKey = string.Empty;
    private DateTime _lastToastUtc = DateTime.MinValue;

    public event Action<OtpDetectedEvent>? OtpDetected;
    public event Action<string, string, string>? ToastCaptured;

    public OtpCodeService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _winEventProc = OnWinEvent;
    }

    public void Start(bool enabled)
    {
        if (_disposed) return;
        _enabled = enabled;
        // Keep the single WinEventHook alive so Notification Center captures Windows toasts
        // even when the OTP popup toggle is off (0% idle CPU).
        EnsureHook();
    }

    public void SetEnabled(bool enabled)
    {
        if (_disposed) return;
        _enabled = enabled;
        EnsureHook();
    }

    public void MarkSelfCopiedCode(string code)
    {
        _selfCopiedCode = (code ?? string.Empty).Trim();
        _selfCopiedUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// Returns true if the clipboard text was handled as a Login Code (or was just self-copied
    /// by clicking the Copy button on an active OTP card) so the generic clipboard HUD is suppressed.
    /// </summary>
    public bool TryHandleClipboardText(string rawText)
    {
        string trimmed = (rawText ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed)) return false;

        if (!string.IsNullOrEmpty(_selfCopiedCode)
            && string.Equals(trimmed, _selfCopiedCode, StringComparison.Ordinal)
            && (DateTime.UtcNow - _selfCopiedUtc).TotalSeconds < 4.0)
        {
            return true;
        }

        if (!_enabled || _disposed) return false;

        if (TryExtractOtp(trimmed, null, out string code, out string sourceLabel, requireKeyword: true))
        {
            EmitDetectedIfFresh(code, sourceLabel);
            return true;
        }

        return false;
    }

    private void EnsureHook()
    {
        if (_disposed) return;
        if (_winEventHook == IntPtr.Zero)
        {
            _winEventHook = Win32Native.SetWinEventHook(
                Win32Native.EVENT_OBJECT_SHOW,
                Win32Native.EVENT_OBJECT_SHOW,
                IntPtr.Zero,
                _winEventProc,
                0,
                0,
                Win32Native.WINEVENT_OUTOFCONTEXT);
            ShellLogger.Info($"OtpCodeService started (hook={_winEventHook != IntPtr.Zero}, 0 idle CPU).");
        }
        EnsureWpnWatcher();
    }

    private void EnsureWpnWatcher()
    {
        if (_wpnWatcher != null || _disposed) return;
        try
        {
            string wpnDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Windows", "Notifications");
            if (!Directory.Exists(wpnDir)) return;

            _wpnWalPath = Path.Combine(wpnDir, "wpndatabase.db-wal");
            _wpnDebounceTimer = new System.Threading.Timer(
                _ => ScanWpnWal(seedOnly: false),
                null,
                Timeout.Infinite,
                Timeout.Infinite);

            var watcher = new FileSystemWatcher(wpnDir, "wpndatabase.db*")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
                IncludeSubdirectories = false,
            };
            FileSystemEventHandler handler = (_, _) =>
            {
                if (_disposed) return;
                try { _wpnDebounceTimer?.Change(80, Timeout.Infinite); } catch { }
            };
            watcher.Changed += handler;
            watcher.Created += handler;
            _wpnWatcher = watcher;

            _regStopEvent = new ManualResetEvent(false);
            _regWatchThread = new Thread(RunWpnWatcherLoop)
            {
                IsBackground = true,
                Name = "SertachUI-WpnRegWatch",
            };
            _regWatchThread.Start();
            ShellLogger.Info("OtpCodeService WPN WAL + Registry watcher started (0 idle CPU).");
        }
        catch (Exception ex)
        {
            ShellLogger.Error("OtpCodeService EnsureWpnWatcher failed", ex);
        }
    }

    private void RunWpnWatcherLoop()
    {
        // Seed baseline synchronously before enabling any live triggers so historical toasts never fire.
        ScanWpnWal(seedOnly: true);

        if (_disposed) return;
        try
        {
            if (_wpnWatcher != null) _wpnWatcher.EnableRaisingEvents = true;
        }
        catch { }

        ManualResetEvent? stopEvent = _regStopEvent;
        if (stopEvent == null) return;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings");
            if (key == null) return;

            using var changeEvent = new AutoResetEvent(false);
            WaitHandle[] handles = { stopEvent, changeEvent };

            while (!_disposed)
            {
                int rc = Win32Native.RegNotifyChangeKeyValue(
                    key.Handle.DangerousGetHandle(),
                    true,
                    Win32Native.REG_NOTIFY_CHANGE_NAME | Win32Native.REG_NOTIFY_CHANGE_LAST_SET,
                    changeEvent.SafeWaitHandle.DangerousGetHandle(),
                    true);
                if (rc != 0) break;

                int signaled = WaitHandle.WaitAny(handles);
                if (signaled == 0 || _disposed) break;

                try { _wpnDebounceTimer?.Change(60, Timeout.Infinite); } catch { }
            }
        }
        catch (Exception ex)
        {
            if (!_disposed) ShellLogger.Error("OtpCodeService RunWpnWatcherLoop failed", ex);
        }
    }

    private void ScanWpnWal(bool seedOnly)
    {
        if (_disposed || string.IsNullOrEmpty(_wpnWalPath)) return;

        List<string[]>? newToasts = null;
        lock (_wpnLock)
        {
            if (_disposed || !File.Exists(_wpnWalPath)) return;
            try
            {
                using var fs = new FileStream(_wpnWalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length < 32) return;

                Span<byte> hdr = stackalloc byte[32];
                if (fs.Read(hdr) < 32) return;

                uint magic = BinaryPrimitives.ReadUInt32BigEndian(hdr[..4]);
                if (magic is not (0x377F0682u or 0x377F0683u)) return;

                int pageSize = (int)BinaryPrimitives.ReadUInt32BigEndian(hdr[8..12]);
                if (pageSize is < 512 or > 65536) return;

                uint salt1 = BinaryPrimitives.ReadUInt32BigEndian(hdr[16..20]);
                uint salt2 = BinaryPrimitives.ReadUInt32BigEndian(hdr[20..24]);
                int frameStride = 24 + pageSize;

                if (salt1 != _lastWalSalt1 || salt2 != _lastWalSalt2 || fs.Length < _lastWalOffset || _lastWalOffset < 32)
                {
                    _lastWalOffset = 32;
                    _lastWalSalt1 = salt1;
                    _lastWalSalt2 = salt2;
                }

                long pos = _lastWalOffset;
                if (pos + frameStride > fs.Length) return;

                byte[] frameBuf = new byte[frameStride];
                fs.Position = pos;
                while (pos + frameStride <= fs.Length)
                {
                    int read = 0;
                    while (read < frameStride)
                    {
                        int n = fs.Read(frameBuf, read, frameStride - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    if (read < frameStride) break;

                    uint frameSalt1 = BinaryPrimitives.ReadUInt32BigEndian(frameBuf.AsSpan(8, 4));
                    uint frameSalt2 = BinaryPrimitives.ReadUInt32BigEndian(frameBuf.AsSpan(12, 4));
                    if (frameSalt1 != salt1 || frameSalt2 != salt2) break;

                    pos += frameStride;
                    _lastWalOffset = pos;

                    string payload = Encoding.UTF8.GetString(frameBuf, 24, pageSize);
                    if (!payload.Contains("<toast", StringComparison.OrdinalIgnoreCase)) continue;

                    foreach (Match m in ToastXmlRegex.Matches(payload))
                    {
                        string[] lines = ExtractToastLines(m.Value);
                        if (lines.Length == 0) continue;

                        string sig = string.Join("\n", lines);
                        bool isNew = RememberToastSignature(sig);
                        if (!seedOnly && isNew)
                        {
                            newToasts ??= new List<string[]>();
                            newToasts.Add(lines);
                        }
                    }
                }
            }
            catch
            {
                // Transient SQLite checkpoint/replace; next FileSystemWatcher event retries cleanly.
            }
        }

        if (newToasts == null) return;
        foreach (string[] lines in newToasts)
        {
            ProcessCapturedLines(lines);
        }
    }

    private bool RememberToastSignature(string sig)
    {
        if (!_seenToastSigs.Add(sig)) return false;
        _seenToastOrder.Enqueue(sig);
        while (_seenToastOrder.Count > MaxSeenToastSigs)
        {
            string oldest = _seenToastOrder.Dequeue();
            _seenToastSigs.Remove(oldest);
        }
        return true;
    }

    private static string[] ExtractToastLines(string xml)
    {
        var result = new List<string>(4);
        try
        {
            var doc = XDocument.Parse(xml, LoadOptions.None);
            foreach (var hdr in doc.Descendants().Where(e => e.Name.LocalName.Equals("header", StringComparison.OrdinalIgnoreCase)))
            {
                string? title = hdr.Attribute("title")?.Value?.Trim();
                if (!string.IsNullOrEmpty(title)) result.Add(title);
            }
            foreach (var txt in doc.Descendants().Where(e => e.Name.LocalName.Equals("text", StringComparison.OrdinalIgnoreCase)))
            {
                string val = (txt.Value ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(val)) result.Add(val);
            }
            if (result.Count > 0) return result.ToArray();
        }
        catch
        {
            // Fall through to regex extraction for truncated/unescaped fragments.
        }

        foreach (Match tm in FallbackTextTagRegex.Matches(xml))
        {
            string val = WebUtility.HtmlDecode(tm.Groups[1].Value).Trim();
            if (!string.IsNullOrEmpty(val)) result.Add(val);
        }
        return result.ToArray();
    }

    private void StopHook()
    {
        if (_winEventHook == IntPtr.Zero) return;
        Win32Native.UnhookWinEvent(_winEventHook);
        _winEventHook = IntPtr.Zero;
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed || hwnd == IntPtr.Zero || idObject != 0 || idChild != 0) return;

        var classBuf = new StringBuilder(64);
        int len = Win32Native.GetClassName(hwnd, classBuf, classBuf.Capacity);
        if (len <= 0 || !string.Equals(classBuf.ToString(), "Windows.UI.Core.CoreWindow", StringComparison.Ordinal))
        {
            return;
        }

        Win32Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || !IsNotificationHostProcess(pid)) return;

        DateTime now = DateTime.UtcNow;
        if (_recentHwnds.TryGetValue(hwnd, out var prev) && (now - prev).TotalMilliseconds < 400)
        {
            return;
        }
        _recentHwnds[hwnd] = now;
        if (_recentHwnds.Count > 32)
        {
            foreach (var kv in _recentHwnds)
            {
                if ((now - kv.Value).TotalSeconds > 10) _recentHwnds.TryRemove(kv.Key, out _);
            }
        }

        _ = Task.Run(() => InspectToastWindowAsync(hwnd));
    }

    private bool IsNotificationHostProcess(uint pid)
    {
        if (_shellPidCache.TryGetValue(pid, out bool cached)) return cached;

        bool isHost = false;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            string name = proc.ProcessName;
            isHost = name.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase)
                || name.Equals("ShellHost", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            isHost = false;
        }

        if (_shellPidCache.Count > 64) _shellPidCache.Clear();
        _shellPidCache[pid] = isHost;
        return isHost;
    }

    private async Task InspectToastWindowAsync(IntPtr hwnd)
    {
        if (_disposed) return;

        string? combined = ReadToastTexts(hwnd);
        if (string.IsNullOrWhiteSpace(combined))
        {
            await Task.Delay(180).ConfigureAwait(false);
            if (_disposed) return;
            combined = ReadToastTexts(hwnd);
        }

        if (string.IsNullOrWhiteSpace(combined)) return;

        string[] lines = combined.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        ProcessCapturedLines(lines);
    }

    private void ProcessCapturedLines(string[] lines)
    {
        if (_disposed || lines.Length == 0) return;

        string combined = string.Join("\n", lines);
        string? appHint = lines[0].Length <= 32 ? lines[0] : null;

        string appName = lines[0].Length <= 40 ? lines[0] : string.Empty;
        string title = lines.Length > 1 ? lines[1] : lines[0];
        string body = lines.Length > 2 ? string.Join(" ", lines.Skip(2)) : string.Empty;
        bool trivial = title.Equals("Notification", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Bildirim", StringComparison.OrdinalIgnoreCase);

        if (!trivial && !string.IsNullOrWhiteSpace(title))
        {
            string key = $"{appName}|{title}|{body}";
            DateTime now = DateTime.UtcNow;
            bool shouldEmit;
            lock (_dedupLock)
            {
                shouldEmit = !string.Equals(_lastToastKey, key, StringComparison.Ordinal) || (now - _lastToastUtc).TotalSeconds >= 3.0;
                if (shouldEmit)
                {
                    _lastToastKey = key;
                    _lastToastUtc = now;
                }
            }
            if (shouldEmit)
            {
                _ = _dispatcher.BeginInvoke(() =>
                {
                    if (!_disposed) ToastCaptured?.Invoke(appName, title, body);
                });
            }
        }

        if (_enabled && TryExtractOtp(combined, appHint, out string code, out string sourceLabel, requireKeyword: true))
        {
            EmitDetectedIfFresh(code, sourceLabel);
        }
    }

    private static string? ReadToastTexts(IntPtr hwnd)
    {
        CUIAutomation? automation = null;
        IUIAutomationElement? root = null;
        IUIAutomationCondition? cond = null;
        IUIAutomationElementArray? items = null;

        try
        {
            automation = new CUIAutomation();
            root = automation.ElementFromHandle(hwnd);
            if (root == null) return null;

            cond = automation.CreatePropertyCondition(UiaControlTypePropertyId, UiaTextControlTypeId);
            items = root.FindAll(TreeScope.TreeScope_Descendants, cond);
            if (items == null || items.Length == 0) return null;

            var sb = new StringBuilder();
            int count = Math.Min(items.Length, 16);
            for (int i = 0; i < count; i++)
            {
                IUIAutomationElement? el = items.GetElement(i);
                if (el == null) continue;
                try
                {
                    string name = (el.CurrentName ?? string.Empty).Trim();
                    if (!string.IsNullOrEmpty(name))
                    {
                        if (sb.Length > 0) sb.Append('\n');
                        sb.Append(name);
                    }
                }
                finally
                {
                    if (Marshal.IsComObject(el)) Marshal.ReleaseComObject(el);
                }
            }
            return sb.ToString();
        }
        catch
        {
            return null;
        }
        finally
        {
            if (items != null && Marshal.IsComObject(items)) Marshal.ReleaseComObject(items);
            if (cond != null && Marshal.IsComObject(cond)) Marshal.ReleaseComObject(cond);
            if (root != null && Marshal.IsComObject(root)) Marshal.ReleaseComObject(root);
            if (automation != null && Marshal.IsComObject(automation)) Marshal.ReleaseComObject(automation);
        }
    }

    private void EmitDetectedIfFresh(string code, string sourceLabel)
    {
        DateTime now = DateTime.UtcNow;
        lock (_dedupLock)
        {
            if (string.Equals(_lastCode, code, StringComparison.Ordinal)
                && (now - _lastDetectedUtc).TotalSeconds < 20.0)
            {
                return;
            }

            _lastCode = code;
            _lastDetectedUtc = now;
        }
        ShellLogger.Info($"OtpCodeService detected OTP ({code.Length} chars, source='{sourceLabel}').");
        var evt = new OtpDetectedEvent(code, sourceLabel, now);
        _dispatcher.BeginInvoke(() =>
        {
            if (!_disposed && _enabled)
            {
                OtpDetected?.Invoke(evt);
            }
        });
    }

    internal static bool TryExtractOtp(
        string text,
        string? appName,
        out string code,
        out string sourceLabel,
        bool requireKeyword = true)
    {
        code = string.Empty;
        sourceLabel = string.Empty;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var keywordMatches = KeywordRegex.Matches(text);
        if (requireKeyword && keywordMatches.Count == 0) return false;

        string? bestCode = null;
        int bestDistance = int.MaxValue;
        int bestPriority = int.MaxValue;

        void ConsiderCandidate(string normalized, int matchIndex, int matchLength, int priority)
        {
            int distance = 0;
            if (keywordMatches.Count > 0)
            {
                distance = int.MaxValue;
                foreach (Match km in keywordMatches)
                {
                    int d = Math.Min(
                        Math.Abs(matchIndex - (km.Index + km.Length)),
                        Math.Abs(km.Index - (matchIndex + matchLength)));
                    if (d < distance) distance = d;
                }
            }

            if (distance < bestDistance || (distance == bestDistance && priority < bestPriority))
            {
                bestDistance = distance;
                bestPriority = priority;
                bestCode = normalized;
            }
        }

        // 1. Prefixed SMS codes (e.g., G-482916, FB-938271) -> copy digits cleanly.
        foreach (Match pm in PrefixedNumericCodeRegex.Matches(text))
        {
            string digits = pm.Groups[1].Value;
            if (digits.Length is < 4 or > 8) continue;
            if (digits.Length == 4 && int.TryParse(digits, out int yearVal) && yearVal is >= 1990 and <= 2039)
            {
                int lookStart = Math.Max(0, pm.Index - 14);
                string prefix = text.Substring(lookStart, pm.Index - lookStart);
                if (!YearPrefixRegex.IsMatch(prefix)) continue;
            }
            ConsiderCandidate(digits, pm.Index, pm.Length, priority: 0);
        }

        // 2. Pure numeric codes (e.g., 482916, 482-916, 482 916).
        foreach (Match cm in CodeRegex.Matches(text))
        {
            string digits = cm.Value.Replace(" ", string.Empty).Replace("-", string.Empty);
            if (digits.Length is < 4 or > 8) continue;

            // Avoid matching plain years (1990–2039) unless immediately preceded by an explicit code marker.
            if (digits.Length == 4 && int.TryParse(digits, out int yearVal) && yearVal is >= 1990 and <= 2039)
            {
                int lookStart = Math.Max(0, cm.Index - 14);
                string prefix = text.Substring(lookStart, cm.Index - lookStart);
                if (!YearPrefixRegex.IsMatch(prefix)) continue;
            }

            ConsiderCandidate(digits, cm.Index, cm.Length, priority: 0);
        }

        // 3. Uppercase alphanumeric codes (e.g., Steam Guard K7M9P, X9K2P4, AB12-CD34).
        foreach (Match am in AlphanumericCodeRegex.Matches(text))
        {
            string token = am.Value.Replace("-", string.Empty);
            if (token.Length is < 5 or > 8) continue;
            if (AlphanumericNoiseTokens.Contains(token)) continue;

            bool hasUpper = false;
            bool hasDigit = false;
            foreach (char c in token)
            {
                if (c is >= 'A' and <= 'Z') hasUpper = true;
                else if (c is >= '0' and <= '9') hasDigit = true;
                if (hasUpper && hasDigit) break;
            }
            if (!hasUpper || !hasDigit) continue;

            ConsiderCandidate(token, am.Index, am.Length, priority: 1);
        }

        if (string.IsNullOrEmpty(bestCode)) return false;

        code = bestCode;
        sourceLabel = BuildSourceLabel(text, appName);
        return true;
    }

    private static string BuildSourceLabel(string text, string? appName)
    {
        string? detectedService = null;
        foreach (string svc in KnownServices)
        {
            string pattern = svc.Length <= 2 ? $@"\b{Regex.Escape(svc)}\b" : Regex.Escape(svc);
            if (Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase))
            {
                detectedService = svc;
                break;
            }
        }

        string cleanApp = (appName ?? string.Empty).Trim();
        string combined;
        if (!string.IsNullOrEmpty(detectedService)
            && !string.IsNullOrEmpty(cleanApp)
            && !cleanApp.Contains(detectedService, StringComparison.OrdinalIgnoreCase))
        {
            combined = $"{detectedService} · {cleanApp}";
        }
        else if (!string.IsNullOrEmpty(detectedService))
        {
            combined = detectedService;
        }
        else if (!string.IsNullOrEmpty(cleanApp))
        {
            combined = cleanApp;
        }
        else
        {
            combined = Loc.T("otp.title");
        }

        return combined.Length > 32 ? combined[..31] + "…" : combined;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _enabled = false;
        StopHook();
        try { _regStopEvent?.Set(); } catch { }
        if (_wpnWatcher != null)
        {
            try
            {
                _wpnWatcher.EnableRaisingEvents = false;
                _wpnWatcher.Dispose();
            }
            catch { }
            _wpnWatcher = null;
        }
        if (_wpnDebounceTimer != null)
        {
            try { _wpnDebounceTimer.Dispose(); } catch { }
            _wpnDebounceTimer = null;
        }
        bool threadJoined = true;
        if (_regWatchThread != null)
        {
            try { threadJoined = _regWatchThread.Join(300); } catch { threadJoined = false; }
            _regWatchThread = null;
        }
        if (_regStopEvent != null)
        {
            if (threadJoined)
            {
                try { _regStopEvent.Dispose(); } catch { }
            }
            _regStopEvent = null;
        }
        _shellPidCache.Clear();
        _recentHwnds.Clear();
    }
}
