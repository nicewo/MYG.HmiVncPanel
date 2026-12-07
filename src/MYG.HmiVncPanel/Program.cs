using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Windows;
using Velopack;

namespace MYG.HmiVncPanel;

/// <summary>
/// Giriş noktası:
/// 1) Velopack kurulum/güncelleme/kaldırma kancaları (bu durumlarda program açılmadan çıkar),
/// 2) yönetici değilse UAC ile kendini yönetici olarak yeniden açar (netsh portproxy + firewall için şart),
/// 3) tek kopya kontrolü, 4) WPF.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        VelopackApp.Build().Run();

        if (args.Contains("--restore-network"))
        {
            // Bekçi (yönetici) çağırır: panelin ethernet'e eklediği adresleri geri al, arayüz açma
            if (IsAdministrator()) Services.EthernetService.RestoreNow();
            return 0;
        }

        if (!IsAdministrator())
        {
            return RelaunchAsAdmin(args);
        }

        using var mutex = new Mutex(initiallyOwned: true, @"Global\MYG.HmiVncPanel", out var first);
        if (!first)
        {
            MessageBox.Show("HMI VNC Paneli zaten açık.", "HMI VNC Paneli", MessageBoxButton.OK, MessageBoxImage.Information);
            return 0;
        }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }

    private static bool IsAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static int RelaunchAsAdmin(string[] args)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = AppContext.BaseDirectory,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }
        try
        {
            Process.Start(psi)?.Dispose();
            return 0;
        }
        catch (Win32Exception)
        {
            // Kullanıcı UAC penceresinde "Hayır" dedi
            MessageBox.Show(
                "Port yönlendirme ve firewall ayarı için yönetici izni gerekiyor.\nProgram yönetici izni olmadan çalışamaz.",
                "HMI VNC Paneli", MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
    }
}
