using System.Windows;
using System.Windows.Media.Imaging;
using MYG.HmiVncPanel.Services;
using QRCoder;

namespace MYG.HmiVncPanel;

/// <summary>
/// Bu PC'nin adresini QR olarak gösterir; telefon kamerasıyla okutunca VNC uygulaması doğrudan bağlanır.
/// Android'de vnc://ip:port (RealVNC Viewer ve çoğu VNC uygulaması açar),
/// iPhone'da RealVNC Viewer'ın kendi bağlantı şeması com.realvnc.vncviewer.connect://ip:port.
/// </summary>
public partial class QrDialog : Window
{
    private readonly LocalAddress _address;
    private readonly int _port;

    private QrDialog(LocalAddress address, int port)
    {
        _address = address;
        _port = port;
        InitializeComponent();
        NetworkHint.Text = address.Ssid is null
            ? $"Telefon bu PC ile aynı ağda olmalı ({address.Alias})."
            : $"Telefon \"{address.Ssid}\" Wi-Fi ağına bağlı olmalı.";
        Render();
    }

    public static void Show(Window owner, LocalAddress address, int port) =>
        new QrDialog(address, port) { Owner = owner }.ShowDialog();

    private string Uri => IosOpt?.IsChecked == true
        ? $"com.realvnc.vncviewer.connect://{_address.Ip}:{_port}"
        : $"vnc://{_address.Ip}:{_port}";

    private void Render()
    {
        if (QrImage is null) return; // InitializeComponent sırasında Checked olayı erken gelebilir
        var uri = Uri;
        UriText.Text = uri;
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(uri, QRCodeGenerator.ECCLevel.M);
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

    private void OnSchemeChanged(object sender, RoutedEventArgs e) => Render();

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(Uri); }
        catch (System.Runtime.InteropServices.COMException) { }
    }
}
