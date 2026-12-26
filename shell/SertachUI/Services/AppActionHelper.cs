using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace SertachUI.Services;

/// <summary>
/// Shared native app context-menu actions for Start Menu and Search Launcher:
/// reveal target in File Explorer and uninstall Win32 apps via Registry UninstallString
/// (with clean confirmation and ms-settings:appsfeatures fallback for Store/UWP apps).
/// </summary>
internal static class AppActionHelper
{
    public static void RevealInExplorer(string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) return;
        try
        {
            string resolved = LauncherIndexService.ResolveExecutablePath(targetPath);
            if (!string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{resolved}\"",
                    UseShellExecute = true,
                });
                return;
            }

            if (!string.IsNullOrWhiteSpace(resolved) && Directory.Exists(resolved))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{resolved}\"",
                    UseShellExecute = true,
                });
                return;
            }

            if (File.Exists(targetPath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{targetPath}\"",
                    UseShellExecute = true,
                });
            }
            else if (Directory.Exists(targetPath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{targetPath}\"",
                    UseShellExecute = true,
                });
            }
        }
        catch (Exception ex)
        {
            ShellLogger.Error($"RevealInExplorer failed for '{targetPath}'.", ex);
        }
    }

    public static void TryUninstallApp(LauncherEntry entry)
    {
        bool isStoreApp = !string.IsNullOrWhiteSpace(entry.AppsFolderId) && entry.AppsFolderId.Contains('!');
        bool hasRealFile = !string.IsNullOrWhiteSpace(entry.TargetPath)
            && !entry.TargetPath.StartsWith("ms-", StringComparison.OrdinalIgnoreCase)
            && !entry.TargetPath.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
            && !entry.TargetPath.StartsWith("cmd:", StringComparison.OrdinalIgnoreCase);

        if (isStoreApp && !hasRealFile)
        {
            OpenAppsFeaturesSettings();
            return;
        }

        string resolvedPath = string.Empty;
        if (hasRealFile)
        {
            try
            {
                resolvedPath = LauncherIndexService.ResolveExecutablePath(entry.TargetPath);
            }
            catch
            {
                resolvedPath = entry.TargetPath;
            }
        }

        var match = FindUninstallRecord(entry.Name, resolvedPath);
        if (match == null)
        {
            OpenAppsFeaturesSettings();
            return;
        }

        string displayName = string.IsNullOrWhiteSpace(match.Value.DisplayName)
            ? entry.Name
            : match.Value.DisplayName;

        var answer = System.Windows.MessageBox.Show(
            string.Format(Loc.T("launcher.action.uninstallConfirmBody"), displayName),
            string.Format(Loc.T("launcher.action.uninstallConfirmTitle"), displayName),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes) return;

        try
        {
            var (fileName, arguments) = ParseCommandLine(match.Value.UninstallString);
            if (string.IsNullOrWhiteSpace(fileName))
            {
                OpenAppsFeaturesSettings();
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ShellLogger.Error($"Uninstall launch failed for '{displayName}'.", ex);
            OpenAppsFeaturesSettings();
        }
    }

    private static void OpenAppsFeaturesSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "ms-settings:appsfeatures",
                UseShellExecute = true,
            });
        }
        catch { }
    }

    private static (string DisplayName, string UninstallString)? FindUninstallRecord(string appName, string resolvedExePath)
    {
        string normApp = Normalize(appName);
        string exeDir = string.Empty;
        if (!string.IsNullOrWhiteSpace(resolvedExePath))
        {
            try { exeDir = Path.GetDirectoryName(resolvedExePath) ?? string.Empty; } catch { }
        }

        (RegistryKey Hive, string SubKey)[] roots =
        {
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
        };

        (string DisplayName, string UninstallString, int Score)? best = null;

        foreach (var (hive, subKeyPath) in roots)
        {
            try
            {
                using var rootKey = hive.OpenSubKey(subKeyPath);
                if (rootKey == null) continue;

                foreach (string name in rootKey.GetSubKeyNames())
                {
                    try
                    {
                        using var appKey = rootKey.OpenSubKey(name);
                        if (appKey == null) continue;

                        if (appKey.GetValue("SystemComponent") is int sysComp && sysComp == 1) continue;

                        string? uninstall = appKey.GetValue("UninstallString") as string;
                        if (string.IsNullOrWhiteSpace(uninstall)) continue;

                        string displayName = (appKey.GetValue("DisplayName") as string ?? string.Empty).Trim();
                        string installLoc = (appKey.GetValue("InstallLocation") as string ?? string.Empty).Trim();
                        string displayIcon = (appKey.GetValue("DisplayIcon") as string ?? string.Empty).Trim();

                        int score = 0;

                        if (!string.IsNullOrWhiteSpace(resolvedExePath))
                        {
                            if (!string.IsNullOrWhiteSpace(displayIcon)
                                && displayIcon.Contains(resolvedExePath, StringComparison.OrdinalIgnoreCase))
                            {
                                score = Math.Max(score, 100);
                            }

                            if (!string.IsNullOrWhiteSpace(exeDir) && exeDir.Length > 6)
                            {
                                if (!string.IsNullOrWhiteSpace(installLoc)
                                    && resolvedExePath.StartsWith(installLoc.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                                {
                                    score = Math.Max(score, 90);
                                }
                                else if (uninstall.Contains(exeDir, StringComparison.OrdinalIgnoreCase))
                                {
                                    score = Math.Max(score, 85);
                                }
                            }
                        }

                        if (!string.IsNullOrWhiteSpace(normApp) && !string.IsNullOrWhiteSpace(displayName))
                        {
                            string normDisplay = Normalize(displayName);
                            if (normDisplay.Equals(normApp, StringComparison.Ordinal))
                            {
                                score = Math.Max(score, 95);
                            }
                            else if (normApp.Length >= 3
                                && (normDisplay.Contains(normApp, StringComparison.Ordinal)
                                    || normApp.Contains(normDisplay, StringComparison.Ordinal)))
                            {
                                score = Math.Max(score, 60);
                            }
                        }

                        if (score > 0 && (best == null || score > best.Value.Score))
                        {
                            best = (displayName, uninstall.Trim(), score);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        return best != null ? (best.Value.DisplayName, best.Value.UninstallString) : null;
    }

    private static (string FileName, string Arguments) ParseCommandLine(string commandLine)
    {
        string trimmed = commandLine.Trim();
        if (string.IsNullOrEmpty(trimmed)) return (string.Empty, string.Empty);

        if (trimmed.StartsWith("\"", StringComparison.Ordinal))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            if (endQuote > 1)
            {
                string file = trimmed[1..endQuote];
                string args = trimmed[(endQuote + 1)..].Trim();
                return (file, args);
            }
        }

        int exeIdx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx > 0)
        {
            int split = exeIdx + 4;
            string file = trimmed[..split].Trim();
            string args = split < trimmed.Length ? trimmed[split..].Trim() : string.Empty;
            return (file, args);
        }

        int space = trimmed.IndexOf(' ');
        if (space > 0)
        {
            return (trimmed[..space], trimmed[(space + 1)..].Trim());
        }

        return (trimmed, string.Empty);
    }

    private static string Normalize(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        return new string(value.Trim().ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    }
}
