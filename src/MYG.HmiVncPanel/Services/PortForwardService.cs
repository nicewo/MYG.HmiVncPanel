using System.ServiceProcess;
using Microsoft.Win32;

namespace MYG.HmiVncPanel.Services;

public sealed record PortForward(string ListenAddress, int ListenPort, string TargetAddress, int TargetPort)
{
    public override string ToString() => $"{ListenAddress}:{ListenPort} → {TargetAddress}:{TargetPort}";
}

/// <summary>
/// netsh interface portproxy (telefon → bu PC:port → HMI:port) ve gelen bağlantı için firewall kuralı.
/// </summary>
public sealed class PortForwardService(AppLog log)
{
    public const string FirewallRuleName = "HMI_VNC";
    private const string ProxyRegistryKey = @"SYSTEM\CurrentControlSet\Services\PortProxy\v4tov4\tcp";

    private static readonly string Netsh = ProcessRunner.Sys("netsh.exe");

    /// <summary>
    /// Kayıtlı yönlendirmeler. netsh çıktısı dile göre değiştiği için kayıt defterinden okunur
    /// (netsh portproxy kurallarını burada "dinleme/port" = "hedef/port" olarak tutar).
    /// </summary>
    public IReadOnlyList<PortForward> GetForwards(int? listenPort = null)
    {
        var list = new List<PortForward>();
        using var key = Registry.LocalMachine.OpenSubKey(ProxyRegistryKey);
        if (key is null)
        {
            return list;
        }
        foreach (var name in key.GetValueNames())
        {
            if (key.GetValue(name) is not string value
                || !TrySplit(name, out var la, out var lp)
                || !TrySplit(value, out var ta, out var tp))
            {
                continue;
            }
            if (listenPort is null || lp == listenPort)
            {
                list.Add(new PortForward(la, lp, ta, tp));
            }
        }
        return list;
    }

    private static bool TrySplit(string s, out string addr, out int port)
    {
        var i = s.LastIndexOf('/');
        addr = i > 0 ? s[..i] : "";
        port = 0;
        return i > 0 && int.TryParse(s[(i + 1)..], out port);
    }

    /// <summary>Bu porttaki tüm yönlendirmeleri ve firewall kuralını kaldırır. Kaldırılan yönlendirmeleri döner.</summary>
    public async Task<IReadOnlyList<PortForward>> RemoveAsync(int port, bool quiet = false)
    {
        var forwards = GetForwards(port);
        foreach (var f in forwards)
        {
            var r = await ProcessRunner.RunAsync(Netsh, "interface", "portproxy", "delete", "v4tov4",
                $"listenaddress={f.ListenAddress}", $"listenport={f.ListenPort}").ConfigureAwait(false);
            if (!quiet)
            {
                if (r.Ok) log.Warn($"Yönlendirme iptal edildi: {f}");
                else log.Error($"Yönlendirme silinemedi ({f}): {r.Combined}");
            }
        }
        await ProcessRunner.RunAsync(Netsh, "advfirewall", "firewall", "delete", "rule", $"name={FirewallRuleName}")
            .ConfigureAwait(false);
        return forwards;
    }

    /// <param name="targetPort">HMI tarafındaki port; 0 = dinlenen port ile aynı.</param>
    public async Task<bool> AddAsync(string targetIp, int port, int targetPort = 0)
    {
        await EnsureIpHelperAsync().ConfigureAwait(false);

        var r = await ProcessRunner.RunAsync(Netsh, "interface", "portproxy", "add", "v4tov4",
            "listenaddress=0.0.0.0", $"listenport={port}", $"connectaddress={targetIp}", $"connectport={(targetPort > 0 ? targetPort : port)}")
            .ConfigureAwait(false);
        if (!r.Ok)
        {
            log.Error($"Yönlendirme eklenemedi: {r.Combined}");
            return false;
        }

        var fw = await ProcessRunner.RunAsync(Netsh, "advfirewall", "firewall", "add", "rule",
            $"name={FirewallRuleName}", "dir=in", "action=allow", "protocol=TCP", $"localport={port}", "remoteip=localsubnet")
            .ConfigureAwait(false);
        if (!fw.Ok)
        {
            log.Error($"Firewall kuralı eklenemedi: {fw.Combined}");
        }
        return true;
    }

    /// <summary>
    /// Windows kapanırken/oturum kapanırken: async beklemeden, kısa zaman aşımlı temizlik.
    /// Windows bu sırada uygulamaya birkaç saniye tanır; portproxy ve firewall kuralı kalıcı olduğu için
    /// silinmezse yeniden başlatmadan sonra da açık kalırdı.
    /// </summary>
    public void RemoveNow(int port)
    {
        foreach (var f in GetForwards(port))
        {
            RunQuick(Netsh, "interface", "portproxy", "delete", "v4tov4", $"listenaddress={f.ListenAddress}", $"listenport={f.ListenPort}");
        }
        RunQuick(Netsh, "advfirewall", "firewall", "delete", "rule", $"name={FirewallRuleName}");
    }

    private static void RunQuick(string exe, params string[] args)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(psi);
            p?.WaitForExit(2000);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    /// <summary>netsh portproxy, "IP Yardımcısı" (iphlpsvc) servisi çalışmıyorsa sessizce işlemez.</summary>
    private async Task EnsureIpHelperAsync()
    {
        try
        {
            using var sc = new ServiceController("iphlpsvc");
            if (sc.Status == ServiceControllerStatus.Running)
            {
                return;
            }
            log.Warn("IP Yardımcısı (iphlpsvc) servisi kapalı; başlatılıyor (portproxy için gerekli).");
            if (sc.StartType == ServiceStartMode.Disabled)
            {
                await ProcessRunner.RunAsync(ProcessRunner.Sys("sc.exe"), "config", "iphlpsvc", "start=", "auto")
                    .ConfigureAwait(false);
            }
            sc.Start();
            sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                                       or System.ServiceProcess.TimeoutException)
        {
            log.Error($"IP Yardımcısı servisi başlatılamadı: {ex.Message}");
        }
    }

    /// <summary>netsh'in kendi listesi (menüdeki "yönlendirmeleri listele").</summary>
    public async Task<string> ShowAllAsync()
    {
        var r = await ProcessRunner.RunAsync(Netsh, "interface", "portproxy", "show", "all").ConfigureAwait(false);
        var text = r.Combined;
        return string.IsNullOrWhiteSpace(text) ? "(kayıtlı yönlendirme yok)" : text;
    }
}
