# Changelog

All notable changes to **Sertach UI** are documented in this file.

## [2.0.0] - 2026-12-26

### Added
- **Custom Widget Studio:** Live declarative JSON widget editor with real-time native WPF preview, starter templates, variable chips, import/export, and sandboxed validation (SSRF IP blocking, 64 KB size cap, 128 element cap, nesting depth 8, finite geometry checks).
- **Multi-monitor secondary taskbar option:** Toggle hiding `Shell_SecondaryTrayWnd` independently on secondary displays (`Settings → Appearance`).
- **Customizable global hotkeys:** Configurable shortcuts for Spotlight Launcher (`Alt+Space`, `Ctrl+Space`, `Ctrl+Shift+Space`, `Alt+Shift+Space`) and Clipboard History (`Win+V`, `Ctrl+Shift+V`, `Alt+V`).
- **Custom accent color presets & glass opacity tuning:** Auto (wallpaper-adaptive) or 7 curated accent swatches plus live 70%–100% glass opacity slider.
- **Launcher power extensions:** Inline currency converter (using live ECB rates), unit converter (length, mass, temperature, data, volume), and debounced async local file search (`Desktop`, `Documents`, `Downloads`, `Pictures`, `Videos`).
- **Emergency recovery CLI & log rotation:** Added `SertachUI.exe --restore` to immediately restore Windows taskbar and desktop icons, plus automatic `.prev.log` rotation on startup.
- **Automated test suite & CI/CD:** Added `SertachUI.sln`, `tests/SertachUI.Tests` (xUnit tests covering widget sandbox security, OTP detection, layout engine symmetry, converter, version parsing, and 10-locale parity), GitHub Actions release workflow (`win-x64` & `win-arm64` + SHA-256), Inno Setup installer script, and WinGet manifest template.

### Security & Stability
- **Fail-closed SHA-256 updater:** Rejects any update lacking a matching expected SHA-256 checksum.
- **Taskbar & Desktop safety:** Thread-safe `TaskbarGuard` with persistent original AppBar state (`taskbar-state.json`) and clean style restoration.
- **Memory, CPU & UI polish:** Decoupled `DropShadowEffect` onto sibling borders for sharp ClearType text, outer shadow margins on popups, 400 ms debounced note widget saves, fullscreen pausing for photo cycling and dock flashing animations, `LostMouseCapture` drag recovery, and full 10-locale parity (747 keys across `ar`, `de`, `en`, `es`, `fr`, `ja`, `pt-BR`, `ru`, `tr`, `zh-CN`).
- **Dynamic Island browser favicon resolution:** Multi-tier icon lookup with process-based URL discovery and clean transparent badge rendering.

### Changed
- Bumped assembly and package version to `2.0.0`, added `app.manifest` (`asInvoker`, `PerMonitorV2`, `longPathAware`), and scoped PDB stripping strictly to `Release`.
- Dynamic version display in `Settings → About`.

## [1.0.0] - 2026-12-20

### Added
- Initial public pure native `.NET 10` WPF / Win32 desktop shell replacement for Windows 11 (zero WebView2 / Chromium).
- Top Status Bar, Floating Pill Dock (IntelliHide / AutoHide / Always + size presets), Dynamic Island, Control Center (Wi-Fi, Bluetooth, Core Audio, Battery, System Tray), Start Menu, Spotlight Launcher, Clipboard History, Custom Alt+Tab, 24 native desktop widgets, Setup Wizard, and 10-language localization.
