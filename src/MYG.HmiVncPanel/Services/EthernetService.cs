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
    public List<string> AddedIps { get; set; } = [];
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
         "loopback", "pseudo", "wintun", "openvpn", "npcap", "docker", "wsl", "bluetooth"];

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
            if (VirtualHints.Any(text.Contains)) continue;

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
            sb.AppendLine($"New-NetIPAddress -InterfaceIndex $i -IPAddress '{ip}' -PrefixLength 24 -ErrorAction Continue | Out-Null");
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
        foreach (var ip in s.AddedIps)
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

    private static Task<ProcessResult> RunPs(string script, TimeSpan timeout) =>
        ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand",
             Convert.ToBase64String(Encoding.Unicode.GetBytes("$ErrorActionPreference='Continue'\n" + script))],
            timeout);
}
