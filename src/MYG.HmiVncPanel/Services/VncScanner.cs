using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MYG.HmiVncPanel.Services;

public sealed record VncDevice(string Ip, string? HostName, string? Banner)
{
    public string Name => string.IsNullOrEmpty(HostName) ? "(isim yok)" : HostName;

    /// <summary>"RFB 003.008" → VNC sunucusu doğrulandı; yoksa port açık ama VNC olduğu kesin değil.</summary>
    public bool IsVnc => Banner?.StartsWith("RFB", StringComparison.Ordinal) == true;

    public string Detail => IsVnc ? $"VNC · {Banner}" : "port açık (VNC yanıtı yok)";

    internal uint IpKey => BinaryPrimitives.ReadUInt32BigEndian(IPAddress.Parse(Ip).GetAddressBytes());
}

/// <summary>
/// Bu PC'nin bağlı olduğu fiziksel ağlarda (kablolu/kablosuz) VNC portu açık cihazları bulur.
/// Sanal/VPN bağdaştırıcılar taranmaz. Büyük ağlarda en fazla /22 (1022 adres) taranır.
/// </summary>
public static class VncScanner
{
    private const int MinPrefix = 22;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan BannerTimeout = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan DnsTimeout = TimeSpan.FromMilliseconds(1500);

    /// <summary>Taranacak ağlar, ör. "192.168.1.0/24".</summary>
    public static IReadOnlyList<string> DescribeNetworks(IEnumerable<LocalAddress> locals) =>
        [.. Targets(locals).Select(t => $"{new IPAddress(BinaryPrimitives.ReverseEndianness(t.Network))}/{t.Prefix}").Distinct()];

    private static IEnumerable<(uint Network, int Prefix)> Targets(IEnumerable<LocalAddress> locals)
    {
        foreach (var a in locals.Where(a => !a.IsVirtual))
        {
            var prefix = Math.Clamp(a.PrefixLength, MinPrefix, 30);
            var ip = BinaryPrimitives.ReadUInt32BigEndian(IPAddress.Parse(a.Ip).GetAddressBytes());
            var mask = uint.MaxValue << (32 - prefix);
            yield return (ip & mask, prefix);
        }
    }

    public static async Task<IReadOnlyList<VncDevice>> ScanAsync(IReadOnlyList<LocalAddress> locals, int port,
        IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        var self = locals.Select(a => a.Ip).ToHashSet();
        var hosts = new List<IPAddress>();
        var seen = new HashSet<uint>();
        foreach (var (net, prefix) in Targets(locals))
        {
            var count = 1u << (32 - prefix);
            for (var i = 1u; i < count - 1; i++) // ağ ve yayın adresi hariç
            {
                var host = net + i;
                if (!seen.Add(host)) continue;
                var addr = new IPAddress(BinaryPrimitives.ReverseEndianness(host));
                if (!self.Contains(addr.ToString())) hosts.Add(addr);
            }
        }

        var found = new ConcurrentBag<(string Ip, string? Banner)>();
        var done = 0;
        progress?.Report((0, hosts.Count));
        await Parallel.ForEachAsync(hosts, new ParallelOptions { MaxDegreeOfParallelism = 128, CancellationToken = ct },
            async (addr, token) =>
            {
                var banner = await ProbeAsync(addr, port, token).ConfigureAwait(false);
                if (banner is not null) found.Add((addr.ToString(), banner.Length == 0 ? null : banner));
                var d = Interlocked.Increment(ref done);
                if (d % 16 == 0 || d == hosts.Count) progress?.Report((d, hosts.Count));
            }).ConfigureAwait(false);

        // Bulunanların adlarını (DNS / NetBIOS / LLMNR ters sorgu) paralel çöz
        var named = await Task.WhenAll(found.Select(async f =>
            new VncDevice(f.Ip, await ReverseLookupAsync(f.Ip).ConfigureAwait(false), f.Banner))).ConfigureAwait(false);

        // İsmi olanlar önce (isme göre), sonra IP sırası
        return [.. named
            .OrderBy(d => d.HostName is null)
            .ThenBy(d => d.HostName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(d => d.IpKey)];
    }

    /// <summary>Port kapalıysa null; açıksa VNC karşılama satırı ("RFB 003.008") ya da boş metin.</summary>
    private static async Task<string?> ProbeAsync(IPAddress addr, int port, CancellationToken ct)
    {
        using var tcp = new TcpClient();
        try
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(ConnectTimeout);
                await tcp.ConnectAsync(addr, port, cts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }

        // VNC sunucusu bağlanınca ilk olarak 12 baytlık "RFB xxx.yyy\n" gönderir
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(BannerTimeout);
            var buf = new byte[12];
            var read = 0;
            var stream = tcp.GetStream();
            while (read < buf.Length)
            {
                var n = await stream.ReadAsync(buf.AsMemory(read), cts.Token).ConfigureAwait(false);
                if (n == 0) break;
                read += n;
            }
            return Encoding.ASCII.GetString(buf, 0, read).Trim();
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return "";
        }
    }

    private static async Task<string?> ReverseLookupAsync(string ip)
    {
        try
        {
            using var cts = new CancellationTokenSource(DnsTimeout);
            var entry = await Dns.GetHostEntryAsync(ip, cts.Token).ConfigureAwait(false);
            var name = entry.HostName;
            // Çözülemeyince bazı sistemler IP'nin kendisini döner
            return string.IsNullOrWhiteSpace(name) || name == ip ? null : name.Split('.')[0];
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
        {
            return null;
        }
    }
}
