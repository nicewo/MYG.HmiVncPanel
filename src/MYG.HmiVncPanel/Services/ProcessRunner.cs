using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace MYG.HmiVncPanel.Services;

public sealed record ProcessResult(int ExitCode, string Output, string Error)
{
    public bool Ok => ExitCode == 0;

    /// <summary>Çıktı + hata, boş satırlar atılmış tek metin (günlüğe yazmak için).</summary>
    public string Combined => string.Join(Environment.NewLine,
        (Output + Environment.NewLine + Error)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}

/// <summary>netsh, sc, tvnserver gibi konsol programlarını pencere açmadan çalıştırır.</summary>
public static class ProcessRunner
{
    /// <summary>
    /// Türkçe Windows'ta konsol programları OEM kod sayfasıyla (857) yazar; UTF-8 okunursa
    /// "Yönlendirme" gibi kelimeler bozulur.
    /// </summary>
    private static readonly Encoding OemEncoding = GetOemEncoding();

    private static Encoding GetOemEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try
        {
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8;
        }
    }

    public static async Task<ProcessResult> RunAsync(string fileName, IEnumerable<string> args,
        TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = OemEncoding,
            StandardErrorEncoding = OemEncoding,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var p = new Process { StartInfo = psi };
        try
        {
            p.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return new ProcessResult(-1, "", $"{fileName} başlatılamadı: {ex.Message}");
        }

        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(30));
        try
        {
            await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return new ProcessResult(-1, "", $"{Path.GetFileName(fileName)} zaman aşımına uğradı");
        }
        return new ProcessResult(p.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
    }

    public static Task<ProcessResult> RunAsync(string fileName, params string[] args) => RunAsync(fileName, args, null);

    /// <summary>System32 altındaki bir aracın tam yolu (PATH değişmiş olsa da doğru netsh/sc çalışsın).</summary>
    public static string Sys(string exe) => Path.Combine(Environment.SystemDirectory, exe);
}
