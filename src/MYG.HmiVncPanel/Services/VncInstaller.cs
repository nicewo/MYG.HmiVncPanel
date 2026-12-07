using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace MYG.HmiVncPanel.Services;

/// <summary>
/// TightVNC 2.x kurulumu (resmi siteden MSI) ve uygulama modu şifresi.
/// 4.x yerine 2.8.x: panel "tvnserver -controlapp -sharewindow" komutuna dayanıyor; bu 2.x'te belgeli ve denenmiş.
/// </summary>
public sealed class VncInstaller(AppLog log)
{
    public const string Version = "2.8.91";
    private const string MsiUrl = $"https://www.tightvnc.com/download/{Version}/tightvnc-{Version}-gpl-setup-64bit.msi";

    /// <summary>TightVNC uygulama modunda (servis değil) ayarlarını buradan okur.</summary>
    private const string AppModeKey = @"Software\TightVNC\Server";

    /// <summary>
    /// İndirir, GlavSoft imzasını doğrular, yalnız sunucuyu servis OLMADAN sessiz kurar.
    /// MSI'nin şifre özellikleri servis kapalı kurulumda kaydedilmiyor (bilinen TightVNC hatası);
    /// şifre ayrıca <see cref="SetPassword"/> ile yazılır.
    /// </summary>
    public async Task<bool> InstallAsync()
    {
        var msi = Path.Combine(Path.GetTempPath(), $"tightvnc-{Version}-gpl-setup-64bit.msi");
        try
        {
            log.Info($"TightVNC {Version} indiriliyor: {MsiUrl}");
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            using (var resp = await http.GetAsync(MsiUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength;
                await using var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                await using var dst = File.Create(msi);
                var buf = new byte[81920];
                long done = 0;
                var nextReport = 25;
                int n;
                while ((n = await src.ReadAsync(buf).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n)).ConfigureAwait(false);
                    done += n;
                    if (total > 0 && done * 100 / total.Value >= nextReport)
                    {
                        log.Info($"  %{nextReport} ({done / 1024 / 1024.0:0.0} MB)");
                        nextReport += 25;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            log.Error($"TightVNC indirilemedi (internet yok olabilir): {ex.Message}");
            return false;
        }

        if (!await IsSignedByGlavSoftAsync(msi).ConfigureAwait(false))
        {
            TryDelete(msi);
            return false;
        }

        log.Info("TightVNC kuruluyor (yalnız sunucu, servis kapalı)...");
        var r = await ProcessRunner.RunAsync(ProcessRunner.Sys("msiexec.exe"),
        [
            "/i", msi, "/quiet", "/norestart",
            "ADDLOCAL=Server",
            "SERVER_REGISTER_AS_SERVICE=0",
            "SERVER_ADD_FIREWALL_EXCEPTION=1",
            "SERVER_ALLOW_SAS=0",
        ], TimeSpan.FromMinutes(5)).ConfigureAwait(false);
        TryDelete(msi);

        // 0 = tamam, 3010 = tamam ama yeniden başlatma önerildi
        if (r.ExitCode is not (0 or 3010))
        {
            log.Error($"TightVNC kurulamadı (msiexec çıkış kodu {r.ExitCode}). {r.Combined}");
            return false;
        }
        log.Success($"TightVNC {Version} kuruldu.");
        return true;
    }

    private async Task<bool> IsSignedByGlavSoftAsync(string file)
    {
        var path = file.Replace("'", "''", StringComparison.Ordinal);
        var r = await ProcessRunner.RunAsync(
            Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoProfile", "-NonInteractive", "-Command",
             $"$s = Get-AuthenticodeSignature -LiteralPath '{path}'; \"$($s.Status)|$($s.SignerCertificate.Subject)\""],
            TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        var line = r.Output.Trim();
        var parts = line.Split('|', 2);
        if (parts.Length == 2 && parts[0] == "Valid" && parts[1].Contains("GlavSoft", StringComparison.OrdinalIgnoreCase))
        {
            log.Info("İmza doğrulandı (GlavSoft).");
            return true;
        }
        log.Error($"İndirilen dosyanın imzası doğrulanamadı, kurulmadı: {line} {r.Error.Trim()}");
        return false;
    }

    /// <summary>
    /// Uygulama modu (servis değil) "Primary password". TightVNC şifreyi VNC'nin standart sabit DES
    /// anahtarıyla şifreleyip REG_BINARY olarak tutar; en fazla 8 karakter kullanılır.
    /// </summary>
    public void SetPassword(string password)
    {
        using var key = Registry.CurrentUser.CreateSubKey(AppModeKey);
        key.SetValue("Password", EncryptVncPassword(password), RegistryValueKind.Binary);
        key.SetValue("UseVncAuthentication", 1, RegistryValueKind.DWord);
        log.Success("VNC şifresi kaydedildi.");
    }

    public static bool HasPassword()
    {
        using var key = Registry.CurrentUser.OpenSubKey(AppModeKey);
        return key?.GetValue("Password") is byte[] { Length: 8 };
    }

    /// <summary>VNC protokolünün kendi şifre saklama biçimi (RFB): sabit anahtar, DES-ECB, 8 bayt sıfır dolgulu.</summary>
    internal static byte[] EncryptVncPassword(string password)
    {
        var plain = new byte[8];
        Encoding.ASCII.GetBytes(password.Length > 8 ? password[..8] : password).CopyTo(plain, 0);
        // d3des'in bit sırası ters anahtarı {23,82,107,6,35,78,88,7}; standart DES için bitleri çevrilmiş hali
        byte[] fixedKey = [0xE8, 0x4A, 0xD6, 0x60, 0xC4, 0x72, 0x1A, 0xE0];
#pragma warning disable CA5351 // Güvenlik amaçlı değil: TightVNC'nin beklediği biçim bu, değiştirilemez
        using var des = DES.Create();
#pragma warning restore CA5351
        des.Key = fixedKey;
        return des.EncryptEcb(plain, PaddingMode.None);
    }

    private static void TryDelete(string f)
    {
        try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
