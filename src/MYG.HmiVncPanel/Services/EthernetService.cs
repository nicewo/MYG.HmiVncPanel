using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MYG.HmiVncPanel.Services;

/// <summary>PC'nin HMI tarafındaki (kablolu) bağdaştırıcısının durumu.</summary>
public sealed record EthernetStatus(
    string Id, string Name, string Description, bool LinkUp, long SpeedMbps, bool Dhcp,
    IReadOnlyList<(string Ip, int Prefix)> Addresses)
{
    public bool HasUsableIp => Addresses.Any(a => !a.Ip.StartsWith("169.254.", StringComparison.Ordinal));
    public bool OnlyApipa => Addresses.Count > 0 && !HasUsableIp;
}

/// <summary>Panelin ethernet'e eklediği adresler; kapanışta / sonraki açılışta / bekçide geri alınır.</summary>
public sealed class EthernetState
{
    public string AdapterId { get; set; } = "";
    public string AdapterName { get; set; } = "";
    public bool WasDhcp { get; set; }
    /// <summary>Eklenen adresler; "/32" ekli olanlar tek adreslik (aynı ağ durumu), diğerleri /24.</summary>
    public List<string> AddedIps { get; set; } = [];

    /// <summary>Ethernet'e zorlanan HMI host yolları (ör. "192.168.1.20/32"), yalnız çalışma anı deposunda.</summary>
    public List<string> Routes { get; set; } = [];

    public static string IpOf(string entry) => entry.Split('/')[0];
}

/// <summary>
/// Ethernet'e yaygın HMI ağlarından birer yedek IP ekler (tek karta birden çok IP), böylece HMI hangi ağda
/// olursa olsun tarama onu bulur. Ağ geçidi eklenmez: internet / hotspot yönlendirmesi bozulmaz.
/// Kart DHCP'deyse geçici olarak sabite alınır, geri alınınca DHCP'ye döner. Yapılan değişiklik
/// ethernet-state.json'a yazılır; panel kapanırken, Windows kapanırken, bekçide ya da sonraki açılışta geri alınır.
/// </summary>
public sealed class EthernetService(AppLog log)
{
    public const int HostOctet = 250;
    private static readonly string StateFile = Path.Combine(AppPaths.DataFolder, "ethernet-state.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private static readonly string[] VirtualHints =
        ["virtual", "hyper-v", "vmware", "virtualbox", "vethernet", "tap-", "tailscale", "wireguard", "zerotier",
         "loopback", "pseudo", "wintun", "openvpn", "npcap", "docker", "wsl", "bluetooth", "wi-fi direct",
         "wifi direct", "hosted network", "miniport", "kernel debug", "teredo", "isatap", "6to4", "remote ndis"];

    /// <summary>Windows'un "fiziksel" saydığı kartların GUID'leri (Get-NetAdapter -Physical). Yüklenene kadar null.</summary>
    private static HashSet<string>? _physical;

    /// <summary>Açılışta bir kez: Windows'un fiziksel kart listesi (sanal/Wi-Fi Direct kartlarını kesin eler).</summary>
    public static async Task LoadPhysicalAdaptersAsync()
    {
        var r = await RunPs("Get-NetAdapter -Physical -IncludeHidden -ErrorAction SilentlyContinue | ForEach-Object { $_.InterfaceGuid }",
            TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        var set = r.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => x.StartsWith('{')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (set.Count > 0) _physical = set;
    }

    public static EthernetState? LoadState()
    {
        try
        {
            return File.Exists(StateFile) ? JsonSerializer.Deserialize<EthernetState>(File.ReadAllText(StateFile), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void SaveState(EthernetState s) => File.WriteAllText(StateFile, JsonSerializer.Serialize(s, Json));

    private static void DeleteState()
    {
        try { File.Delete(StateFile); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public static bool IsApplied => File.Exists(StateFile);

    /// <summary>Fiziksel kablolu bağdaştırıcılar (USB ethernet dahil); bağlantısı olan önce.</summary>
    public static IReadOnlyList<EthernetStatus> GetAdapters()
    {
        var list = new List<EthernetStatus>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
                    or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit))
            {
                continue;
            }
            var text = (nic.Description + " " + nic.Name).ToLowerInvariant();
            // "Yerel Ağ Bağlantısı* 6" / "Local Area Connection* 6": Wi-Fi Direct / mobil etkin nokta sanal kartları
            if (nic.Name.Contains('*') || VirtualHints.Any(text.Contains)) continue;
            if (_physical is not null && !_physical.Contains(nic.Id)) continue;

            var props = nic.GetIPProperties();
            var addrs = props.UnicastAddresses
                .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(u => (u.Address.ToString(), u.PrefixLength))
                .ToList();
            bool dhcp;
            try { dhcp = props.GetIPv4Properties()?.IsDhcpEnabled ?? false; }
            catch (NetworkInformationException) { dhcp = false; }
            var up = nic.OperationalStatus == OperationalStatus.Up;
            list.Add(new EthernetStatus(nic.Id, nic.Name, nic.Description, up, up ? nic.Speed / 1_000_000 : 0, dhcp, addrs));
        }
        return [.. list.OrderByDescending(a => a.LinkUp).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>
    /// Verilen ağlardan (ör. "192.168.0") ethernet'e eklenecek adresler: başka bir bağdaştırıcının (Wi-Fi / hotspot)
    /// ağıyla çakışan ve ethernet'te zaten olan ağlar atlanır.
    /// </summary>
    public static List<string> PlanAddresses(IEnumerable<string> subnets)
    {
        var taken = new List<(uint Net, uint Mask)>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
        {
            foreach (var u in nic.GetIPProperties().UnicastAddresses.Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork))
            {
                if (u.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal)) continue;
                // ethernet'in kendi adresleri de "alınmış" sayılır (aynı ağı ikinci kez ekleme)
                var mask = u.PrefixLength == 0 ? 0 : uint.MaxValue << (32 - u.PrefixLength);
                taken.Add((ToUInt(u.Address) & mask, mask));
            }
        }
        var result = new List<string>();
        foreach (var s in subnets.Select(s => s.Trim()).Where(s => s.Length > 0).Distinct())
        {
            if (!IPAddress.TryParse(s + "." + HostOctet, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) continue;
            var v = ToUInt(ip);
            const uint mask24 = 0xFFFFFF00;
            // aday /24 mevcut bir ağın içinde mi, ya da mevcut (daha dar) bir ağ bu /24'ün içinde mi
            var overlaps = taken.Any(t => (v & t.Mask) == t.Net || (t.Mask >= mask24 && (t.Net & mask24) == (v & mask24)));
            if (!overlaps) result.Add(ip.ToString());
        }
        return result;
    }

    private static uint ToUInt(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    /// <summary>Yedek IP'leri ekler. Başarılıysa eklenen adres sayısı.</summary>
    public async Task<int> ApplyAsync(EthernetStatus eth, IReadOnlyList<string> ips)
    {
        if (IsApplied)
        {
            await RestoreAsync().ConfigureAwait(false);
        }
        if (ips.Count == 0)
        {
            log.Warn("Eklenecek ağ yok (hepsi Wi-Fi/hotspot ağıyla çakışıyor ya da ethernet'te zaten var).");
            return 0;
        }

        // Önce durumu yaz: arada panel kapanırsa/çökerse de geri alınabilsin
        var state = new EthernetState { AdapterId = eth.Id, AdapterName = eth.Name, WasDhcp = eth.Dhcp, AddedIps = [.. ips] };
        SaveState(state);

        var sb = new StringBuilder();
        sb.AppendLine(FindIndexScript(eth.Id));
        if (eth.Dhcp)
        {
            // DHCP'den alınmış gerçek bir adres varsa sabit olarak korunur (ağ geçidi olmadan)
            var keep = eth.Addresses.Where(a => !a.Ip.StartsWith("169.254.", StringComparison.Ordinal)).ToList();
            sb.AppendLine("Set-NetIPInterface -InterfaceIndex $i -AddressFamily IPv4 -Dhcp Disabled -ErrorAction Stop");
            sb.AppendLine("Get-NetIPAddress -InterfaceIndex $i -AddressFamily IPv4 -ErrorAction SilentlyContinue | Remove-NetIPAddress -Confirm:$false -ErrorAction SilentlyContinue");
            sb.AppendLine("Get-NetRoute -InterfaceIndex $i -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Remove-NetRoute -Confirm:$false -ErrorAction SilentlyContinue");
            foreach (var (ip, prefix) in keep)
            {
                sb.AppendLine($"New-NetIPAddress -InterfaceIndex $i -IPAddress '{ip}' -PrefixLength {prefix} -ErrorAction SilentlyContinue | Out-Null");
            }
        }
        foreach (var ip in ips)
        {
            sb.AppendLine($"New-NetIPAddress -InterfaceIndex $i -IPAddress '{ip}' -PrefixLength 24 -ErrorAction Stop | Out-Null");
        }

        var r = await RunPs(sb.ToString(), TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        if (!r.Ok)
        {
            log.Error($"Ethernet ayarlanamadı: {r.Combined}");
            await RestoreAsync().ConfigureAwait(false);
            return 0;
        }
        if (!string.IsNullOrWhiteSpace(r.Error)) log.Warn($"Ethernet: {r.Error.Trim()}");
        log.Success($"{eth.Name}: HMI ağları eklendi → {string.Join(", ", ips.Select(i => i + "/24"))}" +
                    (eth.Dhcp ? " (kart geçici olarak sabit IP'ye alındı)" : ""));
        return ips.Count;
    }

    /// <summary>IP, verilen adres/önek ağının içinde mi.</summary>
    public static bool InNetwork(string ip, string netIp, int prefix)
    {
        if (!IPAddress.TryParse(ip, out var a) || !IPAddress.TryParse(netIp, out var n)) return false;
        var mask = prefix <= 0 ? 0u : uint.MaxValue << (32 - Math.Min(prefix, 32));
        return (ToUInt(a) & mask) == (ToUInt(n) & mask);
    }

    /// <summary>Hedef, ethernet dışındaki (Wi-Fi / hotspot) açık bir bağdaştırıcının ağında mı.</summary>
    public static bool IsOnOtherAdapterNetwork(string target, EthernetStatus eth) =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.Id != eth.Id && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork && !u.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
            .Any(u => InNetwork(target, u.Address.ToString(), u.PrefixLength));

    /// <summary>
    /// HMI, Wi-Fi ile aynı ağdayken trafiğin ethernet'ten gitmesi: hedefe /32 host yolu (yalnız çalışma anı deposu).
    /// Ethernet'te o ağdan IP yoksa tek adreslik (/32) bir IP eklenir; /24 eklenmez, yoksa fabrika ağına giden
    /// diğer trafik de ethernet'e kayardı. Değişiklik durum dosyasına işlenir ve diğerleri gibi geri alınır.
    /// </summary>
    public async Task<bool> AddHmiRouteAsync(EthernetStatus eth, string target)
    {
        var state = LoadState();
        if (state is not null && state.AdapterId != eth.Id)
        {
            await RestoreAsync(quiet: true).ConfigureAwait(false);
            state = null;
        }
        var fresh = state is null;
        state ??= new EthernetState { AdapterId = eth.Id, AdapterName = eth.Name, WasDhcp = eth.Dhcp };

        var route = $"{target}/32";
        var needIp = !eth.Addresses.Any(a => !a.Ip.StartsWith("169.254.", StringComparison.Ordinal) && InNetwork(target, a.Ip, a.Prefix))
                     && !state.AddedIps.Any(e => InNetwork(target, EthernetState.IpOf(e), 24));
        string? srcIp = null;
        if (needIp)
        {
            var net = target[..target.LastIndexOf('.')];
            var mine = NetworkInterface.GetAllNetworkInterfaces().SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(u => u.Address.ToString()).ToHashSet();
            srcIp = new[] { 250, 249, 248, 247 }.Select(h => $"{net}.{h}").First(c => c != target && !mine.Contains(c));
            state.AddedIps.Add($"{srcIp}/32");
        }
        if (!state.Routes.Contains(route)) state.Routes.Add(route);
        SaveState(state);

        var sb = new StringBuilder();
        sb.AppendLine(FindIndexScript(eth.Id));
        if (needIp && eth.Dhcp)
        {
            var keep = eth.Addresses.Where(a => !a.Ip.StartsWith("169.254.", StringComparison.Ordinal)).ToList();
            sb.AppendLine("Set-NetIPInterface -InterfaceIndex $i -AddressFamily IPv4 -Dhcp Disabled -ErrorAction Stop");
            sb.AppendLine("Get-NetIPAddress -InterfaceIndex $i -AddressFamily IPv4 -ErrorAction SilentlyContinue | Remove-NetIPAddress -Confirm:$false -ErrorAction SilentlyContinue");
            sb.AppendLine("Get-NetRoute -InterfaceIndex $i -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Remove-NetRoute -Confirm:$false -ErrorAction SilentlyContinue");
            foreach (var (ip, prefix) in keep)
            {
                sb.AppendLine($"New-NetIPAddress -InterfaceIndex $i -IPAddress '{ip}' -PrefixLength {prefix} -ErrorAction SilentlyContinue | Out-Null");
            }
        }
        if (srcIp is not null)
        {
            sb.AppendLine($"New-NetIPAddress -InterfaceIndex $i -IPAddress '{srcIp}' -PrefixLength 32 -ErrorAction Stop | Out-Null");
        }
        sb.AppendLine($"Remove-NetRoute -InterfaceIndex $i -DestinationPrefix '{route}' -Confirm:$false -ErrorAction SilentlyContinue");
        sb.AppendLine($"New-NetRoute -InterfaceIndex $i -DestinationPrefix '{route}' -NextHop '0.0.0.0' -RouteMetric 1 -PolicyStore ActiveStore -ErrorAction Stop | Out-Null");

        var r = await RunPs(sb.ToString(), TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        if (!r.Ok || r.Output.Contains("ADAPTOR_YOK", StringComparison.Ordinal))
        {
            log.Error($"HMI yolu ethernet'e alınamadı: {r.Combined}");
            if (fresh) await RestoreAsync(quiet: true).ConfigureAwait(false);
            return false;
        }
        log.Success($"{target} için trafik {eth.Name} üzerinden gidiyor" +
                    (srcIp is null ? "." : $" (ethernet'e {srcIp}/32 eklendi{(eth.Dhcp ? ", kart geçici olarak sabit IP'de" : "")})."));
        return true;
    }

    /// <summary>Panelin yaptığı değişikliği geri alır (durum dosyası yoksa bir şey yapmaz).</summary>
    public async Task<bool> RestoreAsync(bool quiet = false)
    {
        var s = LoadState();
        if (s is null) return false;
        var r = await RunPs(RestoreScript(s), TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        if (r.Output.Contains("ADAPTOR_YOK", StringComparison.Ordinal))
        {
            if (!quiet) log.Warn($"{s.AdapterName} bulunamadı (USB ethernet çıkarılmış olabilir); takılınca geri alınacak.");
            return false;
        }
        DeleteState();
        if (!quiet)
        {
            if (r.Ok) log.Success($"{s.AdapterName}: ethernet eski ayarına döndü" + (s.WasDhcp ? " (DHCP)." : "."));
            else log.Error($"{s.AdapterName}: eski ayara dönerken hata: {r.Combined}");
        }
        return true;
    }

    /// <summary>Windows kapanırken / --restore-network ile: beklemeli, senkron.</summary>
    public static void RestoreNow()
    {
        var s = LoadState();
        if (s is null) return;
        var r = RunPs(RestoreScript(s), TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        if (!r.Output.Contains("ADAPTOR_YOK", StringComparison.Ordinal)) DeleteState();
    }

    private static string FindIndexScript(string adapterId) => $$"""
        $a = Get-NetAdapter -IncludeHidden -ErrorAction SilentlyContinue | Where-Object { $_.InterfaceGuid -eq '{{adapterId}}' } | Select-Object -First 1
        if (-not $a) { 'ADAPTOR_YOK'; exit 0 }
        $i = $a.ifIndex
        """;

    private static string RestoreScript(EthernetState s)
    {
        var sb = new StringBuilder();
        sb.AppendLine(FindIndexScript(s.AdapterId));
        foreach (var route in s.Routes)
        {
            sb.AppendLine($"Remove-NetRoute -InterfaceIndex $i -DestinationPrefix '{route}' -Confirm:$false -ErrorAction SilentlyContinue");
        }
        foreach (var ip in s.AddedIps.Select(EthernetState.IpOf))
        {
            sb.AppendLine($"Remove-NetIPAddress -InterfaceIndex $i -IPAddress '{ip}' -Confirm:$false -ErrorAction SilentlyContinue");
        }
        if (s.WasDhcp)
        {
            sb.AppendLine("Get-NetIPAddress -InterfaceIndex $i -AddressFamily IPv4 -ErrorAction SilentlyContinue | Remove-NetIPAddress -Confirm:$false -ErrorAction SilentlyContinue");
            sb.AppendLine("Set-NetIPInterface -InterfaceIndex $i -AddressFamily IPv4 -Dhcp Enabled -ErrorAction Stop");
        }
        return sb.ToString();
    }

    private static async Task<ProcessResult> RunPs(string script, TimeSpan timeout)
    {
        var r = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand",
             Convert.ToBase64String(Encoding.Unicode.GetBytes("$ErrorActionPreference='Continue'\n$ProgressPreference='SilentlyContinue'\n" + script))],
            timeout).ConfigureAwait(false);
        return r with { Error = CleanPsError(r.Error) };
    }

    /// <summary>
    /// powershell -EncodedCommand hataları "#&lt; CLIXML" biçiminde yazar; günlükte okunur olsun diye yalnız hata
    /// satırlarını düz metne çevirir (ör. "New-NetIPAddress : Eleman bulunamadı.").
    /// </summary>
    internal static string CleanPsError(string err)
    {
        if (!err.Contains("CLIXML", StringComparison.Ordinal)) return err.Trim();
        var lines = System.Text.RegularExpressions.Regex.Matches(err, "<S S=\"Error\">(.*?)</S>")
            .Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)
                .Replace("_x000D_", "", StringComparison.Ordinal).Replace("_x000A_", "", StringComparison.Ordinal).Trim())
            .Where(l => l.Length > 0)
            .ToList();
        // Asıl mesaj "Komut-Adı : açıklama" satırıdır; konum/kategori satırları atılır
        var main = lines.Where(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^[A-Za-z]+-[A-Za-z]+ : ")).Distinct().ToList();
        return string.Join(" | ", main.Count > 0 ? main : lines);
    }
}
