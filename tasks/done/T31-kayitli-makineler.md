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


## Result (2026-12-24 21:35, sonnet)
Local build: dotnet ok

Kayıtlı makineler özelliği tamamlanmış durumda. Kodun neredeyse tamamı önceki denemeden kalmıştı, ben yeni bir şey eklemedim. Derleme temiz geçti, testler de geçti. Arayüzü çalıştırıp denemedim.
- **Ayarlar:** `AppSettings.Machines` ve `SavedMachine` tanımlı. Eski `settings.json` dosyalarında `Machines` yoksa veya `null` ise boş liste olarak açılıyor (testle doğrulandı).
- **Mantık sınıfı:** `Services/MachineBook.cs` doğrulama, arama, kaydet/düzenle, birleştirme ve JSON dışa/içe aktarmayı arayüzden ayrı yapıyor. Geçersiz IP kaydedilmiyor, aynı müşteri+ad ikinci kez eklenmiyor.
- **Arayüz:** `MainWindow.xaml` içinde arama kutusu, müşteri + ad + IP listesi, "Bu IP'yi kaydet", düzenle, onaylı sil ve dışa/içe aktar var. `MachineDialog` müşteri ve makine adını soruyor. Listeden seçince `HmiIp` doluyor. Mevcut "Bağlan" yönlendirmesine dokunmadım. Port 0 ise genel port kullanılıyor.
- **Testler:** `tests/MYG.HmiVncPanel.Tests` içindeki 25 test geçti.
- **README:** Özellik 1-2 satırla eklenmiş.
STATUS: SUCCESS
Files changed: none in this run (already implemented: Services/SettingsService.cs, Services/MachineBook.cs, MachineDialog.xaml(.cs), MainWindow.xaml(.cs), ViewModels/MainViewModel.cs, tests/.../Program.cs, README.md)
Build/Test: `dotnet build MYG.HmiVncPanel.slnx -v q -nologo` → 0 uyarı, 0 hata; `dotnet run --project tests/MYG.HmiVncPanel.Tests` → tüm testler geçti
Remaining: none (arayüz elle çalıştırılıp görsel olarak denenmedi)
