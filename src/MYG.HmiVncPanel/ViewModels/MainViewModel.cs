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
    private readonly EthernetService _eth;
    private readonly DispatcherTimer _sessionTimer;

    /// <summary>Görünümün verdiği Evet/Hayır sorusu (ViewModel MessageBox'a doğrudan bağlı olmasın).</summary>
    public Func<string, bool> Confirm { get; set; } = _ => true;

    /// <summary>Görünümün açtığı şifre penceresi; vazgeçilirse null.</summary>
    public Func<string?> AskPassword { get; set; } = () => null;

    public MainViewModel(AppLog log, SettingsService settings, PortForwardService forward, VncShareService vnc, UpdateService updates,
        VncInstaller installer)
    {
        _installer = installer;
        _qr = new QrWebServer(log, () => Port);
        _eth = new EthernetService(log);
        _sessionTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, async (_, _) => await UpdateSessionsAsync(), _ui);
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
        RefreshMachines();
        VersionText = $"v{_updates.CurrentVersion}";
        IsVncInstalled = _vnc.IsInstalled;

        NetworkChange.NetworkAddressChanged += (_, _) => _ui.BeginInvoke(OnNetworkChanged);
        NetworkChange.NetworkAvailabilityChanged += (_, _) => _ui.BeginInvoke(OnNetworkChanged);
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

        var active = State != PanelState.Off;
        if (active != KeepAwake.IsOn)
        {
            KeepAwake.Set(active);
            if (active) _log.Info("Yönlendirme/paylaşım açıkken PC uyku moduna geçmeyecek.");
        }
        if (active) _sessionTimer.Start();
        else
        {
            _sessionTimer.Stop();
            SessionText = "";
        }
    }

    // ---------------- Canlı oturum (telefon bağlı mı) ----------------

    [ObservableProperty] public partial string SessionText { get; set; } = "";
    private string _lastSession = "";

    private async Task UpdateSessionsAsync()
    {
        var fwd = State == PanelState.Forwarding ? _forward.GetForwards(Port).FirstOrDefault() : null;
        var target = fwd?.TargetAddress;
        var targetPort = fwd?.TargetPort ?? Port;
        var (phones, hmiUp) = await Task.Run(() =>
            (SessionMonitor.GetPhones(Port), target is not null && SessionMonitor.IsConnectedTo(target, targetPort)));
        if (State == PanelState.Off) return;

        var text = phones.Count == 0
            ? "Telefon bağlı değil"
            : $"Telefon bağlı: {string.Join(", ", phones)}";
        if (State == PanelState.Forwarding && phones.Count > 0)
        {
            text += hmiUp ? "  ·  HMI bağlantısı var" : "  ·  HMI'ye bağlanılamıyor!";
        }
        SessionText = text;
        if (text != _lastSession)
        {
            _lastSession = text;
            _log.Write(phones.Count > 0 && (State != PanelState.Forwarding || hmiUp) ? LogLevel.Success
                       : phones.Count > 0 ? LogLevel.Error : LogLevel.Info, text);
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
            if (EthernetService.IsApplied)
            {
                _log.Warn("Önceki oturumdan kalmış ethernet ayarı geri alınıyor...");
                await _eth.RestoreAsync();
            }
            CleanupWatchdog.Start(Port, PortForwardService.FirewallRuleName, _vnc.ExePath);
            if (!_vnc.IsInstalled)
            {
                _log.Warn("TightVNC kurulu değil: pencere paylaşımı için \"TightVNC'yi indir ve kur\" butonunu kullan (HMI yönlendirmesi onsuz çalışır).");
            }
        });
        await RefreshAddressesAsync();
        RefreshEthernet();
        await EthernetService.LoadPhysicalAdaptersAsync();
        RefreshEthernet();
        await RefreshWindowsAsync();
        _ = CheckForUpdatesCoreAsync(manual: false);
        // Açılışta ağdaki VNC cihazlarını kendiliğinden bul
        await ScanAsync();
    }

    /// <summary>Kapanışta her şey kapatılır; arkada hiçbir şey çalışır kalmaz.</summary>
    public async Task ShutdownAsync()
    {
        _sessionTimer.Stop();
        KeepAwake.Set(false);
        await _eth.RestoreAsync(quiet: true);
        await _qr.StopAsync();
        await _vnc.StopAsync();
        await _forward.RemoveAsync(Port, quiet: true);
        _updates.ApplyOnExit();
    }

    /// <summary>Windows kapanış/oturum kapatma: senkron ve hızlı temizlik.</summary>
    public void ShutdownNow()
    {
        EthernetService.RestoreNow();
        _qr.StopNow();
        VncShareService.KillNow();
        _forward.RemoveNow(Port);
        _log.Info("Windows kapanıyor: yönlendirme, firewall kuralı ve paylaşım kapatıldı.");
    }

    // ---------------- HMI'ye yönlendirme ----------------

    private bool TryGetIp(out string ip)
    {
        ip = HmiIp.Trim();
        return MachineBook.IsValidIp(ip);
    }

    /// <summary>HMI tarafı port: seçili kayıtlı makinenin portu (0 değilse), yoksa genel port.</summary>
    private int HmiPortFor(string ip) =>
        SelectedMachine is { Port: > 0 } m && m.Ip.Trim() == ip ? m.Port : Port;

    private int _hmiPort;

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
        _hmiPort = HmiPortFor(ip);
        if (await _forward.AddAsync(ip, Port, _hmiPort))
        {
            _log.Success($"YÖNLENDİRME AÇIK: bu PC:{Port} → {ip}:{_hmiPort}. Telefondan aşağıdaki adreslerden birine bağlan.");
            RememberIp(ip);
            await CheckHmiPathAsync(ip);
        }
    });

    /// <summary>
    /// HMI'nin VNC portuna bu PC'den ulaşılıyor mu. Ulaşılamıyor ve HMI'nin IP'si Wi-Fi'ın ağındaysa
    /// (fabrika Wi-Fi'ı ile HMI aynı ağda, HMI ise ethernet kablosuyla PC'de) trafiği ethernet'e zorlar.
    /// </summary>
    private async Task CheckHmiPathAsync(string ip)
    {
        var hp = _hmiPort > 0 ? _hmiPort : Port;
        if (await Task.Run(() => CanConnectAsync(ip, hp)))
        {
            _log.Success($"HMI'ye ulaşılıyor ({ip}:{hp}).");
            return;
        }
        RefreshEthernet();
        if (_ethernet is { LinkUp: true } eth && EthernetService.IsOnOtherAdapterNetwork(ip, eth))
        {
            _log.Warn($"{ip} Wi-Fi ile aynı ağda ve cevap vermiyor; trafik ethernet'e yönlendiriliyor...");
            UiHangDetector.Mark("HMI yolu");
            if (await _eth.AddHmiRouteAsync(eth, ip))
            {
                await Task.Delay(1500);
                RefreshEthernet();
                _ = RefreshAddressesAsync();
                if (await Task.Run(() => CanConnectAsync(ip, hp)))
                {
                    _log.Success($"HMI'ye ethernet üzerinden ulaşılıyor ({ip}:{hp}).");
                    return;
                }
            }
            _log.Error($"{ip}:{hp} ethernet üzerinden de cevap vermiyor: kablo, HMI IP'si ya da HMI'de VNC kapalı olabilir.");
            return;
        }
        _log.Error($"{ip}:{hp} cevap vermiyor: HMI'de VNC kapalı, IP yanlış ya da ethernet IP'si HMI ağında değil ('HMI ağlarını ekle').");
    }

    private static async Task<bool> CanConnectAsync(string ip, int port)
    {
        try
        {
            using var tcp = new TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await tcp.ConnectAsync(ip, port, cts.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return false;
        }
    }

    [RelayCommand]
    private void SelectRecentIp(string? ip)
    {
        if (!string.IsNullOrEmpty(ip)) HmiIp = ip;
    }

    // ---------------- Kayıtlı makineler ----------------

    /// <summary>Makine kaydı penceresi (başlangıç değeri, başlık, doğrulayıcı); vazgeçilirse null.</summary>
    public Func<SavedMachine, string, Func<SavedMachine, string?>, SavedMachine?> AskMachine { get; set; } = (_, _, _) => null;

    /// <summary>Dışa aktarma dosyası seçici; vazgeçilirse null.</summary>
    public Func<string?> PickExportPath { get; set; } = () => null;

    /// <summary>İçe aktarma dosyası seçici; vazgeçilirse null.</summary>
    public Func<string?> PickImportPath { get; set; } = () => null;

    /// <summary>Arama sonucuna göre süzülmüş liste (ekranda görünen).</summary>
    public ObservableCollection<SavedMachine> Machines { get; } = [];

    [ObservableProperty] public partial string MachineSearch { get; set; } = "";
    [ObservableProperty] public partial SavedMachine? SelectedMachine { get; set; }
    [ObservableProperty] public partial string MachinesInfo { get; set; } = "";

    partial void OnMachineSearchChanged(string value) => RefreshMachines();

    partial void OnSelectedMachineChanged(SavedMachine? value)
    {
        if (value is not null) HmiIp = value.Ip;
    }

    private void RefreshMachines()
    {
        var all = _settings.Settings.Machines;
        var shown = MachineBook.Search(all, MachineSearch);
        var keep = SelectedMachine;
        Machines.Clear();
        foreach (var m in shown) Machines.Add(m);
        SelectedMachine = keep is not null && shown.Contains(keep) ? keep : null;
        MachinesInfo = all.Count == 0 ? "Kayıtlı makine yok" : $"{shown.Count} / {all.Count} makine";
    }

    private string? ValidateNewMachine(SavedMachine m, SavedMachine? original)
    {
        var error = MachineBook.Validate(m);
        if (error is not null) return error;
        var key = MachineBook.KeyOf(m);
        return _settings.Settings.Machines.Any(x => !ReferenceEquals(x, original) && MachineBook.KeyOf(x) == key)
            ? "Bu müşteri ve makine adıyla kayıt zaten var."
            : null;
    }

    [RelayCommand]
    private void SaveCurrentIp()
    {
        var ip = HmiIp.Trim();
        if (!MachineBook.IsValidIp(ip))
        {
            _log.Error($"Geçersiz IP adresi, kaydedilmedi: {HmiIp}");
            return;
        }
        var result = AskMachine(new SavedMachine { Ip = ip }, "Makineyi kaydet", m => ValidateNewMachine(m, null));
        if (result is null) return;
        var error = MachineBook.Save(_settings.Settings.Machines, result);
        if (error is not null) { _log.Error($"Makine kaydedilemedi: {error}"); return; }
        _settings.Save();
        _log.Success($"Makine kaydedildi: {result.Customer} / {result.Name} ({result.Ip}).");
        RefreshMachines();
    }

    [RelayCommand]
    private void EditMachine(SavedMachine? machine)
    {
        if (machine is null) return;
        var copy = MachineBook.Normalize(machine);
        var result = AskMachine(copy, "Makineyi düzenle", m => ValidateNewMachine(m, machine));
        if (result is null) return;
        var wasSelected = ReferenceEquals(SelectedMachine, machine);
        var error = MachineBook.Save(_settings.Settings.Machines, result, machine);
        if (error is not null) { _log.Error($"Makine kaydedilemedi: {error}"); return; }
        _settings.Save();
        _log.Success($"Makine güncellendi: {result.Customer} / {result.Name} ({result.Ip}).");
        SelectedMachine = null;
        RefreshMachines();
        if (wasSelected)
        {
            SelectedMachine = Machines.FirstOrDefault(x => MachineBook.KeyOf(x) == MachineBook.KeyOf(result));
        }
    }

    [RelayCommand]
    private void DeleteMachine(SavedMachine? machine)
    {
        if (machine is null) return;
        if (!Confirm($"'{machine.Customer} / {machine.Name}' ({machine.Ip}) kaydı silinsin mi?")) return;
        _settings.Settings.Machines.Remove(machine);
        _settings.Save();
        _log.Info($"Makine silindi: {machine.Customer} / {machine.Name}.");
        RefreshMachines();
    }

    [RelayCommand]
    private void ExportMachines()
    {
        var all = _settings.Settings.Machines;
        if (all.Count == 0) { _log.Warn("Dışa aktarılacak kayıtlı makine yok."); return; }
        var path = PickExportPath();
        if (path is null) return;
        try
        {
            File.WriteAllText(path, MachineBook.Export(all));
            _log.Success($"{all.Count} makine dışa aktarıldı: {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Error($"Dışa aktarılamadı: {ex.Message}");
        }
    }

    [RelayCommand]
    private void ImportMachines()
    {
        var path = PickImportPath();
        if (path is null) return;
        try
        {
            var r = MachineBook.Merge(_settings.Settings.Machines, MachineBook.Parse(File.ReadAllText(path)));
            _settings.Save();
            RefreshMachines();
            _log.Success($"İçe aktarıldı: {r.Added} yeni, {r.Updated} güncellendi" + (r.Skipped > 0 ? $", {r.Skipped} geçersiz kayıt atlandı." : "."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            _log.Error($"İçe aktarılamadı: {ex.Message}");
        }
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
            var locals = (await NetworkInfoService.GetAsync()).ToList();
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
        var hidden = EthernetService.LoadState()?.AddedIps.Select(EthernetState.IpOf).ToHashSet() ?? [];
        var shown = list.Where(a => !hidden.Contains(a.Ip)).ToList();
        // Wi-Fi ile aynı ağdaki ethernet adresine telefon ulaşamaz (paket Wi-Fi'dan gelir, cevap veren kart ethernet)
        var wifi = shown.Where(a => a.Kind == "Kablosuz").ToList();
        Addresses.Clear();
        foreach (var a in shown)
        {
            var same = a.Kind == "Kablolu" && wifi.Any(w => EthernetService.InNetwork(a.Ip, w.Ip, w.PrefixLength));
            Addresses.Add(same ? a with { Note = "Wi-Fi ile aynı ağ: telefon bu IP'yi kullanamaz, Wi-Fi IP'sini kullan" } : a);
        }
    }

    private void OnNetworkChanged()
    {
        _ = RefreshAddressesAsync();
        RefreshEthernet();
    }

    // ---------------- Ethernet (HMI tarafı) ----------------

    [ObservableProperty] public partial string EthernetTitle { get; set; } = "Ethernet";
    [ObservableProperty] public partial string EthernetDetail { get; set; } = "";
    [ObservableProperty] public partial string EthernetMessage { get; set; } = "";

    /// <summary>ok / warn / error / none — kart rengi için.</summary>
    [ObservableProperty] public partial string EthernetLevel { get; set; } = "none";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyHmiNetworksCommand))]
    public partial bool HasEthernet { get; set; }

    [ObservableProperty] public partial bool IsEthernetApplied { get; set; }

    private EthernetStatus? _ethernet;

    private void RefreshEthernet()
    {
        var all = EthernetService.GetAdapters();
        _ethernet = all.FirstOrDefault();
        ApplyHmiNetworksCommand.NotifyCanExecuteChanged();
        var state = EthernetService.LoadState();
        IsEthernetApplied = state is not null;
        HasEthernet = _ethernet is not null;
        if (_ethernet is not { } e)
        {
            EthernetTitle = "Ethernet";
            EthernetDetail = "";
            EthernetMessage = "Kablolu ethernet kartı bulunamadı (USB ethernet takılı değil olabilir).";
            EthernetLevel = "none";
            return;
        }

        EthernetTitle = e.LinkUp ? $"{e.Name}  ·  {FormatSpeed(e.SpeedMbps)}" : e.Name;
        var added = state?.AddedIps.Select(EthernetState.IpOf).ToHashSet() ?? [];
        var own = e.Addresses.Where(a => !added.Contains(a.Ip)).Select(a => $"{a.Ip}/{a.Prefix}").ToList();
        EthernetDetail = (own.Count == 0 ? "IP yok" : string.Join(", ", own)) + (e.Dhcp ? "  (DHCP)" : "  (sabit)");

        if (!e.LinkUp)
        {
            EthernetLevel = "error";
            EthernetMessage = "Kablo takılı değil ya da karşı taraf (HMI/switch) kapalı.";
        }
        else if (IsEthernetApplied)
        {
            EthernetLevel = "ok";
            var parts = new List<string>();
            var nets = state!.AddedIps.Where(x => !x.Contains('/')).Select(ip => ip[..ip.LastIndexOf('.')] + ".x").ToList();
            if (nets.Count > 0) parts.Add("HMI ağları ekli: " + string.Join(", ", nets));
            if (state.Routes.Count > 0) parts.Add("HMI yolu ethernet'te: " + string.Join(", ", state.Routes.Select(EthernetState.IpOf)));
            EthernetMessage = string.Join("  ·  ", parts);
        }
        else if (!e.HasUsableIp)
        {
            EthernetLevel = "warn";
            EthernetMessage = e.OnlyApipa
                ? "Ethernet'te gerçek IP yok (169.254.x.x). HMI'ye ulaşmak için 'HMI ağlarını ekle'."
                : "Ethernet'te IP yok. HMI'ye ulaşmak için 'HMI ağlarını ekle'.";
        }
        else
        {
            EthernetLevel = "ok";
            EthernetMessage = "Kablo bağlı. HMI farklı bir ağdaysa 'HMI ağlarını ekle'.";
        }
    }

    private static string FormatSpeed(long mbps) => mbps >= 1000 ? $"{mbps / 1000.0:0.#} Gbps" : $"{mbps} Mbps";

    /// <summary>Kablo takılı değilken Windows karta IP ekletmiyor; önce HMI'yi bağla.</summary>
    private bool CanApplyHmiNetworks() => HasEthernet && _ethernet is { LinkUp: true } && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanApplyHmiNetworks))]
    private Task ApplyHmiNetworksAsync() => RunBusyAsync(async () =>
    {
        RefreshEthernet();
        if (_ethernet is not { } e) return;
        if (!e.LinkUp)
        {
            _log.Warn($"{e.Name}: kablo takılı değil ya da HMI kapalı. Önce HMI'yi ethernet'e bağla.");
            return;
        }
        if (EthernetService.IsApplied) await _eth.RestoreAsync(quiet: true);
        var ips = EthernetService.PlanAddresses(_settings.Settings.HmiSubnets);
        _log.Info($"{e.Name}: HMI ağları ekleniyor ({ips.Count} ağ)...");
        UiHangDetector.Mark("ethernet ayarı");
        if (await _eth.ApplyAsync(e, ips) == 0) return;
        // Windows adres çakışma denetimini bitirsin
        await Task.Delay(3000);
        RefreshEthernet();
        _ = RefreshAddressesAsync();
        _ = ScanAfterBusyAsync();
    });

    private async Task ScanAfterBusyAsync()
    {
        while (IsBusy) await Task.Delay(200);
        await ScanAsync();
    }

    [RelayCommand]
    private Task RestoreEthernetAsync() => RunBusyAsync(async () =>
    {
        UiHangDetector.Mark("ethernet geri alma");
        await _eth.RestoreAsync();
        await Task.Delay(1500);
        RefreshEthernet();
        _ = RefreshAddressesAsync();
    });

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
        await _eth.RestoreAsync(quiet: true);
        await _qr.StopAsync();
        _updates.ApplyAndRestart();
    }
}
