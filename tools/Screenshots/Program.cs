using System.IO;
using System.Windows;
using MYG.HmiVncPanel;
using MYG.HmiVncPanel.Services;
using MYG.HmiVncPanel.ViewModels;

namespace MYG.Screenshots;

/// <summary>
/// HMI VNC Paneli ekran görüntüleri. Kullanım: MYG.HmiVncPanel.Screenshots.exe &lt;çıktı klasörü&gt; [sürüm]
/// Gerçek ağ/IP/pencere bilgisi görünmez: her şey aşağıdaki demo verisidir.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var outDir = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine("docs", "screenshots"));
        var version = args.Length > 1 && !string.IsNullOrWhiteSpace(args[1]) ? args[1] : "v1.0.0";
        try
        {
            // UpdateService (Velopack) bunu bekliyor; kurulu olmayan geliştirme derlemesinde yalnızca konum bilgisini hazırlar
            Shot.Watchdog(90);
            Velopack.VelopackApp.Build().Run();
            Shot.UseResourcesOf(typeof(App).Assembly);
            // Uygulamanın kaynakları (App.xaml) yüklenir ama açılış kodu (OnStartup: gerçek pencere, ağ/port işleri) ÇALIŞMAZ
            var app = new App();
            app.InitializeComponent();
            Shot.SkipAppStartup();

            var log = new AppLog();
            var vm = new MainViewModel(log, new SettingsService(), new PortForwardService(log), new VncShareService(log),
                new UpdateService(log), new VncInstaller(log));
            // Oturum zamanlayıcısı oluşturulduğu anda çalışır ve gerçek bağlantıları yoklar: demo için durdur
            ((System.Windows.Threading.DispatcherTimer)typeof(MainViewModel)
                .GetField("_sessionTimer", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(vm)!).Stop();
            var window = new MainWindow(vm);
            var host = Shot.Adopt(window, 1100, 800);

            Demo.Common(vm, version);
            Demo.Forwarding(vm);
            Console.WriteLine("adım: görüntü alınıyor");
            Shot.Save(host, Path.Combine(outDir, "01-hmi-yonlendirme.png"));

            Demo.Sharing(vm);
            Console.WriteLine("adım: görüntü alınıyor");
            Shot.Save(host, Path.Combine(outDir, "02-pencere-paylasimi.png"));
            Environment.Exit(0);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Environment.Exit(1);
            return 1;
        }
    }
}

internal static class Demo
{
    private static readonly DateTime T0 = DateTime.Today.AddHours(9).AddMinutes(14);

    public static void Common(MainViewModel vm, string version)
    {
        vm.VersionText = version;
        vm.IsVncInstalled = true;
        vm.IsUpdateReady = false;

        vm.RecentIps.Clear();
        foreach (var ip in new[] { "192.168.10.50", "192.168.1.20", "10.0.0.15" }) vm.RecentIps.Add(ip);
        vm.HmiIp = "192.168.10.50";

        vm.Devices.Clear();
        vm.Devices.Add(new VncDevice("192.168.10.50", "HMI-HAT1", "RFB 003.008"));
        vm.Devices.Add(new VncDevice("192.168.10.51", "HMI-SIRLAMA", "RFB 003.008"));
        vm.Devices.Add(new VncDevice("192.168.10.70", null, null));
        vm.IsScanning = false;
        vm.ScanProgress = 100;
        vm.ScanStatus = "192.168.43.0/24, 192.168.10.0/24 — 3 cihaz (09:14)";

        vm.Addresses.Clear();
        vm.Addresses.Add(new LocalAddress("192.168.43.105", 24, "Kablosuz", "Wi-Fi", "Intel Wi-Fi 6 AX201", "Saha-Hotspot"));
        vm.Addresses.Add(new LocalAddress("192.168.10.200", 24, "Kablolu", "Ethernet", "Realtek USB GbE", null));

        vm.Windows.Clear();
        vm.Windows.Add(new OpenWindow(4120, "WPLSoft", "WPLSoft - Hat1_Sirlama.dvp"));
        vm.Windows.Add(new OpenWindow(5532, "DOPSoft", "DOPSoft - Operator_Panel.dop"));
        vm.Windows.Add(new OpenWindow(7712, "Siemens.Automation.Portal", "TIA Portal V19 - Laminasyon_Hatti"));
        vm.Windows.Add(new OpenWindow(8844, "MYG.Electrical", "MYG Electrical - Düz Hat Sırlama"));
        vm.Windows.Add(new OpenWindow(2210, "explorer", "Proje Dosyaları"));

        vm.HasEthernet = true;
        vm.IsEthernetApplied = true;
        vm.EthernetTitle = "Ethernet  ·  1 Gbps";
        vm.EthernetDetail = "169.254.31.7/16  (DHCP)";
        vm.EthernetLevel = "ok";
        vm.EthernetMessage = "HMI ağları ekli: 192.168.10.x, 192.168.1.x";
    }

    public static void Forwarding(MainViewModel vm)
    {
        vm.State = PanelState.Forwarding;
        vm.StateText = "Yönlendirme açık";
        vm.StateDetail = "bu PC:5900 → 192.168.10.50:5900";
        vm.SessionText = "Telefon bağlı: 192.168.43.12  ·  HMI bağlantısı var";
        vm.SelectedWindow = null;
        Logs(vm,
            (LogLevel.Info, "HMI VNC Paneli açıldı. Açılış temizliği..."),
            (LogLevel.Info, "Tarama bitti: 3 cihaz — HMI-HAT1 (192.168.10.50), HMI-SIRLAMA (192.168.10.51), 192.168.10.70"),
            (LogLevel.Success, "HMI ağları ethernet'e eklendi: 192.168.10.200/24, 192.168.1.200/24"),
            (LogLevel.Success, "HMI'ye ethernet üzerinden ulaşılıyor (192.168.10.50:5900)."),
            (LogLevel.Success, "YÖNLENDİRME AÇIK: bu PC:5900 → 192.168.10.50:5900. Telefondan aşağıdaki adreslerden birine bağlan."),
            (LogLevel.Info, "Yönlendirme/paylaşım açıkken PC uyku moduna geçmeyecek."),
            (LogLevel.Success, "Telefon bağlı: 192.168.43.12  ·  HMI bağlantısı var"));
    }

    public static void Sharing(MainViewModel vm)
    {
        vm.State = PanelState.Sharing;
        vm.StateText = "Pencere paylaşılıyor";
        vm.StateDetail = "TightVNC → DOPSoft - Operator_Panel.dop";
        vm.SessionText = "Telefon bağlı: 192.168.43.12";
        vm.SelectedWindow = vm.Windows[1];
        Logs(vm,
            (LogLevel.Info, "HMI VNC Paneli açıldı. Açılış temizliği..."),
            (LogLevel.Success, "Pencere paylaşımı hazır: listeden pencereyi seçip paylaş."),
            (LogLevel.Info, "TightVNC başlatılıyor (yalnızca seçili pencere paylaşılacak)..."),
            (LogLevel.Success, "PAYLAŞIM AÇIK: DOPSoft - Operator_Panel.dop"),
            (LogLevel.Info, "Yönlendirme/paylaşım açıkken PC uyku moduna geçmeyecek."),
            (LogLevel.Success, "Telefon bağlı: 192.168.43.12"));
    }

    private static void Logs(MainViewModel vm, params (LogLevel Level, string Message)[] lines)
    {
        vm.Logs.Clear();
        for (var i = 0; i < lines.Length; i++)
        {
            vm.Logs.Add(new LogEntry(T0.AddSeconds(i * 7), lines[i].Level, lines[i].Message));
        }
    }
}
