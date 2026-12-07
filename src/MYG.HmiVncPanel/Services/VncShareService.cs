using System.Diagnostics;
using System.Net.NetworkInformation;
using System.ServiceProcess;

namespace MYG.HmiVncPanel.Services;

public sealed record OpenWindow(int ProcessId, string ProcessName, string Title)
{
    public override string ToString() => $"{Title}   [{ProcessName}]";
}

/// <summary>
/// TightVNC 2.x ile bu PC'den tek bir pencereyi paylaşır (tvnserver -run + -controlapp -sharewindow).
/// TightVNC "system service" olarak değil, uygulama olarak çalıştırılır; panel kapanınca kapatılır.
/// </summary>
public sealed class VncShareService(AppLog log)
{
    private const string ServiceName = "tvnserver";

    /// <summary>Her seferinde yeniden bakılır: panel açıkken TightVNC kurulabilir.</summary>
    public string? ExePath => new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TightVNC", "tvnserver.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "TightVNC", "tvnserver.exe"),
        }
        .FirstOrDefault(File.Exists);

    /// <summary>Çalışan tvnserver'a değişen ayarları (şifre) yeniden okut.</summary>
    public async Task ReloadAsync()
    {
        if (ExePath is { } exe && IsRunning)
        {
            await ProcessRunner.RunAsync(exe, ["-controlapp", "-reload"], TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
    }

    public bool IsInstalled => ExePath is not null;

    public static bool IsRunning
    {
        get
        {
            var ps = Process.GetProcessesByName(ServiceName);
            foreach (var p in ps) p.Dispose();
            return ps.Length > 0;
        }
    }

    /// <summary>TightVNC Windows servisi olarak çalışıyor mu (her açılışta kendiliğinden başlar).</summary>
    public static bool IsServiceRunning()
    {
        try
        {
            using var sc = new ServiceController(ServiceName);
            return sc.Status == ServiceControllerStatus.Running;
        }
        catch (InvalidOperationException)
        {
            return false; // servis kurulu değil
        }
    }

    public async Task<bool> StopAndDisableServiceAsync()
    {
        try
        {
            using var sc = new ServiceController(ServiceName);
            if (sc.Status != ServiceControllerStatus.Stopped)
            {
                sc.Stop();
                sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15));
            }
            var r = await ProcessRunner.RunAsync(ProcessRunner.Sys("sc.exe"), "config", ServiceName, "start=", "disabled")
                .ConfigureAwait(false);
            if (!r.Ok)
            {
                log.Error($"TightVNC servisi devre dışı bırakılamadı: {r.Combined}");
                return false;
            }
            log.Success("TightVNC servisi durduruldu ve devre dışı bırakıldı.");
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                                       or System.ServiceProcess.TimeoutException)
        {
            log.Error($"TightVNC servisi durdurulamadı: {ex.Message}");
            return false;
        }
    }

    public async Task StopAsync()
    {
        if (!IsRunning)
        {
            return;
        }
        if (ExePath is not null)
        {
            await ProcessRunner.RunAsync(ExePath, ["-controlapp", "-disconnectall"], TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            await ProcessRunner.RunAsync(ExePath, ["-controlapp", "-shutdown"], TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            await Task.Delay(800).ConfigureAwait(false);
        }
        foreach (var p in Process.GetProcessesByName(ServiceName))
        {
            try { p.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            finally { p.Dispose(); }
        }
    }

    /// <summary>Windows kapanırken: beklemeden tvnserver'ı sonlandırır.</summary>
    public static void KillNow()
    {
        foreach (var p in Process.GetProcessesByName(ServiceName))
        {
            try { p.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            finally { p.Dispose(); }
        }
    }

    /// <summary>tvnserver'ı başlatır ve yalnız verilen başlıklı pencereyi paylaşır.</summary>
    public async Task<bool> ShareWindowAsync(string title)
    {
        if (ExePath is null)
        {
            return false;
        }
        Process.Start(new ProcessStartInfo(ExePath, "-run") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
        for (var i = 0; i < 20 && !IsRunning; i++)
        {
            await Task.Delay(500).ConfigureAwait(false);
        }
        if (!IsRunning)
        {
            log.Error("TightVNC (tvnserver) başlamadı.");
            return false;
        }
        // Kontrol kanalı hazır olana kadar kısa bekleme (betikteki 1,5 sn)
        await Task.Delay(1500).ConfigureAwait(false);
        var r = await ProcessRunner.RunAsync(ExePath, ["-controlapp", "-sharewindow", title], TimeSpan.FromSeconds(10))
            .ConfigureAwait(false);
        if (!r.Ok && !string.IsNullOrWhiteSpace(r.Combined))
        {
            log.Warn($"tvnserver: {r.Combined}");
        }
        return true;
    }

    /// <summary>Başlığı olan açık pencereler (bu panel hariç).</summary>
    public static IReadOnlyList<OpenWindow> GetOpenWindows()
    {
        var self = Environment.ProcessId;
        var list = new List<OpenWindow>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id != self && p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(p.MainWindowTitle))
                {
                    list.Add(new OpenWindow(p.Id, p.ProcessName, p.MainWindowTitle));
                }
            }
            catch (InvalidOperationException) { }
            finally { p.Dispose(); }
        }
        return [.. list.OrderBy(w => w.ProcessName, StringComparer.OrdinalIgnoreCase).ThenBy(w => w.Title, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Portu şu an dinleyen bir program var mı (başka bir VNC sunucusu vb.).</summary>
    public static bool IsPortListening(int port) =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(ep => ep.Port == port);
}
