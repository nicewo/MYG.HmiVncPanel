---
model: sonnet
max_turns: 25
---
# Lisans ve üçüncü taraf bildirimleri

Amaç: repoda ve kurulan uygulamada lisans durumu açık ve tutarlı olsun.
- Lisans: **GPL-3.0-or-later**. Metin hazır: `tasks/ref/GPL-3.0.txt`. OKUMA ve yeniden yazma; şu komutla köke taşı: `node -e "require('fs').renameSync('tasks/ref/GPL-3.0.txt','LICENSE')"` (node yoksa `python -c "import os;os.replace('tasks/ref/GPL-3.0.txt','LICENSE')"`).
- README "Lisans" bölümü: GPL-3.0-or-later, telif satırı, `LICENSE` ve `THIRD-PARTY-NOTICES.md` bağlantısı. Lisans seçilmediğini söyleyen eski metin varsa kaldır.
- `THIRD-PARTY-NOTICES.md`: kurulumla dağıtılan paketlerin adı, sürümü, lisansı, bağlantısı. Dosya varsa yalnız eksikleri tamamla. Sürümleri `Directory.Packages.props` / `.csproj` dosyalarından al; test paketleri yazılmaz.
- Bilinen lisanslar (bunları kullan, araştırma yapma): .NET Runtime / WPF / System.* / Microsoft.Data.Sqlite / DocumentFormat.OpenXml / CommunityToolkit.Mvvm / Velopack / QRCoder / PDFsharp-MigraDoc / ClosedXML = MIT; HidSharp / PdfPig / ZXing.Net / Serilog / SQLitePCLRaw = Apache-2.0; SQLite = public domain; Dirkster.AvalonDock = Ms-PL. Listede olmayan bir paketin lisansını UYDURMA: tabloya "doğrulanmadı" yaz ve Remaining'de bildir.
- Lisans dosyası ve `THIRD-PARTY-NOTICES.md` ana uygulama projesinin publish çıktısına kopyalansın (`<None Include=... CopyToPublishDirectory="PreserveNewest" Link=... />`).
- Uygulamada Hakkında penceresi veya sürüm yazan bir ayar alanı varsa oraya tek satır lisans bilgisi ekle; yoksa yeni ekran yapma.

## Ortak kurallar
- Arayüz metinleri Türkçe; mevcut stil kullanılır. Yeni NuGet paketi eklenmez.
- Telif satırı: `© 2026 Muhammed Yusuf Gültekin (MYG TECH)`. Üçüncü taraf telif/lisans bildirimleri silinmez, değiştirilmez.
- Hiçbir belgede veya commit metninde Claude/Anthropic adı geçmez.

## Verify
`dotnet build MYG.HmiVncPanel.slnx -v q -nologo`


## Result (2026-12-24 22:51, sonnet)
Local build: dotnet ok

STATUS: SUCCESS
Files changed: LICENSE (taşındı: tasks/ref/GPL-3.0.txt → LICENSE), THIRD-PARTY-NOTICES.md (yeni), README.md (Lisans bölümü eklendi), src/MYG.HmiVncPanel/MYG.HmiVncPanel.csproj (LICENSE ve THIRD-PARTY-NOTICES.md için `CopyToPublishDirectory`), src/MYG.HmiVncPanel/MainWindow.xaml (üst bilgi satırı "MYG TECH · GPL-3.0-or-later")
Build/Test: `dotnet build MYG.HmiVncPanel.slnx -v q -nologo` → 0 uyarı, 0 hata. Test çalıştırılmadı. Publish çıktısı denenmedi, yani iki dosyanın publish dizinine kopyalandığı doğrulanmadı.
Remaining: Listedeki her paketin lisansı verilen listeden alındı, "doğrulanmadı" olan yok. README'de eski "lisans seçilmedi" metni yoktu. Tabloya .NET Runtime ve WPF için "10.x" yazdım. Kesin sürümü kontrol etmedim. TightVNC 2.x (GPL) kurulumla dağıtılmıyor, kullanıcı isteğiyle indirilip kuruluyor. THIRD-PARTY-NOTICES.md'ye bunu not olarak yazdım.
