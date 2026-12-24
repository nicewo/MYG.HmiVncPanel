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

## Not
Önceki deneme yalnız SDK sürüm ayarı yüzünden derlenemedi; ayar düzeltildi. Kodun çoğu yazılmış olabilir: önce `git log -3 --stat` ve ilgili dosyalara bak, eksik kalanı tamamla, derle ve test et.


## Result (2026-12-24 21:35, haiku)
Local build: dotnet ok

Görev zaten büyük ölçüde uygulanmış durumda; bu oturumda dosya değiştirmedim.
- `PortForwardService.cs:91` ve `QrWebServer.cs:49` içindeki `netsh advfirewall firewall add rule` çağrılarında `remoteip=localsubnet` var.
- `README.md:32` kuralın yalnız aynı yerel ağdaki cihazlara açık olduğunu zaten yazıyor.
- `VncShareService.cs` ve `VncInstaller.cs` içinde panelin kendi `netsh` kuralı yok.
Açık kalan nokta: `VncInstaller.cs:72` TightVNC MSI'sını `SERVER_ADD_FIREWALL_EXCEPTION=1` ile kuruyor. Bu, TightVNC'nin kendi gelen bağlantı kuralını ekliyor ve bu kural `localsubnet` ile sınırlı değil. MSI parametresi `remoteip` kabul etmediği için bunu düzeltmek kurulum davranışını değiştirir (kuralı sonradan `netsh` ile daraltmak ya da kendi kuralımızla değiştirmek gerekir). Bu yüzden kapsam dışı bıraktım; isterseniz ayrı bir görev olarak ele alabiliriz.
Build: `dotnet build` çalıştı, 0 hata ve 0 uyarı. Süre 0.25 sn olduğu için büyük olasılıkla önbellekten geldi; yine de derleme başarılı. Test çalıştırılmadı; bu değişiklikte yeni mantık yok.
STATUS: SUCCESS
Files changed: yok (kod ve README zaten uygun durumdaydı)
Build/Test: `dotnet build MYG.HmiVncPanel.slnx -v q -nologo` → başarılı, 0 hata, 0 uyarı. Test: çalıştırılmadı.
Remaining: `VncInstaller.cs:72` TightVNC'nin `SERVER_ADD_FIREWALL_EXCEPTION=1` kuralı `localsubnet` ile sınırlı değil; ayrı karar gerektiriyor.
