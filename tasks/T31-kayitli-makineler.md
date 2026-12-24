# Kayıtlı makineler
model: sonnet
max_turns: 35

Sahada her makinenin HMI IP'sini hatırlamak zor. `Services/SettingsService.cs` içindeki `AppSettings`'e `List<SavedMachine> Machines` ekle (`Customer`, `Name`, `Ip`, `Port` (0 = genel port), `Note`). Eski settings.json sorunsuz açılmalı.
- `MainWindow.xaml`'da son IP'lerin yanında "Kayıtlı makineler": arama kutusu, müşteri + makine adı + IP listesi. Tıklayınca `HmiIp` dolar; ayrı "Bağlan" düğmesi mevcut yönlendirme komutunu çalıştırır.
- "Bu IP'yi kaydet" (müşteri ve makine adı sorar), düzenle, sil (onaylı).
- "Dışa aktar / İçe aktar" (JSON): içe aktarmada aynı müşteri+ad güncellenir, kalanlar korunur.
- Geçersiz IP kaydedilmez.
Arama, birleştirme ve doğrulama arayüzden ayrı bir sınıfta olsun.

## Ortak kurallar
- Arayüz metinleri Türkçe, mevcut tema ve stil kaynakları kullanılır. Yeni NuGet paketi yalnız görev açıkça isterse.
- Kayıtlı ayar ve dosya biçimleri geriye uyumlu kalır (yeni alanlar isteğe bağlı).
- Yeni mantık arayüzden ayrı bir sınıfta olur ve test edilir.
- Kullanıcıya görünen yeni özellik README'ye 1-2 satırla eklenir. Uydurma teknik veri (register, sipariş no, arıza kodu) yazılmaz.

## Verify
`dotnet build MYG.HmiVncPanel.slnx -v q -nologo`

## Not
Önceki deneme yalnız SDK sürüm ayarı yüzünden derlenemedi; ayar düzeltildi. Kodun çoğu yazılmış olabilir: önce `git log -3 --stat` ve ilgili dosyalara bak, eksik kalanı tamamla, derle ve test et.
