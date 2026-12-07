using System.Windows;
using System.Windows.Media.Imaging;
using MYG.HmiVncPanel.Services;
using QRCoder;

namespace MYG.HmiVncPanel;

/// <summary>
/// QR'da panelin yerel bağlantı sayfasının http linki var (kameralar yalnız http(s) linklerini açar).
/// Sayfa RealVNC Viewer'ı bu PC'nin VNC adresiyle başlatır.
/// </summary>
public partial class QrDialog : Window
{
    private readonly string _vncAddress;

    private QrDialog(LocalAddress address, string url, int vncPort)
    {
        InitializeComponent();
        _vncAddress = $"{address.Ip}:{vncPort}";
        VncText.Text = _vncAddress;
        UrlText.Text = url;
        NetworkHint.Text = address.Ssid is null
            ? $"Telefon bu PC ile aynı ağda olmalı ({address.Alias})."
            : $"Telefon \"{address.Ssid}\" Wi-Fi ağına bağlı olmalı.";

        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(20, drawQuietZones: false);
        var bmp = new BitmapImage();
        using (var ms = new MemoryStream(png))
        {
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
        }
        bmp.Freeze();
        QrImage.Source = bmp;
    }

    public static void Show(Window owner, LocalAddress address, string url, int vncPort) =>
        new QrDialog(address, url, vncPort) { Owner = owner }.ShowDialog();

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(_vncAddress); }
        catch (System.Runtime.InteropServices.COMException) { }
    }
}
