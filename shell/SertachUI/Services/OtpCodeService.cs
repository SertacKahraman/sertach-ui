using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Threading;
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
        @"(?i)(?:\b(?:code|codes|kod|kodu|kodun|kodunuz|doğrulama|dogrulama|giriş|giris|onay|şifre|sifre|otp|2fa|pin|verify|verification|login|log\s*in|sign[\s-]?in|passcode|security|auth|one[\s-]?time|bestätigung|verifizierung|código|codigo|verificación|verificacion|vérification|код|подтвержд\w*)\b|tek\s+kullanımlık|認証|確認コード|验证码|رمز|تحقق)",
        RegexOptions.Compiled);

    private static readonly Regex CodeRegex = new(
        @"(?<![+\d\.\-:/])\b(\d{3}[\s\-]\d{3}|\d{4,8})\b(?![\d\.\-:/%₺$€£])",
        RegexOptions.Compiled);

    private static readonly Regex YearPrefixRegex = new(
        @"(?i)(?::|is|kod\w*|code|otp|pin|passcode)\s*$",
        RegexOptions.Compiled);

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
        if (_winEventHook != IntPtr.Zero || _disposed) return;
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
        string? appHint = lines.Length > 0 && lines[0].Length <= 32 ? lines[0] : null;

        if (lines.Length > 0)
        {
            string appName = lines[0].Length <= 40 ? lines[0] : string.Empty;
            string title = lines.Length > 1 ? lines[1] : lines[0];
            string body = lines.Length > 2 ? string.Join(" ", lines.Skip(2)) : string.Empty;
            bool trivial = title.Equals("Notification", StringComparison.OrdinalIgnoreCase)
                || title.Equals("Bildirim", StringComparison.OrdinalIgnoreCase);

            if (!trivial && !string.IsNullOrWhiteSpace(title))
            {
                string key = $"{appName}|{title}|{body}";
                DateTime now = DateTime.UtcNow;
                if (!string.Equals(_lastToastKey, key, StringComparison.Ordinal) || (now - _lastToastUtc).TotalSeconds >= 3.0)
                {
                    _lastToastKey = key;
                    _lastToastUtc = now;
                    _ = _dispatcher.BeginInvoke(() =>
                    {
                        if (!_disposed) ToastCaptured?.Invoke(appName, title, body);
                    });
                }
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
        if (string.Equals(_lastCode, code, StringComparison.Ordinal)
            && (now - _lastDetectedUtc).TotalSeconds < 20.0)
        {
            return;
        }

        _lastCode = code;
        _lastDetectedUtc = now;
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

        var codeMatches = CodeRegex.Matches(text);
        if (codeMatches.Count == 0) return false;

        string? bestCode = null;
        int bestDistance = int.MaxValue;

        foreach (Match cm in codeMatches)
        {
            string digits = cm.Value.Replace(" ", string.Empty).Replace("-", string.Empty);
            if (digits.Length < 4 || digits.Length > 8) continue;

            // Avoid matching plain years (1990–2039) unless immediately preceded by an explicit code marker.
            if (digits.Length == 4 && int.TryParse(digits, out int yearVal) && yearVal is >= 1990 and <= 2039)
            {
                int lookStart = Math.Max(0, cm.Index - 14);
                string prefix = text.Substring(lookStart, cm.Index - lookStart);
                if (!YearPrefixRegex.IsMatch(prefix)) continue;
            }

            int distance = 0;
            if (keywordMatches.Count > 0)
            {
                distance = int.MaxValue;
                foreach (Match km in keywordMatches)
                {
                    int d = Math.Min(
                        Math.Abs(cm.Index - (km.Index + km.Length)),
                        Math.Abs(km.Index - (cm.Index + cm.Length)));
                    if (d < distance) distance = d;
                }
            }

            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestCode = digits;
            }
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
        _shellPidCache.Clear();
        _recentHwnds.Clear();
    }
}
