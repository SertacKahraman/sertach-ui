# Sertach UI

A fast, minimal, **100% pure native `.NET 10` WPF / Win32** desktop shell replacement for Windows 11 — **zero WebView2 / Chromium processes**, ~60 MB RAM, and `0%` idle CPU.

[![CI & Release](https://github.com/SertacKahraman/sertach-ui/actions/workflows/ci-release.yml/badge.svg)](https://github.com/SertacKahraman/sertach-ui/actions/workflows/ci-release.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

## Highlights

- **Floating Pill Dock & Top Status Bar** — Centered macOS-inspired dock with IntelliHide / AutoHide / Always modes, magnification, drag-to-reorder, live DWM thumbnails, and Small / Medium / Large size presets.
- **Dynamic Island** — Live media artwork & browser favicon detection, volume/brightness/Caps Lock HUD, download progress, active timers, screenshot preview with quick shelf, and numeric/alphanumeric OTP code capture.
- **24 Built-In Native Widgets + Custom Widget Studio** — Clock, World Clock, Countdown, Tear-Off Calendar, Weather, System Sparklines, Battery, Network Speed, Storage, Quick Controls, Tasks & Notes, Sticky Note, LED Timer, Habit Tracker, Calculator, Currency, Now Playing, Photo Frame, plus a **sandboxed live JSON Custom Widget Studio**.
- **Spotlight-Style Launcher** — Fuzzy + acronym search, inline math evaluator, **live currency & unit converter**, and debounced **async local file search** (`Desktop`, `Documents`, `Downloads`, `Pictures`, `Videos`).
- **Control Center, Start Menu, Clipboard & Alt+Tab** — Native WlanAPI Wi-Fi, Bluetooth, Core Audio per-app mixer, System Tray drawer, Clipboard History (`Win+V` / `Ctrl+Shift+V` / `Alt+V`), and customizable Alt+Tab switcher.
- **Adaptive & Custom Themes** — Light, Dark, Adaptive, Transparent Scrim, wallpaper palette tinting, **custom accent color presets**, and **glass opacity tuning (70%–100%)**.
- **10 Languages (747 keys, full parity)** — Arabic (RTL), German, English, Spanish, French, Japanese, Portuguese (BR), Russian, Turkish, and Simplified Chinese.
- **Zero-risk Windows integration** — Runs as `asInvoker`, preserves original taskbar state, supports `Ctrl + Alt + Shift + R` emergency restore, and includes a `--restore` CLI flag.

## Requirements

- Windows 10 (19041+) or Windows 11 (x64 or ARM64)
- To build from source: **.NET 10 SDK**

## Build, Test & Publish

```powershell
# Run automated xUnit tests (including 10-locale parity & security sandbox checks)
dotnet test SertachUI.sln -c Release --nologo

# Build Release (0 warnings, 0 errors)
dotnet build shell\SertachUI\sertachUI.csproj -c Release --nologo

# Publish self-contained single-file executable
dotnet publish shell\SertachUI\sertachUI.csproj -c Release --nologo
```

### Emergency Recovery

If Sertach UI is ever terminated unexpectedly while the Windows taskbar is hidden:

```powershell
SertachUI.exe --restore
```

Or press **`Ctrl + Alt + Shift + R`** while Sertach UI is running.

Logs are written to `%LOCALAPPDATA%\sertachUI\sertachui.log` (the previous run's log is rotated to `sertachui.prev.log`).

## Türkçe Özet

**Sertach UI**, Windows 11 için geliştirilmiş **%100 saf yerli `.NET 10` WPF / Win32** masaüstü kabuğudur (**0 WebView2 / Chromium**, düşük RAM ve boşta `%0` CPU). Kayan Dock, Üst Durum Çubuğu, Dinamik Ada, 24 yerleşik masaüstü widget'ı, **Özel JSON Widget Stüdyosu**, **döviz/birim dönüştürücülü ve asenkron yerel dosya aramalı Spotlight Başlatıcı**, Pano Geçmişi, özel Alt+Tab, özelleştirilebilir kısayollar, vurgu rengi ve cam opaklığı ayarları ile 10 dil desteği sunar. Acil durumda Windows görev çubuğunu ve masaüstünü geri yüklemek için **`Ctrl + Alt + Shift + R`** veya **`SertachUI.exe --restore`** komutunu kullanabilirsiniz.

## Contributing & Security

- Security vulnerabilities: see [SECURITY.md](SECURITY.md).
- Release history: see [CHANGELOG.md](CHANGELOG.md).
- Packaging scripts: Inno Setup (`packaging/SertachUI.iss`) and WinGet template (`packaging/winget/SertacKahraman.SertachUI.yaml`).

## License

Released under the [MIT License](LICENSE).
