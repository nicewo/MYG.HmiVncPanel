using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace MYG.HmiVncPanel.Services;

public sealed record LocalAddress(string Ip, int PrefixLength, string Kind, string Alias, string Description, string? Ssid)
{
    /// <summary>Uyarı (ör. Wi-Fi ile aynı ağdaki ethernet adresi).</summary>
    public string? Note { get; init; }

    public string Detail => (Ssid is null ? $"{Kind} · {Alias}" : $"{Kind} · {Alias} · ağ: {Ssid}") + (Note is null ? "" : $"  ⚠ {Note}");

    /// <summary>Fiziksel bağdaştırıcılar üstte, sanal/VPN altta.</summary>
    public bool IsVirtual => Kind == "Sanal/VPN";

    public int SortOrder => Kind switch { "Kablosuz" => 0, "Kablolu" => 1, "Diğer" => 2, _ => 3 };
}

/// <summary>Telefondan bağlanılacak bu PC'nin IPv4 adresleri (bağdaştırıcı türü ve Wi-Fi ağ adıyla).</summary>
public static partial class NetworkInfoService
{
    private static readonly string[] VirtualHints =
        ["virtual", "hyper-v", "vmware", "virtualbox", "vethernet", "tap-", "tap ", "tailscale", "wireguard",
         "zerotier", "loopback", "pseudo", "wintun", "openvpn", "npcap", "docker", "wsl"];

    public static async Task<IReadOnlyList<LocalAddress>> GetAsync()
    {
        var ssids = await GetWifiSsidsAsync().ConfigureAwait(false);
        var list = new List<LocalAddress>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }
            foreach (var ua in nic.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork)
                {
                    continue;
                }
                var ip = ua.Address.ToString();
                if (ip.StartsWith("127.", StringComparison.Ordinal) || ip.StartsWith("169.254.", StringComparison.Ordinal))
                {
                    continue;
                }
                var text = (nic.Description + " " + nic.Name).ToLowerInvariant();
                var kind = VirtualHints.Any(text.Contains) ? "Sanal/VPN"
                    : nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Kablosuz"
                    : nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
                        or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx ? "Kablolu"
                    : "Diğer";
                ssids.TryGetValue(nic.Name, out var ssid);
                list.Add(new LocalAddress(ip, ua.PrefixLength, kind, nic.Name, nic.Description, ssid));
            }
        }
        return [.. list.OrderBy(a => a.SortOrder).ThenBy(a => a.Alias, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Kablosuz bağdaştırıcı adı → bağlı olduğu ağ (SSID). Türkçe ("Ad") ve İngilizce ("Name") çıktı.</summary>
    private static async Task<Dictionary<string, string>> GetWifiSsidsAsync()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var r = await ProcessRunner.RunAsync(ProcessRunner.Sys("netsh.exe"), ["wlan", "show", "interfaces"], TimeSpan.FromSeconds(5))
            .ConfigureAwait(false);
        string? name = null;
        foreach (var line in r.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var m = NameLine().Match(line);
            if (m.Success)
            {
                name = m.Groups[1].Value.Trim();
                continue;
            }
            m = SsidLine().Match(line);
            if (m.Success && name is not null)
            {
                map[name] = m.Groups[1].Value.Trim();
            }
        }
        return map;
    }

    [GeneratedRegex(@"^\s*(?:Name|Ad)\s*:\s*(.+)$")]
    private static partial Regex NameLine();

    [GeneratedRegex(@"^\s*SSID\s*:\s*(.+)$")]
    private static partial Regex SsidLine();
}
