using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace MYG.HmiVncPanel.Services;

/// <summary>Port üzerindeki canlı VNC oturumları: telefon → bu PC ve bu PC → HMI.</summary>
public static class SessionMonitor
{
    /// <summary>Bu PC'nin portuna bağlı uzak adresler (telefonlar).</summary>
    public static IReadOnlyList<string> GetPhones(int port) =>
        [.. Established()
            .Where(c => c.LocalEndPoint.Port == port && !IPAddress.IsLoopback(c.RemoteEndPoint.Address))
            .Select(c => c.RemoteEndPoint.Address.MapToIPv4().ToString())
            .Distinct()];

    /// <summary>Bu PC'den hedefin portuna açık bağlantı var mı (portproxy HMI'ye bağlanmış).</summary>
    public static bool IsConnectedTo(string ip, int port) =>
        Established().Any(c => c.RemoteEndPoint.Port == port && c.RemoteEndPoint.Address.MapToIPv4().ToString() == ip);

    private static IEnumerable<TcpConnectionInformation> Established()
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
                .Where(c => c.State == TcpState.Established);
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }
}

/// <summary>Yönlendirme/paylaşım açıkken Windows uyku moduna geçmesin (ekran kapanabilir).</summary>
public static partial class KeepAwake
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;

    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);

    private static bool _on;

    /// <summary>Arayüz iş parçacığından çağrılmalı (bayrak çağıran iş parçacığına bağlıdır).</summary>
    public static void Set(bool on)
    {
        if (on == _on) return;
        _on = on;
        _ = SetThreadExecutionState(on ? EsContinuous | EsSystemRequired : EsContinuous);
    }

    public static bool IsOn => _on;
}
