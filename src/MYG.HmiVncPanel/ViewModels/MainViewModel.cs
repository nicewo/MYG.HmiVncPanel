using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MYG.HmiVncPanel.Services;

namespace MYG.HmiVncPanel.ViewModels;

public enum PanelState { Off, Forwarding, Sharing }

public sealed partial class MainViewModel : ObservableObject
{
    private const int MaxLogLines = 500;

    private readonly Dispatcher _ui = Application.Current.Dispatcher;
    private readonly AppLog _log;
    private readonly SettingsService _settings;
    private readonly PortForwardService _forward;
    private readonly VncShareService _vnc;
    private readonly UpdateService _updates;
    private readonly VncInstaller _installer;
    private readonly QrWebServer _qr;

    /// <summary>Görünümün verdiği Evet/Hayır sorusu (ViewModel MessageBox'a doğrudan bağlı olmasın).</summary>
    public Func<string, bool> Confirm { get; set; } = _ => true;

    /// <summary>Görünümün açtığı şifre penceresi; vazgeçilirse null.</summary>
    public Func<string?> AskPassword { get; set; } = () => null;

    public MainViewModel(AppLog log, SettingsService settings, PortForwardService forward, VncShareService vnc, UpdateService updates,
        VncInstaller installer)
    {
        _installer = installer;
        _qr = new QrWebServer(log, () => Port);
        _log = log;
        _settings = settings;
        _forward = forward;
        _vnc = vnc;
        _updates = updates;
        _log.Written += e => _ui.BeginInvoke(() =>
        {
            UiHangDetector.Mark("günlük satırı: " + e.Message);
            Logs.Add(e);
            while (Logs.Count > MaxLogLines) Logs.RemoveAt(0);
        });

        foreach (var ip in _settings.Settings.RecentIps) RecentIps.Add(ip);
        RecentIps.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasRecentIps));
        HmiIp = RecentIps.FirstOrDefault() ?? "";
        Port = _settings.Settings.Port;
        VersionText = $"v{_updates.CurrentVersion}";
        IsVncInstalled = _vnc.IsInstalled;

        NetworkChange.NetworkAddressChanged += (_, _) => _ui.BeginInvoke(() => _ = RefreshAddressesAsync());
    }

    // ---------------- Durum ----------------

    public ObservableCollection<LogEntry> Logs { get; } = [];
    public ObservableCollection<string> RecentIps { get; } = [];
    public ObservableCollection<OpenWindow> Windows { get; } = [];
    public ObservableCollection<LocalAddress> Addresses { get; } = [];
    public ObservableCollection<VncDevice> Devices { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    public partial bool IsScanning { get; set; }

    [ObservableProperty] public partial string ScanStatus { get; set; } = "Henüz taranmadı";
    [ObservableProperty] public partial double ScanProgress { get; set; }

    public int Port { get; }

    [ObservableProperty] public partial string VersionText { get; set; } = "";
    [ObservableProperty] public partial PanelState State { get; set; }
    [ObservableProperty] public partial string StateText { get; set; } = "Kapalı";
    [ObservableProperty] public partial string StateDetail { get; set; } = "Paylaşım ve yönlendirme yok";
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVncMissing))]
    public partial bool IsVncInstalled { get; set; }

    public bool IsVncMissing => !IsVncInstalled;

    public bool HasRecentIps => RecentIps.Count > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartForwardCommand), nameof(TestHmiCommand))]
    public partial string HmiIp { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShareWindowCommand))]
    public partial OpenWindow? SelectedWindow { get; set; }

    [ObservableProperty] public partial bool IsUpdateReady { get; set; }
    [ObservableProperty] public partial string UpdateText { get; set; } = "";

    public bool CanEdit => !IsBusy;

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanEdit));
        StartForwardCommand.NotifyCanExecuteChanged();
        StopAllCommand.NotifyCanExecuteChanged();
        TestHmiCommand.NotifyCanExecuteChanged();
        ShareWindowCommand.NotifyCanExecuteChanged();
    }

    private void RefreshState()
    {
        var forwards = _forward.GetForwards(Port);
        if (forwards.Count > 0)
        {
            State = PanelState.Forwarding;
            StateText = "Yönlendirme açık";
            StateDetail = string.Join("   ", forwards.Select(f => $"bu PC:{f.ListenPort} → {f.TargetAddress}:{f.TargetPort}"));
        }
        else if (VncShareService.IsRunning)
        {
            State = PanelState.Sharing;
            StateText = "Pencere paylaşılıyor";
            StateDetail = _sharedTitle is null ? "TightVNC çalışıyor" : $"TightVNC → {_sharedTitle}";
        }
        else
        {
            State = PanelState.Off;
            StateText = "Kapalı";
            StateDetail = "Paylaşım ve yönlendirme yok";
        }
    }

    private string? _sharedTitle;

    private async Task RunBusyAsync(Func<Task> action)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            _log.Error($"Beklenmeyen hata: {ex.Message}");
        }
        finally
        {
            RefreshState();
            IsBusy = false;
        }
    }

    // ---------------- Açılış / kapanış ----------------

    /// <summary>Açılış temizliği: eski yönlendirmeler ve kalmış TightVNC kapatılır (eski .cmd ile aynı).</summary>
    public async Task InitializeAsync()
    {
        await RunBusyAsync(async () =>
        {
            _log.Info($"HMI VNC Paneli {VersionText} açıldı. Açılış temizliği...");
            var removed = await _forward.RemoveAsync(Port, quiet: true);
            if (removed.Count > 0)
            {
                _log.Warn($"Önceden kalmış {removed.Count} yönlendirme kapatıldı: {string.Join(", ", removed)}");
            }
            await _vnc.StopAsync();
            await _qr.StopAsync(); // önceki oturumdan kalmış QR firewall kuralı
            CleanupWatchdog.Start(Port, PortForwardService.FirewallRuleName, _vnc.ExePath);
            if (!_vnc.IsInstalled)
            {
                _log.Warn("TightVNC kurulu değil: pencere paylaşımı için \"TightVNC'yi indir ve kur\" butonunu kullan (HMI yönlendirmesi onsuz çalışır).");
            }
        });
        await RefreshAddressesAsync();
        await RefreshWindowsAsync();
        _ = CheckForUpdatesCoreAsync(manual: false);
        // Açılışta ağdaki VNC cihazlarını kendiliğinden bul
        await ScanAsync();
    }

    /// <summary>Kapanışta her şey kapatılır; arkada hiçbir şey çalışır kalmaz.</summary>
    public async Task ShutdownAsync()
    {
        await _qr.StopAsync();
        await _vnc.StopAsync();
        await _forward.RemoveAsync(Port, quiet: true);
        _updates.ApplyOnExit();
    }

    /// <summary>Windows kapanış/oturum kapatma: senkron ve hızlı temizlik.</summary>
    public void ShutdownNow()
    {
        _qr.StopNow();
        VncShareService.KillNow();
        _forward.RemoveNow(Port);
        _log.Info("Windows kapanıyor: yönlendirme, firewall kuralı ve paylaşım kapatıldı.");
    }

    // ---------------- HMI'ye yönlendirme ----------------

    private bool TryGetIp(out string ip)
    {
        ip = HmiIp.Trim();
        return IPAddress.TryParse(ip, out var a) && a.AddressFamily == AddressFamily.InterNetwork && ip.Count(c => c == '.') == 3;
    }

    private bool CanUseIp() => !IsBusy && !string.IsNullOrWhiteSpace(HmiIp);

    [RelayCommand(CanExecute = nameof(CanUseIp))]
    private Task StartForwardAsync() => RunBusyAsync(async () =>
    {
        if (!TryGetIp(out var ip))
        {
            _log.Error($"Geçersiz IP adresi: {HmiIp}");
            return;
        }
        if (VncShareService.IsRunning)
        {
            _log.Warn("TightVNC açık; yönlendirme için kapatılıyor.");
            await _vnc.StopAsync();
            _sharedTitle = null;
        }
        await _forward.RemoveAsync(Port, quiet: true);
        if (await _forward.AddAsync(ip, Port))
        {
            _log.Success($"YÖNLENDİRME AÇIK: bu PC:{Port} → {ip}:{Port}. Telefondan aşağıdaki adreslerden birine bağlan.");
            RememberIp(ip);
        }
    });

    [RelayCommand]
    private void SelectRecentIp(string? ip)
    {
        if (!string.IsNullOrEmpty(ip)) HmiIp = ip;
    }

    private void RememberIp(string ip)
    {
        _settings.RememberIp(ip);
        var i = RecentIps.IndexOf(ip);
        if (i != 0)
        {
            if (i > 0) RecentIps.RemoveAt(i);
            RecentIps.Insert(0, ip);
        }
        HmiIp = ip;
    }

    private bool CanStop() => !IsBusy;

    /// <summary>Yönlendirmeyi, firewall kuralını ve varsa paylaşımı kapatır.</summary>
    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task StopAllAsync() => RunBusyAsync(async () =>
    {
        var removed = await _forward.RemoveAsync(Port);
        var wasSharing = VncShareService.IsRunning;
        await _vnc.StopAsync();
        _sharedTitle = null;
        if (wasSharing) _log.Warn("Pencere paylaşımı kapatıldı.");
        if (removed.Count == 0 && !wasSharing)
        {
            _log.Info("Açık yönlendirme yoktu (firewall kuralı da temizlendi).");
        }
    });

    [RelayCommand(CanExecute = nameof(CanUseIp))]
    private Task TestHmiAsync() => RunBusyAsync(async () =>
    {
        if (!TryGetIp(out var ip))
        {
            _log.Error($"Geçersiz IP adresi: {HmiIp}");
            return;
        }
        if (await HmiTester.RunAsync(ip, Port, _log))
        {
            RememberIp(ip);
        }
    });

    [RelayCommand]
    private async Task ListForwardsAsync()
    {
        var text = await _forward.ShowAllAsync();
        _log.Info("Mevcut yönlendirmeler (netsh):" + Environment.NewLine + text);
    }

    // ---------------- Ağ taraması ----------------

    private bool CanScan() => !IsScanning;

    /// <summary>Ağdaki VNC portu açık cihazları bulur (bu PC hariç).</summary>
    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync()
    {
        IsScanning = true;
        ScanProgress = 0;
        try
        {
            if (Addresses.Count == 0) await RefreshAddressesAsync();
            var locals = Addresses.ToList();
            var nets = VncScanner.DescribeNetworks(locals);
            if (nets.Count == 0)
            {
                ScanStatus = "Taranacak ağ yok (kablolu/kablosuz bağlantı bulunamadı)";
                return;
            }
            var netText = string.Join(", ", nets);
            ScanStatus = $"Taranıyor: {netText}";
            var progress = new Progress<(int Done, int Total)>(p =>
            {
                if (!IsScanning) return; // tarama bittikten sonra gelen geç rapor sonucu ezmesin
                ScanProgress = p.Total == 0 ? 100 : p.Done * 100.0 / p.Total;
                ScanStatus = $"Taranıyor: {netText}  ({p.Done}/{p.Total})";
            });
            UiHangDetector.Mark("tarama");
            var found = await Task.Run(() => VncScanner.ScanAsync(locals, Port, progress, CancellationToken.None));
            UiHangDetector.Mark("tarama sonucu listeye ekleniyor");
            Devices.Clear();
            foreach (var d in found) Devices.Add(d);
            ScanStatus = found.Count == 0
                ? $"{netText} — {Port} portu açık cihaz bulunamadı ({DateTime.Now:HH:mm})"
                : $"{netText} — {found.Count} cihaz ({DateTime.Now:HH:mm})";
            _log.Info(found.Count == 0
                ? $"Tarama bitti: {netText} ağında {Port} portu açık cihaz yok."
                : $"Tarama bitti: {found.Count} cihaz — " + string.Join(", ", found.Select(d => d.HostName is null ? d.Ip : $"{d.HostName} ({d.Ip})")));
        }
        catch (Exception ex)
        {
            ScanStatus = "Tarama hatası";
            _log.Error($"Tarama hatası: {ex.Message}");
        }
        finally
        {
            ScanProgress = 100;
            IsScanning = false;
        }
    }

    /// <summary>Listeden tıklanan cihaza doğrudan yönlendir.</summary>
    [RelayCommand]
    private async Task ForwardToDeviceAsync(VncDevice? d)
    {
        if (d is null || IsBusy) return;
        HmiIp = d.Ip;
        await StartForwardAsync();
    }

    // ---------------- Pencere paylaşımı (TightVNC) ----------------

    private bool _refreshingWindows;

    [RelayCommand]
    private async Task RefreshWindowsAsync()
    {
        if (_refreshingWindows) return;
        _refreshingWindows = true;
        IReadOnlyList<OpenWindow> list;
        try
        {
            UiHangDetector.Mark("pencere listesi");
            list = await Task.Run(VncShareService.GetOpenWindows);
        }
        finally
        {
            _refreshingWindows = false;
        }
        var keep = SelectedWindow;
        Windows.Clear();
        foreach (var w in list) Windows.Add(w);
        SelectedWindow = Windows.FirstOrDefault(w => w.ProcessId == keep?.ProcessId && w.Title == keep?.Title)
                         ?? Windows.FirstOrDefault(w => w.ProcessId == keep?.ProcessId);
    }

    private bool CanShare() => !IsBusy && SelectedWindow is not null;

    [RelayCommand(CanExecute = nameof(CanShare))]
    private Task ShareWindowAsync() => RunBusyAsync(async () =>
    {
        if (!_vnc.IsInstalled)
        {
            _log.Error("TightVNC kurulu değil. Önce \"TightVNC'yi indir ve kur\" butonunu kullan.");
            return;
        }
        if (VncShareService.IsServiceRunning())
        {
            if (!Confirm("TightVNC Windows servisi olarak çalışıyor (her açılışta kendiliğinden başlar).\n\nDurdurulup devre dışı bırakılsın mı?"))
            {
                return;
            }
            if (!await _vnc.StopAndDisableServiceAsync()) return;
        }
        if (_forward.GetForwards(Port).Count > 0)
        {
            _log.Warn("HMI yönlendirmesi açık; paylaşım için kapatılıyor.");
            await _forward.RemoveAsync(Port);
            await Task.Delay(800);
        }
        await _vnc.StopAsync();

        if (VncShareService.IsPortListening(Port))
        {
            _log.Error($"{Port} portunu başka bir program dinliyor (başka bir VNC sunucusu olabilir). Önce onu kapat.");
            return;
        }

        if (!VncInstaller.HasPassword())
        {
            _log.Warn("VNC şifresi tanımlı değil; telefon bağlanabilsin diye şifre isteniyor.");
            var pw = AskPassword();
            if (pw is null) return;
            _installer.SetPassword(pw);
        }

        var title = SelectedWindow!.Title;
        if (await _vnc.ShareWindowAsync(title))
        {
            _sharedTitle = title;
            _log.Success($"PAYLAŞIM AÇIK: {title}");
            _log.Info("Bağlanamıyorsan şifreyi \"VNC şifresi\" butonundan yeniden ayarla.");
        }
    });

    [RelayCommand]
    private Task InstallVncAsync() => RunBusyAsync(async () =>
    {
        if (_vnc.IsInstalled)
        {
            IsVncInstalled = true;
            return;
        }
        if (!Confirm($"TightVNC {VncInstaller.Version} resmi siteden (tightvnc.com, birkaç MB) indirilip kurulsun mu?\n\n" +
                     "Yalnız sunucu kurulur, Windows servisi OLARAK KURULMAZ (her açılışta kendiliğinden başlamaz)."))
        {
            return;
        }
        var pw = AskPassword();
        if (pw is null)
        {
            _log.Info("TightVNC kurulumundan vazgeçildi (şifre girilmedi).");
            return;
        }
        if (!await _installer.InstallAsync()) return;

        // Ne olur ne olmaz: servis olarak kaydolduysa kapat
        if (VncShareService.IsServiceRunning()) await _vnc.StopAndDisableServiceAsync();
        await _vnc.StopAsync();
        _installer.SetPassword(pw);
        IsVncInstalled = _vnc.IsInstalled;
        if (IsVncInstalled) _log.Success("Pencere paylaşımı hazır: listeden pencereyi seçip paylaş.");
        else _log.Error("Kurulum bitti ama tvnserver.exe bulunamadı.");
    });

    [RelayCommand]
    private async Task SetVncPasswordAsync()
    {
        var pw = AskPassword();
        if (pw is null) return;
        _installer.SetPassword(pw);
        await _vnc.ReloadAsync();
    }

    // ---------------- Bu PC'nin adresleri ----------------

    [RelayCommand]
    private async Task RefreshAddressesAsync()
    {
        UiHangDetector.Mark("adres listesi");
        var list = await NetworkInfoService.GetAsync();
        Addresses.Clear();
        foreach (var a in list) Addresses.Add(a);
    }

    [RelayCommand]
    private void CopyAddress(LocalAddress? a)
    {
        if (a is null) return;
        try
        {
            Clipboard.SetText(a.Ip);
            _log.Info($"{a.Ip} panoya kopyalandı.");
        }
        catch (System.Runtime.InteropServices.COMException) { }
    }

    /// <summary>QR'a konacak link (yerel bağlantı sayfası); sayfa açılamazsa null.</summary>
    public async Task<string?> GetQrUrlAsync(LocalAddress a) =>
        await _qr.EnsureStartedAsync() ? $"http://{a.Ip}:{_qr.Port}/" : null;

    // ---------------- Günlük ----------------

    [RelayCommand]
    private void ClearLog() => Logs.Clear();

    [RelayCommand]
    private void OpenDataFolder() =>
        Process.Start(new ProcessStartInfo(AppPaths.DataFolder) { UseShellExecute = true })?.Dispose();

    // ---------------- Güncelleme ----------------

    [RelayCommand]
    private Task CheckForUpdatesAsync() => CheckForUpdatesCoreAsync(manual: true);

    private async Task CheckForUpdatesCoreAsync(bool manual)
    {
        if (IsUpdateReady)
        {
            return;
        }
        // Velopack'in indirme/yama işlerinin senkron kısımları arayüzü kilitlemesin
        UiHangDetector.Mark("güncelleme denetimi");
        if (await Task.Run(() => _updates.CheckAndDownloadAsync(manual)))
        {
            UpdateText = $"Yeni sürüm hazır: v{_updates.PendingVersion}";
            IsUpdateReady = true;
        }
    }

    [RelayCommand]
    private async Task RestartForUpdateAsync()
    {
        IsBusy = true;
        await _vnc.StopAsync();
        await _forward.RemoveAsync(Port, quiet: true);
        _updates.ApplyAndRestart();
    }
}
