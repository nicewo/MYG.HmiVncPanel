# Güvenlik duvarı kuralı yalnız yerel ağa açılsın
model: haiku
max_turns: 12

`src/MYG.HmiVncPanel/Services/PortForwardService.cs` ve `Services/QrWebServer.cs` içindeki `netsh advfirewall firewall add rule` çağrılarına `"remoteip=localsubnet"` argümanını ekle. TightVNC paylaşımı için kural ekleyen başka yer varsa (`VncShareService.cs`, `VncInstaller.cs`) ona da ekle. README'de kuralın yalnız aynı ağdaki cihazlara açık olduğunu bir cümleyle yaz. Başka davranış değişmez.

## Ortak kurallar
- Arayüz metinleri Türkçe, mevcut tema ve stil kaynakları kullanılır. Yeni NuGet paketi yalnız görev açıkça isterse.
- Kayıtlı ayar ve dosya biçimleri geriye uyumlu kalır (yeni alanlar isteğe bağlı).
- Yeni mantık arayüzden ayrı bir sınıfta olur ve test edilir.
- Kullanıcıya görünen yeni özellik README'ye 1-2 satırla eklenir. Uydurma teknik veri (register, sipariş no, arıza kodu) yazılmaz.

## Verify
`dotnet build MYG.HmiVncPanel.slnx -v q -nologo`


## BLOCKED (2026-12-24 21:24)
`remoteip=localsubnet` ve README cümlesi zaten yerindeydi. Doğrulama build'i çalıştırılamadı, çünkü `dotnet build` izin verilmediği için engellendi.
- `PortForwardService.cs:90` ve `QrWebServer.cs:49`: `add rule` çağrılarında `remoteip=localsubnet` var.
- `README.md:32`: `HMI_VNC` ve `HMI_VNC_QR` kurallarının yalnız aynı yerel ağdaki cihazlara açık olduğunu söyleyen cümle var.
- `VncShareService.cs` ve `VncInstaller.cs`: depoda `advfirewall` içeren başka çağrı yok. Eklenecek ek bir yer yoktu.
- `CleanupWatchdog.cs`: yalnız `delete rule` içeriyor, değişiklik gerekmedi.
Build'i yerelde çalıştırmanız gerekiyor.
STATUS: BLOCKED
Files changed: src/MYG.HmiVncPanel/Services/PortForwardService.cs, src/MYG.HmiVncPanel/Services/QrWebServer.cs, README.md (değişiklikler önceki denemeden duruyor; bu turda dosya değiştirmedim)
Build/Test: `dotnet build MYG.HmiVncPanel.slnx -v q -nologo` çalıştırılamadı, komut izni verilmedi. Kod ve README Grep ile doğrulandı. Netsh kuralının etkisi donanimda dogrulanmadi.
Remaining: Build'in sizin tarafınızda çalıştırılması gerekiyor. Başka açık iş yok.
