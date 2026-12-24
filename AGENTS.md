# Sertach UI — Project Guide

Windows 11 desktop shell replacement designed for public distribution: **100% pure native `.NET 10` WPF / Win32** (zero WebView2 / Chromium processes).

## Architecture
- `shell/SertachUI/` (`sertachUI.csproj`, assembly `SertachUI`, `net10.0-windows10.0.19041.0`, `PerMonitorV2`, `SelfContained`, `PublishSingleFile`):
  - **Native WPF windows (`Windows/`):** `NativeTopBarWindow`, `NativeDockWindow` (centered floating pill), `DesktopSurfaceWindow` (`.Icons.cs`, `.Widgets.cs`), `DesktopContextMenuHost`, `WidgetGalleryWindow`, `StatusFlyoutWindow`, `DynamicIslandWindow`, `SettingsWindow` (`.Controls.cs`, `.Pages.cs`), `TooltipHudWindow`, `DockPreviewWindow`, `FlyoutMenuWindow` (popups lazy-initialized on first use).
  - **24 Native WPF widgets (`Widgets/`):** `WidgetLayoutEngine`, `WidgetVisualHelper` (`RoundedCard` true `RectangleGeometry` clip + separated shadow layer), `WidgetFactory`, `TimeWidgetViews`, `WeatherCalendarWidgetViews`, `SystemWidgetViews`, `ProductivityWidgetViews`, `MediaLifestyleWidgetViews`.
  - **Native services (`Services/`):** Win32/Shell32/AppBar, WlanAPI Wi-Fi, Core Audio, WinRT GSMTC media + `MediaArtworkResolver`, `WindowTrackerService`, `WindowWorkAreaGuard`, `DownloadTrackerService`, `IslandTimerService`, `WeatherService`, `CurrencyService`, `WidgetDataStore`, `AppAssetService` (extracts embedded `Locales/*.json` to `%LOCALAPPDATA%\sertachUI\App\locales`).
  - **Assets (`Assets/`):** `SertachUI.ico`, `sertach-ui-logo-white.png`, `sertach-ui-logo-black.png` (embedded as WPF `<Resource>`).
- Startup log: `%LOCALAPPDATA%\sertachUI\sertachui.log`.

## Build & Verify Order
1. **Stop running shell** before compiling C# (prevents file lock):
   ```powershell
   Get-Process SertachUI -ErrorAction SilentlyContinue | Stop-Process -Force
   ```
2. **Build C# Release** (must finish with `0 Warning(s), 0 Error(s)`):
   ```powershell
   dotnet build shell\SertachUI\sertachUI.csproj -c Release --nologo
   ```
3. **Publish single-file Release** (when validating distribution):
   ```powershell
   dotnet publish shell\SertachUI\sertachUI.csproj -c Release --nologo
   ```
4. **Launch & verify** via `Set-Location shell\SertachUI; dotnet run -c Release --no-build` (persistent daemon), then confirm `Get-Process SertachUI` has `Responding: True`, `0` `msedgewebview2.exe`, and `sertachui.log` has zero errors.

## Hard Rules
- **Public distribution:** Never hardcode user-specific paths, personal apps, or single-language UI strings.
- **10-locale parity:** Add every new UI string to all 10 files in `shell/SertachUI/Locales/*.json` (`ar`, `de`, `en`, `es`, `fr`, `ja`, `pt-BR`, `ru`, `tr`, `zh-CN`) as UTF-8 without BOM with identical key counts. Use Node.js for JSON edits (avoid PowerShell UTF-16 corruption).
- **Performance:** Keep **`0` WebView2 processes** and `0%` idle CPU (event-driven monitors; stop timers when windows close/hide/fullscreen). Keep visual quality intact (`RoundedCard` clipping, separated drop shadows, blur, Liquid Glass).
- **Desktop layout:** Preserve 4-way symmetric desktop margins (`Left === Right`, `Top === Bottom`) and collision-free magnetic widget placement in both standard and inverted modes.
- **DWM transparency:** Never set `RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly` (breaks `DwmExtendFrameIntoClientArea(-1)` alpha clearing).
- **Win32 / WlanAPI:** `WLANProfile` XML namespace must be `http://www.microsoft.com/networking/WLAN/profile/v1` (HTTP, never HTTPS). Use `dwFlags = 0` with `WLAN_PROFILE_USER` fallback only on `ERROR_ACCESS_DENIED`. Never call `WlanCloseHandle` or `WlanRegisterNotification` inside a `WLAN_NOTIFICATION_CALLBACK`, and keep the callback delegate alive until after unregistration.
- **Shell syntax:** Workspace runs Windows PowerShell 5.1 — use `;` and check `$LASTEXITCODE` (never `&&` or `||`).
