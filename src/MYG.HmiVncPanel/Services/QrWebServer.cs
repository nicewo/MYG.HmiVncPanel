using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MYG.HmiVncPanel.Services;

/// <summary>
/// QR için küçük yerel web sayfası. Telefon kameraları yalnız http(s) linklerini açar; vnc:// gibi
/// uygulama şemalarını tanımaz (Android metni kopyalar, iPhone "kullanılabilir veri yok" der).
/// QR'da http://PC-IP:port/ var; sayfa açılınca RealVNC Viewer'ı doğrudan bu PC'nin VNC adresiyle başlatır:
/// Android'de Chrome "intent://" linki (paket com.realvnc.viewer.android), iPhone'da RealVNC'nin
/// com.realvnc.vncviewer.connect:// şeması. İnternet gerekmez; telefon PC ile aynı ağda olmalı.
/// </summary>
public sealed class QrWebServer(AppLog log, Func<int> vncPort)
{
    public const string FirewallRuleName = "HMI_VNC_QR";
    private const int FirstPort = 5980;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;

    public int Port { get; private set; }
    public bool IsRunning => _listener is not null;

    public async Task<bool> EnsureStartedAsync()
    {
        if (_listener is not null) return true;
        for (var p = FirstPort; p < FirstPort + 10; p++)
        {
            try
            {
                var l = new TcpListener(IPAddress.Any, p);
                l.Start();
                _listener = l;
                Port = p;
                break;
            }
            catch (SocketException) { }
        }
        if (_listener is null)
        {
            log.Error($"QR sayfası başlatılamadı ({FirstPort}-{FirstPort + 9} portları dolu).");
            return false;
        }

        var netsh = ProcessRunner.Sys("netsh.exe");
        await ProcessRunner.RunAsync(netsh, "advfirewall", "firewall", "delete", "rule", $"name={FirewallRuleName}").ConfigureAwait(false);
        await ProcessRunner.RunAsync(netsh, "advfirewall", "firewall", "add", "rule", $"name={FirewallRuleName}",
            "dir=in", "action=allow", "protocol=TCP", $"localport={Port}", "remoteip=localsubnet").ConfigureAwait(false);

        _cts = new CancellationTokenSource();
        _ = Task.Run(() => AcceptLoopAsync(_listener, _cts.Token));
        log.Info($"QR bağlantı sayfası açık (port {Port}).");
        return true;
    }

    public async Task StopAsync()
    {
        StopListener();
        await ProcessRunner.RunAsync(ProcessRunner.Sys("netsh.exe"), "advfirewall", "firewall", "delete", "rule",
            $"name={FirewallRuleName}").ConfigureAwait(false);
    }

    /// <summary>Windows kapanırken: beklemeden.</summary>
    public void StopNow()
    {
        StopListener();
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(ProcessRunner.Sys("netsh.exe")) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "advfirewall", "firewall", "delete", "rule", $"name={FirewallRuleName}" }) psi.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(psi);
            p?.WaitForExit(2000);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private void StopListener()
    {
        _cts?.Cancel();
        _listener?.Stop();
        _listener = null;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }
            _ = Task.Run(() => HandleAsync(client, ct), ct);
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                var stream = client.GetStream();

                // İstek başlığını oku (gövde yok, yalnız GET)
                var buf = new byte[4096];
                var read = 0;
                while (read < buf.Length)
                {
                    var n = await stream.ReadAsync(buf.AsMemory(read), cts.Token).ConfigureAwait(false);
                    if (n == 0) break;
                    read += n;
                    if (Encoding.ASCII.GetString(buf, 0, read).Contains("\r\n\r\n", StringComparison.Ordinal)) break;
                }
                var request = Encoding.ASCII.GetString(buf, 0, read);
                var path = request.Split(' ', 3) is [_, var p, ..] ? p : "/";

                // Telefonun bağlandığı adres = telefonun ulaşabildiği PC IP'si
                var ip = ((IPEndPoint)client.Client.LocalEndPoint!).Address.MapToIPv4().ToString();
                var remote = ((IPEndPoint)client.Client.RemoteEndPoint!).Address.MapToIPv4().ToString();

                byte[] body;
                string status, type;
                if (path is "/" or "/vnc" || path.StartsWith("/?", StringComparison.Ordinal))
                {
                    body = Encoding.UTF8.GetBytes(BuildPage(ip, vncPort()));
                    status = "200 OK";
                    type = "text/html; charset=utf-8";
                    log.Info($"QR sayfası açıldı: {remote} → {ip}:{vncPort()}");
                }
                else
                {
                    body = [];
                    status = "404 Not Found";
                    type = "text/plain";
                }
                var head = $"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\n" +
                           "Cache-Control: no-store\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head), cts.Token).ConfigureAwait(false);
                await stream.WriteAsync(body, cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
        }
    }

    private static string BuildPage(string ip, int port)
    {
        var addr = $"{ip}:{port}";
        var androidVnc = $"intent://{addr}#Intent;scheme=vnc;package=com.realvnc.viewer.android;end";
        var androidRealVnc = $"intent://{addr}#Intent;scheme=com.realvnc.vncviewer.connect;package=com.realvnc.viewer.android;end";
        var iosRealVnc = $"com.realvnc.vncviewer.connect://{addr}";
        var iosVnc = $"vnc://{addr}";
        return $$"""
            <!DOCTYPE html>
            <html lang="tr"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width,initial-scale=1">
            <title>HMI VNC — {{addr}}</title>
            <style>
              body{margin:0;font-family:system-ui,-apple-system,Segoe UI,Roboto,sans-serif;background:#16191D;color:#E6E9ED;
                   display:flex;min-height:100vh;align-items:center;justify-content:center}
              .c{width:min(92vw,420px);padding:24px;background:#1F2329;border:1px solid #2C323A;border-radius:16px;text-align:center}
              h1{font-size:18px;margin:0 0 4px} .m{color:#8A939E;font-size:13px}
              .ip{font:600 26px/1.3 ui-monospace,Consolas,monospace;color:#2D9CFF;margin:16px 0}
              a.b{display:block;padding:15px;border-radius:10px;text-decoration:none;font-weight:600;margin:10px 0}
              .p{background:#2D9CFF;color:#0B1220} .s{background:#2A3038;color:#E6E9ED;border:1px solid #38404A}
              button{background:none;border:0;color:#8A939E;font-size:13px;text-decoration:underline;margin-top:6px}
            </style></head><body><div class="c">
              <h1>HMI VNC Paneli</h1><div class="m">RealVNC Viewer bu adrese bağlanacak</div>
              <div class="ip" id="ip">{{addr}}</div>
              <a class="b p" id="open" href="#">RealVNC Viewer'da aç</a>
              <a class="b s" id="alt" href="#">Açılmazsa: diğer yöntem</a>
              <button onclick="navigator.clipboard&&navigator.clipboard.writeText('{{addr}}');this.textContent='Kopyalandı'">Adresi kopyala</button>
              <p class="m">Şifreyi RealVNC sorar. Uygulama yoksa önce mağazadan "RealVNC Viewer" kur.</p>
            </div>
            <script>
              var ios=/iPhone|iPad|iPod/i.test(navigator.userAgent)||(navigator.platform==='MacIntel'&&navigator.maxTouchPoints>1);
              var main=ios?'{{iosRealVnc}}':'{{androidVnc}}', alt=ios?'{{iosVnc}}':'{{androidRealVnc}}';
              document.getElementById('open').href=main; document.getElementById('alt').href=alt;
              setTimeout(function(){location.href=main},300);
            </script></body></html>
            """;
    }
}
