using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MYG.HmiVncPanel.Services;

/// <summary>HMI'ye 4 ping + VNC portuna TCP bağlantı denemesi (menüdeki 5. seçenek).</summary>
public static class HmiTester
{
    public static async Task<bool> RunAsync(string ip, int port, AppLog log)
    {
        log.Info($"{ip} adresine ping atılıyor...");
        var received = 0;
        using (var ping = new Ping())
        {
            for (var i = 0; i < 4; i++)
            {
                try
                {
                    var reply = await ping.SendPingAsync(ip, 1000).ConfigureAwait(false);
                    if (reply.Status == IPStatus.Success)
                    {
                        received++;
                        log.Info($"  Yanıt: {reply.Address}  süre={reply.RoundtripTime} ms  TTL={reply.Options?.Ttl}");
                    }
                    else
                    {
                        log.Warn($"  {StatusText(reply.Status)}");
                    }
                }
                catch (PingException ex)
                {
                    log.Error($"  Ping hatası: {ex.InnerException?.Message ?? ex.Message}");
                    break;
                }
                if (i < 3) await Task.Delay(500).ConfigureAwait(false);
            }
        }
        log.Write(received > 0 ? LogLevel.Info : LogLevel.Warn, $"  Ping: 4 gönderildi, {received} alındı.");

        log.Info($"VNC portu ({port}) kontrol ediliyor...");
        var open = false;
        try
        {
            using var tcp = new TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await tcp.ConnectAsync(ip, port, cts.Token).ConfigureAwait(false);
            open = tcp.Connected;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException) { }

        if (open) log.Success($"  {ip}:{port} AÇIK (HMI'de VNC çalışıyor).");
        else log.Error($"  {ip}:{port} cevap vermiyor (HMI'de VNC kapalı ya da ağ yok).");
        return open;
    }

    private static string StatusText(IPStatus s) => s switch
    {
        IPStatus.TimedOut => "Zaman aşımı",
        IPStatus.DestinationHostUnreachable => "Hedef ana bilgisayara ulaşılamıyor",
        IPStatus.DestinationNetworkUnreachable => "Hedef ağa ulaşılamıyor",
        _ => s.ToString(),
    };
}
