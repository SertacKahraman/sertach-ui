using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using SertachUI.Native;

namespace SertachUI.Services;

internal sealed record AppUpdateInfo(
    Version Version,
    string TagName,
    string Title,
    string ReleaseNotes,
    string HtmlUrl,
    string DownloadUrl,
    string AssetName,
    string? ExpectedSha256,
    long AssetSizeBytes);

public enum AppUpdateState
{
    Idle,
    Checking,
    UpToDate,
    UpdateAvailable,
    Downloading,
    Verifying,
    Applying,
    Error,
}

/// <summary>
/// Telemetry-free GitHub Releases updater with SHA-256 verification, automatic rollback on
/// failed post-update startup, and strict MSIX/Microsoft Store detection (0 network requests
/// when packaged as MSIX or when disabled in Settings).
/// </summary>
internal sealed class AppUpdateService : IDisposable
{
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/SertacKahraman/sertach-ui/releases/latest";
    private const long MinValidExecutableBytes = 1_000_000;

    private static readonly Regex Sha256BodyRegex = new(
        @"sha-?256[:\s`]+([0-9a-fA-F]{64})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex Sha256LineRegex = new(
        @"\b([0-9a-fA-F]{64})\b",
        RegexOptions.Compiled);

    private static readonly Lazy<bool> PackagedMsixLazy = new(() =>
    {
        try
        {
            int len = 0;
            int rc = Win32Native.GetCurrentPackageFullName(ref len, null);
            return rc != Win32Native.APPMODEL_ERROR_NO_PACKAGE;
        }
        catch
        {
            return false;
        }
    });

    private static readonly Lazy<Version> CurrentVersionLazy = new(() =>
    {
        var raw = Assembly.GetExecutingAssembly().GetName().Version;
        if (raw == null) return new Version(1, 0, 0);
        return new Version(Math.Max(0, raw.Major), Math.Max(0, raw.Minor), Math.Max(0, raw.Build));
    });

    private static readonly Lazy<HttpClient> HttpLazy = new(CreateHttpClient);
    private static HttpClient Http => HttpLazy.Value;

    public static bool IsRunningAsPackagedMsix => PackagedMsixLazy.Value;
    public static Version CurrentVersion => CurrentVersionLazy.Value;
    public static string CurrentVersionText => $"v{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";

    public static string UpdatesDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "sertachUI",
        "updates");

    private static string PendingVerifyFlagPath => Path.Combine(UpdatesDirectory, "pending_verify.flag");

    private readonly Dispatcher _dispatcher;
    private readonly HashSet<string> _notifiedTags = new(StringComparer.OrdinalIgnoreCase);
    private System.Threading.Timer? _checkTimer;
    private CancellationTokenSource? _cts;
    private bool _autoCheckEnabled;
    private bool _busy;
    private bool _disposed;

    public event Action? StateChanged;
    public event Action<AppUpdateInfo>? UpdateAvailable;

    public AppUpdateState State { get; private set; } = AppUpdateState.Idle;
    public AppUpdateInfo? AvailableUpdate { get; private set; }
    public int DownloadPercent { get; private set; }
    public string? ErrorMessageKey { get; private set; }
    public DateTime? LastCheckedUtc { get; private set; }

    public AppUpdateService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"SertachUI/{CurrentVersion.ToString(3)}");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        return client;
    }

    /// <summary>
    /// Clears the post-update verification marker so the rollback watchdog confirms healthy startup.
    /// </summary>
    public static void MarkStartupHealthy()
    {
        try
        {
            string flag = PendingVerifyFlagPath;
            if (File.Exists(flag))
            {
                File.Delete(flag);
                ShellLogger.Info("AppUpdateService: post-update startup confirmed healthy.");
            }
        }
        catch
        {
            // Non-fatal
        }
    }

    public void Start(bool autoCheckEnabled)
    {
        if (_disposed) return;
        _autoCheckEnabled = autoCheckEnabled;
        if (IsRunningAsPackagedMsix)
        {
            ShellLogger.Info("AppUpdateService disabled (running inside MSIX/Microsoft Store package).");
            return;
        }
        SyncTimer();
    }

    public void SetAutoCheckEnabled(bool enabled)
    {
        if (_disposed || IsRunningAsPackagedMsix) return;
        _autoCheckEnabled = enabled;
        SyncTimer();
    }

    private void SyncTimer()
    {
        if (_autoCheckEnabled && !IsRunningAsPackagedMsix)
        {
            if (_checkTimer == null)
            {
                _checkTimer = new System.Threading.Timer(_ =>
                {
                    if (_disposed || !_autoCheckEnabled) return;
                    _ = CheckForUpdatesAsync(manual: false);
                }, null, TimeSpan.FromSeconds(45), TimeSpan.FromHours(6));
            }
            else
            {
                _checkTimer.Change(TimeSpan.FromSeconds(45), TimeSpan.FromHours(6));
            }
        }
        else
        {
            _checkTimer?.Change(System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
        }
    }

    public async Task CheckForUpdatesAsync(bool manual)
    {
        if (_disposed || IsRunningAsPackagedMsix || _busy) return;
        if (!manual && !_autoCheckEnabled) return;

        _busy = true;
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        SetState(AppUpdateState.Checking, errorKey: null);

        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApiUrl, token).ConfigureAwait(false);
            LastCheckedUtc = DateTime.UtcNow;

            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                AvailableUpdate = null;
                SetState(AppUpdateState.UpToDate, errorKey: null);
                return;
            }

            if (!resp.IsSuccessStatusCode)
            {
                SetState(manual ? AppUpdateState.Error : AppUpdateState.Idle, manual ? "settings.updates.failed" : null);
                return;
            }

            string json = await resp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if ((root.TryGetProperty("draft", out var draftProp) && draftProp.GetBoolean())
                || (root.TryGetProperty("prerelease", out var preProp) && preProp.GetBoolean()))
            {
                AvailableUpdate = null;
                SetState(AppUpdateState.UpToDate, errorKey: null);
                return;
            }

            string tag = root.TryGetProperty("tag_name", out var tagProp) ? (tagProp.GetString() ?? string.Empty) : string.Empty;
            if (!TryParseReleaseVersion(tag, out var remoteVer))
            {
                AvailableUpdate = null;
                SetState(AppUpdateState.UpToDate, errorKey: null);
                return;
            }

            if (remoteVer <= CurrentVersion)
            {
                AvailableUpdate = null;
                SetState(AppUpdateState.UpToDate, errorKey: null);
                return;
            }

            string title = root.TryGetProperty("name", out var nameProp) && !string.IsNullOrWhiteSpace(nameProp.GetString())
                ? nameProp.GetString()!
                : tag;
            string body = root.TryGetProperty("body", out var bodyProp) ? (bodyProp.GetString() ?? string.Empty) : string.Empty;
            string htmlUrl = root.TryGetProperty("html_url", out var htmlProp) ? (htmlProp.GetString() ?? string.Empty) : string.Empty;

            string downloadUrl = string.Empty;
            string assetName = string.Empty;
            string? expectedSha256 = null;
            string? checksumAssetUrl = null;
            long assetSize = 0;

            if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsProp.EnumerateArray())
                {
                    string aName = asset.TryGetProperty("name", out var nProp) ? (nProp.GetString() ?? string.Empty) : string.Empty;
                    string aUrl = asset.TryGetProperty("browser_download_url", out var uProp) ? (uProp.GetString() ?? string.Empty) : string.Empty;
                    long aSize = asset.TryGetProperty("size", out var sProp) ? sProp.GetInt64() : 0;

                    if (aName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        bool isPreferred = aName.Equals("SertachUI.exe", StringComparison.OrdinalIgnoreCase);
                        if (string.IsNullOrEmpty(downloadUrl) || isPreferred)
                        {
                            downloadUrl = aUrl;
                            assetName = aName;
                            assetSize = aSize;
                            if (asset.TryGetProperty("digest", out var digestProp))
                            {
                                string d = digestProp.GetString() ?? string.Empty;
                                if (d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) && d.Length == 71)
                                {
                                    expectedSha256 = d[7..].Trim();
                                }
                            }
                        }
                    }
                    else if (aName.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase)
                        || aName.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        checksumAssetUrl = aUrl;
                    }
                }
            }

            if (string.IsNullOrEmpty(expectedSha256) && !string.IsNullOrEmpty(checksumAssetUrl))
            {
                expectedSha256 = await TryFetchSha256FromAssetAsync(checksumAssetUrl, token).ConfigureAwait(false);
            }

            if (string.IsNullOrEmpty(expectedSha256) && !string.IsNullOrWhiteSpace(body))
            {
                var m = Sha256BodyRegex.Match(body);
                if (m.Success) expectedSha256 = m.Groups[1].Value;
            }

            var info = new AppUpdateInfo(
                remoteVer,
                tag,
                title,
                body.Trim(),
                htmlUrl,
                downloadUrl,
                assetName,
                expectedSha256,
                assetSize);

            AvailableUpdate = info;
            SetState(AppUpdateState.UpdateAvailable, errorKey: null);

            if (!manual && _notifiedTags.Add(tag))
            {
                _ = _dispatcher.BeginInvoke(() =>
                {
                    if (!_disposed) UpdateAvailable?.Invoke(info);
                });
            }
        }
        catch (Exception ex)
        {
            ShellLogger.Info($"AppUpdateService check skipped/failed: {ex.Message}");
            SetState(manual ? AppUpdateState.Error : AppUpdateState.Idle, manual ? "settings.updates.failed" : null);
        }
        finally
        {
            _busy = false;
        }
    }

    public async Task<bool> DownloadAndInstallAsync(Action requestGracefulShutdown)
    {
        if (_disposed || IsRunningAsPackagedMsix || _busy) return false;
        var update = AvailableUpdate;
        if (update == null || string.IsNullOrWhiteSpace(update.DownloadUrl))
        {
            SetState(AppUpdateState.Error, "settings.updates.failed");
            return false;
        }

        string? currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe)
            || !currentExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(currentExe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            SetState(AppUpdateState.Error, "settings.updates.failed");
            return false;
        }

        _busy = true;
        DownloadPercent = 0;
        SetState(AppUpdateState.Downloading, errorKey: null);

        string safeTag = Regex.Replace(update.TagName, @"[^a-zA-Z0-9._-]", "_");
        string partPath = Path.Combine(UpdatesDirectory, $"SertachUI_{safeTag}.exe.part");
        string stagedPath = Path.Combine(UpdatesDirectory, $"SertachUI_{safeTag}.exe");

        try
        {
            Directory.CreateDirectory(UpdatesDirectory);
            if (File.Exists(partPath)) File.Delete(partPath);
            if (File.Exists(stagedPath)) File.Delete(stagedPath);

            using (var resp = await Http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? update.AssetSizeBytes;
                long readTotal = 0;
                int lastReported = -1;

                await using var netStream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                await using var fileStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                byte[] buffer = new byte[81920];
                int read;
                while ((read = await netStream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                    readTotal += read;
                    if (total > 0)
                    {
                        int pct = Math.Clamp((int)(readTotal * 100L / total), 0, 100);
                        if (pct >= lastReported + 2 || pct == 100)
                        {
                            lastReported = pct;
                            DownloadPercent = pct;
                            RaiseStateChanged();
                        }
                    }
                }
            }

            SetState(AppUpdateState.Verifying, errorKey: null);

            var fi = new FileInfo(partPath);
            if (!fi.Exists || fi.Length < MinValidExecutableBytes || !HasPeMagicHeader(partPath))
            {
                TryDeleteFile(partPath);
                SetState(AppUpdateState.Error, "settings.updates.failed");
                return false;
            }

            // Fail-closed SHA-256 verification: never apply an update without a valid expected checksum.
            if (string.IsNullOrWhiteSpace(update.ExpectedSha256))
            {
                ShellLogger.Error("Update rejected: missing expected SHA-256 checksum.");
                TryDeleteFile(partPath);
                SetState(AppUpdateState.Error, "settings.updates.hashMismatch");
                return false;
            }

            string actualHash;
            await using (var fs = File.OpenRead(partPath))
            {
                byte[] hashBytes = await SHA256.HashDataAsync(fs).ConfigureAwait(false);
                actualHash = Convert.ToHexString(hashBytes);
            }
            if (!actualHash.Equals(update.ExpectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                ShellLogger.Error($"Update rejected: SHA-256 mismatch (expected={update.ExpectedSha256}, actual={actualHash}).");
                TryDeleteFile(partPath);
                SetState(AppUpdateState.Error, "settings.updates.hashMismatch");
                return false;
            }

            File.Move(partPath, stagedPath, overwrite: true);
            File.WriteAllText(PendingVerifyFlagPath, update.TagName, Encoding.UTF8);

            string scriptPath = Path.Combine(UpdatesDirectory, "apply_update.ps1");
            string logPath = ShellLogger.LogFilePath;
            int currentPid = Environment.ProcessId;
            string script = BuildRollbackUpdaterScript(currentPid, currentExe, stagedPath, PendingVerifyFlagPath, logPath);
            File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            Process.Start(psi);

            SetState(AppUpdateState.Applying, errorKey: null);
            await _dispatcher.BeginInvoke(requestGracefulShutdown);
            return true;
        }
        catch (Exception ex)
        {
            TryDeleteFile(partPath);
            ShellLogger.Error("AppUpdateService download/install failed.", ex);
            SetState(AppUpdateState.Error, "settings.updates.failed");
            return false;
        }
        finally
        {
            _busy = false;
        }
    }

    private static string BuildRollbackUpdaterScript(
        int oldPid,
        string targetExe,
        string stagedExe,
        string verifyFlag,
        string logFile)
    {
        string Esc(string s) => s.Replace("'", "''");
        return $@"
$ErrorActionPreference = 'SilentlyContinue'
$oldPid = {oldPid}
$target = '{Esc(targetExe)}'
$staged = '{Esc(stagedExe)}'
$backup = $target + '.bak'
$flag = '{Esc(verifyFlag)}'
$log = '{Esc(logFile)}'

$deadline = (Get-Date).AddSeconds(15)
while ((Get-Date) -lt $deadline) {{
    if (-not (Get-Process -Id $oldPid -ErrorAction SilentlyContinue)) {{ break }}
    Start-Sleep -Milliseconds 200
}}
Start-Sleep -Milliseconds 300

Copy-Item -LiteralPath $target -Destination $backup -Force
Copy-Item -LiteralPath $staged -Destination $target -Force

$proc = Start-Process -FilePath $target -ArgumentList '--post-update' -PassThru
$healthy = $false
$verifyDeadline = (Get-Date).AddSeconds(12)
while ((Get-Date) -lt $verifyDeadline) {{
    if (-not (Test-Path -LiteralPath $flag)) {{
        $healthy = $true
        break
    }}
    if ($proc -and $proc.HasExited) {{ break }}
    Start-Sleep -Milliseconds 300
}}

if (-not $healthy) {{
    if ($proc -and -not $proc.HasExited) {{
        Stop-Process -Id $proc.Id -Force
        Start-Sleep -Milliseconds 400
    }}
    if (Test-Path -LiteralPath $backup) {{
        Copy-Item -LiteralPath $backup -Destination $target -Force
    }}
    Remove-Item -LiteralPath $flag -Force
    Add-Content -LiteralPath $log -Value ""[$(Get-Date -Format 'HH:mm:ss.fff')] [WARN] AppUpdateService rolled back failed update to previous build.""
    Start-Process -FilePath $target
}} else {{
    Remove-Item -LiteralPath $backup -Force
}}

Remove-Item -LiteralPath $staged -Force
Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force
";
    }

    private static async Task<string?> TryFetchSha256FromAssetAsync(string url, CancellationToken token)
    {
        try
        {
            string text = await Http.GetStringAsync(url, token).ConfigureAwait(false);
            var m = Sha256LineRegex.Match(text);
            return m.Success ? m.Groups[1].Value : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool HasPeMagicHeader(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            return fs.ReadByte() == 'M' && fs.ReadByte() == 'Z';
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryParseReleaseVersion(string tag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tag)) return false;
        string clean = tag.Trim().TrimStart('v', 'V');
        int dash = clean.IndexOf('-');
        if (dash >= 0) clean = clean[..dash];
        if (!Version.TryParse(clean, out var parsed) || parsed == null) return false;
        version = new Version(Math.Max(0, parsed.Major), Math.Max(0, parsed.Minor), Math.Max(0, parsed.Build));
        return true;
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private void SetState(AppUpdateState next, string? errorKey)
    {
        State = next;
        ErrorMessageKey = errorKey;
        RaiseStateChanged();
    }

    private void RaiseStateChanged()
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (!_disposed) StateChanged?.Invoke();
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _checkTimer?.Dispose();
        _checkTimer = null;
    }
}
