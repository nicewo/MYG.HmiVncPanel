using System.Diagnostics;
using System.Text;

namespace MYG.HmiVncPanel.Services;

/// <summary>
/// Panel Görev Yöneticisi'nden sonlandırılsa ya da çökse bile yönlendirme açık kalmasın diye,
/// panelin bitmesini bekleyen gizli bir PowerShell bekçisi başlatır (eski .cmd'deki bekçinin aynısı).
/// Panel yönetici olarak çalıştığı için bekçi de yönetici yetkisini devralır; iş bitince kendi de kapanır.
/// </summary>
public static class CleanupWatchdog
{
    public static void Start(int port, string firewallRule, string? tvnserverExe)
    {
        var exe = (tvnserverExe ?? "").Replace("'", "''", StringComparison.Ordinal);
        var self = (Environment.ProcessPath ?? "").Replace("'", "''", StringComparison.Ordinal);
        var stateFile = Path.Combine(AppPaths.DataFolder, "ethernet-state.json").Replace("'", "''", StringComparison.Ordinal);
        var script = $$"""
            Wait-Process -Id {{Environment.ProcessId}} -ErrorAction SilentlyContinue
            if ('{{exe}}') { & '{{exe}}' -controlapp -shutdown 2>$null; Start-Sleep -Milliseconds 800 }
            Get-Process -Name tvnserver -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
            $k = 'HKLM:\SYSTEM\CurrentControlSet\Services\PortProxy\v4tov4\tcp'
            if (Test-Path $k) {
                foreach ($n in (Get-Item $k).GetValueNames()) {
                    if ($n -match '^(.+)/{{port}}$') {
                        netsh interface portproxy delete v4tov4 listenaddress=$($Matches[1]) listenport={{port}} | Out-Null
                    }
                }
            }
            netsh advfirewall firewall delete rule name={{firewallRule}} | Out-Null
            netsh advfirewall firewall delete rule name={{QrWebServer.FirewallRuleName}} | Out-Null
            if (Test-Path '{{stateFile}}') { & '{{self}}' --restore-network }
            """;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-EncodedCommand", encoded })
        {
            psi.ArgumentList.Add(a);
        }
        try
        {
            Process.Start(psi)?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Bekçi olmadan da çalışır; normal kapanışta temizlik zaten yapılıyor
        }
    }
}
