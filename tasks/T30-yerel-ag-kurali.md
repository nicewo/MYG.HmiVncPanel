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
