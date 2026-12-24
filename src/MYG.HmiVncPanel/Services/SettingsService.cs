using System.Text.Json;

namespace MYG.HmiVncPanel.Services;

public sealed class AppSettings
{
    /// <summary>Telefonun bağlandığı ve HMI'ye iletilen VNC portu.</summary>
    public int Port { get; set; } = 5900;

    /// <summary>
    /// "HMI ağlarını ekle" ile ethernet'e .250 adresi eklenecek /24 ağlar. Wi-Fi/hotspot ağıyla çakışanlar atlanır.
    /// </summary>
    public List<string> HmiSubnets { get; set; } =
        ["192.168.0", "192.168.1", "192.168.2", "192.168.10", "192.168.100", "10.0.0"];

    /// <summary>Son kullanılan HMI IP'leri (en yenisi başta).</summary>
    public List<string> RecentIps { get; set; } = [];

    /// <summary>Kayıtlı makineler (müşteri + makine adı + HMI IP'si). Eski settings.json'da yoksa boş liste.</summary>
    public List<SavedMachine> Machines { get; set; } = [];
}

/// <summary>Sahada hatırlanacak HMI: müşteri, makine adı, IP, isteğe bağlı port ve not.</summary>
public sealed class SavedMachine
{
    public string Customer { get; set; } = "";
    public string Name { get; set; } = "";
    public string Ip { get; set; } = "";

    /// <summary>HMI VNC portu; 0 = genel port (ayarlardaki Port).</summary>
    public int Port { get; set; }

    public string Note { get; set; } = "";
}

/// <summary>%AppData%\MYG TECH\HmiVncPanel\settings.json</summary>
public sealed class SettingsService
{
    private const int MaxRecent = 10;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _file = Path.Combine(AppPaths.DataFolder, "settings.json");

    public AppSettings Settings { get; }

    public SettingsService()
    {
        Settings = Load() ?? new AppSettings();
        Settings.Machines ??= [];
        Settings.Machines.RemoveAll(m => m is null);
        if (Settings.Port is < 1 or > 65535)
        {
            Settings.Port = 5900;
        }
    }

    private AppSettings? Load()
    {
        try
        {
            return File.Exists(_file) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_file), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void RememberIp(string ip)
    {
        Settings.RecentIps.RemoveAll(x => x == ip);
        Settings.RecentIps.Insert(0, ip);
        if (Settings.RecentIps.Count > MaxRecent)
        {
            Settings.RecentIps.RemoveRange(MaxRecent, Settings.RecentIps.Count - MaxRecent);
        }
        Save();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(_file, JsonSerializer.Serialize(Settings, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
