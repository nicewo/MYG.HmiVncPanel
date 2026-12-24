# HMI VNC Paneli

Telefondaki VNC uygulamasıyla sahadaki HMI'ye **bu PC üzerinden** bağlanmak ve gerektiğinde bu PC'deki **tek bir pencereyi** telefona paylaşmak için küçük bir Windows aracı. `legacy/` klasöründeki `.bat` / `.cmd` panellerin WPF sürümü.

```
telefon (VNC istemcisi) ──► bu PC:5900 ──netsh portproxy──► HMI:5900
```

## Kurulum

[Releases](https://github.com/nicewo/MYG.HmiVncPanel/releases/latest) sayfasından **`MYG.HmiVncPanel-win-Setup.exe`** indirip çalıştır. Kurulum yönetici izni istemez (kullanıcı klasörüne kurulur); program açılırken UAC ile yönetici iznini ister. Port yönlendirme ve firewall kuralı için bu izin şart.

Açılışta internet varsa GitHub'daki son sürüm denetlenir, arka planda indirilir. Üstte turuncu bant çıkınca **Şimdi yeniden başlat ve kur** → güncellenir. Basmazsan panel kapanınca sessizce kurulur.

## Ne yapar

| Bölüm | İş |
|---|---|
| **HMI'ye yönlendir** | `netsh interface portproxy add v4tov4 listenaddress=0.0.0.0 listenport=5900 connectaddress=<HMI> connectport=5900` + `HMI_VNC` adlı gelen bağlantı firewall kuralı. IP Yardımcısı (iphlpsvc) servisi kapalıysa açılır (portproxy onsuz çalışmaz). Son kullanılan IP'ler hatırlanır. **Kayıtlı makineler:** IP müşteri + makine adıyla kaydedilir, arama kutusundan seçilip **Bağlan** ile yönlendirilir; düzenle/sil ve JSON dışa/içe aktarma (aynı müşteri+ad güncellenir) vardır. |
| **Ağdaki VNC cihazları (Tara)** | Açılışta ve **Tara** butonuyla bu PC'nin bağlı olduğu kablolu/kablosuz ağlarda 5900 portu açık cihazlar bulunur (en fazla /22, sanal/VPN ağlar hariç, bu PC hariç). Cihaz "RFB" karşılama satırı gönderiyorsa VNC olduğu doğrulanır (yeşil). Hostname'i olanlar önce, sonra IP sırası. Tıkla = o cihaza yönlendir. |
| **Ping + port testi** | HMI'ye 4 ping, ardından 5900 portuna 2 sn'lik TCP bağlantı denemesi (HMI'de VNC sunucusu açık mı). |
| **Pencere paylaş (TightVNC)** | `tvnserver -run` + `tvnserver -controlapp -sharewindow "<başlık>"`. Yalnız seçilen pencere görünür. TightVNC servis olarak çalışıyorsa sorup durdurur ve devre dışı bırakır; TightVNC hiç yoksa indirip kurar. |
| **Telefondan bağlanılacak adres** | Bu PC'nin IPv4 adresleri; kablolu/kablosuz/sanal ve bağlı Wi-Fi ağ adıyla. Tıkla = panoya kopyala. **QR** butonu: telefon kamerasıyla okut → panelin yerel sayfası (`http://PC-IP:5980/`) açılır ve RealVNC Viewer'ı bu PC'nin adresiyle başlatır (Android: Chrome `intent://…;package=com.realvnc.viewer.android`, iPhone: `com.realvnc.vncviewer.connect://`). Kameralar `vnc://` gibi uygulama linklerini doğrudan açmadığı için bu ara sayfa gerekli; internet istemez. Sayfa için `HMI_VNC_QR` firewall kuralı açılır, panel kapanınca silinir. Şifreyi RealVNC sorar. Ağ değişince liste kendiliğinden yenilenir. |
| **Ethernet (HMI tarafı)** | Kablolu kartın durumu: kablo takılı mı, hız, IP'ler (DHCP/sabit). Kablo yoksa kırmızı, yalnız `169.254.x.x` ya da hiç IP yoksa sarı uyarı. **HMI ağlarını ekle**: karta yaygın HMI ağlarından birer `.250/24` adresi eklenir (`192.168.0/1/2/10/100.x`, `10.0.0.x`; liste `settings.json` → `HmiSubnets`), ardından tarama yapılır. Wi-Fi/hotspot ağıyla çakışan ağlar atlanır, ağ geçidi eklenmez (internet/hotspot bozulmaz). DHCP'deki kart geçici olarak sabite alınır. **Eski ayara dön** ya da panel kapanınca, Windows kapanırken, panel çökerse (bekçi) veya sonraki açılışta kart eski haline döner. |
| **HMI Wi-Fi ile aynı ağdaysa** | Fabrika Wi-Fi'ı ile HMI aynı ağda, HMI ise ethernet kablosuyla PC'de: yönlendirme açılınca panel HMI'nin portunu dener. Cevap yoksa ve HMI'nin IP'si Wi-Fi ağındaysa yalnız o IP için ethernet'e host yolu (`/32`, kalıcı değil) ekler; ethernet'te o ağdan IP yoksa tek adreslik `.250/32` verir (`/24` değil: fabrika ağına giden diğer trafik Wi-Fi'da kalır). Diğer ethernet değişiklikleri gibi geri alınır. Adres listesinde Wi-Fi ile aynı ağdaki ethernet IP'si "telefon bu IP'yi kullanamaz" diye işaretlenir. |
| **Telefon bağlı göstergesi** | Yönlendirme/paylaşım açıkken durum kutusunda bağlı telefonun IP'si; yönlendirmede HMI bağlantısı da gösterilir ("HMI'ye bağlanılamıyor!" = sorun PC → HMI tarafında). Değişiklikler günlüğe yazılır. |
| **Uyku engelleme** | Yönlendirme/paylaşım açıkken Windows uyku moduna geçmez (ekran kapanabilir). Laptop kapağını kapatınca uyuma ayarı bunu geçersiz kılar. |
| **Hepsini kapat** | Yönlendirme + firewall kuralı + TightVNC. |

Yönlendirme ve paylaşım aynı portu (5900) kullandığından biri açılınca diğeri kapatılır.

Panelin açtığı firewall kuralları (`HMI_VNC`, `HMI_VNC_QR`) yalnız aynı yerel ağdaki cihazlara (`remoteip=localsubnet`) açılır; başka ağlardan erişilemez.

### Arkada hiçbir şey açık kalmaz
- Açılışta 5900'deki eski yönlendirmeler ve kalmış TightVNC kapatılır.
- Kapatınca (X dahil) her şey kapatılır.
- Panel açıkken Windows kapatılır / yeniden başlatılır / oturum kapatılırsa temizlik beklemeden yapılır (portproxy ve firewall kuralı kalıcı olduğu için yeniden başlatmadan sonra açık kalmasın).
- Program Görev Yöneticisi'nden sonlandırılır ya da çökerse gizli bir bekçi (PowerShell) temizliği yapar ve kendi de kapanır.
- Windows ile otomatik başlamaz.

## Gereksinimler
- Windows 10 / 11 x64 (.NET gömülü, ayrıca kurulum gerekmez)
- Pencere paylaşımı için **TightVNC 2.x**. Kurulu değilse panelde **TightVNC'yi indir ve kur** butonu çıkar: tightvnc.com'dan 2.8.91 (64-bit, GPL) MSI'yi indirir, GlavSoft imzasını doğrular, yalnız sunucuyu **servis olmadan** sessiz kurar ve sorduğu şifreyi kaydeder. 4.x yerine 2.8 kullanılıyor çünkü panel `-controlapp -sharewindow` komutuna dayanıyor.
- **VNC şifresi** butonu: telefondan bağlanırken sorulan şifreyi (TightVNC *Primary password*, en fazla 8 karakter) ayarlar. TightVNC'nin MSI'si servis kapalı kurulumda şifreyi kaydetmediği için şifre doğrudan `HKCU\Software\TightVNC\Server` altına yazılır. Şifre yoksa paylaşım başlamadan sorulur.

## Ayarlar ve günlük
`%AppData%\MYG TECH\HmiVncPanel\`
- `settings.json` — `Port` (varsayılan 5900), son IP'ler ve kayıtlı makineler (`Machines`)
- `panel.log` — işlem günlüğü

## Geliştirme
```
dotnet build MYG.HmiVncPanel.slnx
```
.NET 10 SDK, WPF, CommunityToolkit.Mvvm, Velopack. `main`'e her push'ta `src/` değiştiyse GitHub Actions `1.0.<çalıştırma no>` sürümünü derleyip Release olarak yayınlar; kurulu programlar bunu otomatik alır. Elle yayın: *Actions → build → Run workflow*.

Geliştirme derlemesi (kurulum dışı) güncelleme denetlemez.

## Lisans
Bu program **GPL-3.0-or-later** lisansıyla dağıtılır; metin için bkz. [LICENSE](LICENSE). Üçüncü taraf bileşenler: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

© 2026 Muhammed Yusuf Gültekin (MYG TECH)
