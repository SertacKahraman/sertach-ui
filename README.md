# Sertach UI

Windows 11 için **%100 saf native `.NET 10` WPF / Win32** masaüstü kabuğu (**`0` WebView2 / Chromium süreci**, `%0` boşta CPU).

## Öne Çıkan Özellikler

- **Üst Bar & Yüzen Dock:** `SHAppBarMessage` ile düzgün ekran alanı rezervasyonu, `Shell_TrayWnd` güvenli gizleme/geri getirme, duvar kağıdı kontrastına göre otomatik metin uyumu, akıllı gizleme (auto-hide), büyüteç (magnification), pencere önizleme ve önizlemeden pencere taşıma.
- **Başlat Menüsü & Arama:** Windows 11 düzenini koruyan cam arayüz, sağ tık uygulama eylemleri, kesin odak devri (`FocusHandoffService`) ve telefon eşlik paneli.
- **Çok Satırlı `Alt+Tab`:** Dinamik kart boyutlandırmalı, dengeli satır dağılımlı, alt kenardan yukarı büyüyen ve canlı `DwmRegisterThumbnail` önizlemeli pencere değiştirici (`↑/↓/←/→` ve anlık arama).
- **Dinamik Ada:** Medya kontrolleri, zamanlayıcı, indirme takibi, sürükle-bırak **Dosya Rafı (Stash)**, ekran görüntüsü uçuş + hızlı çizim penceresi (`ScreenshotAnnotatorWindow`) ve anlık **OTP / 2FA kod yakalayıcı** (sayısal, alfanümerik ve önekli SMS — `RegNotifyChangeKeyValue` + `wpndatabase.db-wal` ile ~0,17 sn).
- **Zengin Pano Geçmişi (`Win+V`):** Metin, URL, renk kodu, dosya listesi ve görsel önizlemeli, aranabilir ve sürükle-bırak destekli pano geçmişi (gizlilik bayraklı kopyalar otomatik atlanır).
- **Kontrol Merkezi & Ses Karıştırıcısı:** Wi-Fi (WlanAPI), Core Audio uygulama bazlı ses karıştırıcısı, DDC/CI harici monitör parlaklığı ve Windows Gece Işığı (Night Light).
- **24 Masaüstü Widget'ı & Çift Tonlu Duvar Kağıdı Paleti:** Çarpışmasız manyetik yerleşim ve duvar kağıdına göre otomatik cam gradyanı.
- **10 Dil Desteği:** `ar`, `de`, `en`, `es`, `fr`, `ja`, `pt-BR`, `ru`, `tr`, `zh-CN` (EXE içine gömülü kaynaklar).
- **Güvenli Otomatik Güncelleme:** GitHub Releases üzerinden telemetrisiz sürüm kontrolü, SHA-256 doğrulama ve başarısız açılışta otomatik geri alma (MSIX/Store modunda otomatik devre dışı).

## Klasör Yapısı

- `shell/SertachUI/` — `.NET 10` (`net10.0-windows10.0.19041.0`, `PerMonitorV2`, `SelfContained`, `PublishSingleFile`) WPF kabuğu:
  - `Windows/` — Üst bar, Dock, Masaüstü yüzeyi, Başlat, Arama, `Alt+Tab`, `Win+V` Pano, Dinamik Ada, Ekran Görüntüsü Çizici, Kontrol Merkezi, Ayarlar ve Widget Kütüphanesi.
  - `Widgets/` — 24 native WPF masaüstü widget'ı.
  - `Services/` — Win32/Shell32/AppBar, WlanAPI, Core Audio, WinRT GSMTC, DDC/CI, OTP, Pano/Stash, Duvar Kağıdı Paleti ve Güncelleme servisleri.
  - `Locales/` — 10 gömülü dil dosyası (UTF-8, BOM'suz).
  - `Assets/` — Uygulama simgesi ve logolar.
- Başlangıç günlüğü: `%LOCALAPPDATA%\sertachUI\sertachui.log`

## Derleme, Yayın ve Çalıştırma

Windows PowerShell 5.1 üzerinden:

```powershell
# 1. Çalışan kabuğu durdur (dosya kilidini önlemek için)
Get-Process SertachUI -ErrorAction SilentlyContinue | Stop-Process -Force

# 2. Release derleme
dotnet build shell\SertachUI\sertachUI.csproj -c Release --nologo

# 3. Tek dosya EXE yayınlama (publish\SertachUI.exe)
dotnet publish shell\SertachUI\sertachUI.csproj -c Release -o publish --nologo

# 4. Çalıştırma
Set-Location shell\SertachUI; dotnet run -c Release --no-build
```

VS Code kullanıcıları `.vscode\tasks.json` içindeki **Build Sertach UI Release**, **Run Sertach UI Release**, **Build Sertach UI EXE**, **Run Sertach UI EXE** ve **Stop Sertach UI** görevlerini doğrudan çalıştırabilir.

## Güvenlik ve Acil Çıkış

- **Acil kurtarma kısayolu:** `Ctrl + Alt + Shift + R` — Windows görev çubuğunu anında geri getirir ve Sertach UI'yi güvenli biçimde kapatır.
- **Kısayollar:** `Win` (Başlat), `Alt + Space` (Arama), `Alt + Tab` (Pencere değiştirici), `Win + V` (Pano geçmişi).
