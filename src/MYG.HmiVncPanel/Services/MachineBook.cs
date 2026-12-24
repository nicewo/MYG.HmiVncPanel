using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace MYG.HmiVncPanel.Services;

/// <summary>İçe aktarma özeti.</summary>
public sealed record MergeResult(int Added, int Updated, int Skipped);

/// <summary>
/// Kayıtlı makineler için arayüzden bağımsız mantık: doğrulama, arama, kaydetme/birleştirme ve JSON dışa/içe aktarma.
/// Anahtar = müşteri + makine adı (büyük/küçük harf ve baş/son boşluk önemsiz).
/// </summary>
public static class MachineBook
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static bool IsValidIp(string? ip)
    {
        var s = ip?.Trim() ?? "";
        return IPAddress.TryParse(s, out var a) && a.AddressFamily == AddressFamily.InterNetwork && s.Count(c => c == '.') == 3;
    }

    public static string KeyOf(SavedMachine m) =>
        (m.Customer ?? "").Trim().ToUpperInvariant() + "\u0001" + (m.Name ?? "").Trim().ToUpperInvariant();

    /// <summary>Alanları kırpılmış kopya.</summary>
    public static SavedMachine Normalize(SavedMachine m) => new()
    {
        Customer = (m.Customer ?? "").Trim(),
        Name = (m.Name ?? "").Trim(),
        Ip = (m.Ip ?? "").Trim(),
        Port = m.Port,
        Note = (m.Note ?? "").Trim(),
    };

    /// <summary>Geçerliyse null, değilse Türkçe hata metni.</summary>
    public static string? Validate(SavedMachine m)
    {
        if (string.IsNullOrWhiteSpace(m.Customer)) return "Müşteri adı boş olamaz.";
        if (string.IsNullOrWhiteSpace(m.Name)) return "Makine adı boş olamaz.";
        if (!IsValidIp(m.Ip)) return "Geçersiz IP adresi (ör. 192.168.1.5).";
        if (m.Port is < 0 or > 65535) return "Port 0 (genel port) ile 65535 arasında olmalı.";
        return null;
    }

    /// <summary>Boşluklarla ayrılmış her sözcük müşteri, ad, IP veya notta geçmeli. Müşteri, sonra ada göre sıralı.</summary>
    public static List<SavedMachine> Search(IEnumerable<SavedMachine> machines, string? query)
    {
        var terms = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return machines
            .Where(m => terms.All(t => Contains(m.Customer, t) || Contains(m.Name, t) || Contains(m.Ip, t) || Contains(m.Note, t)))
            .OrderBy(m => m.Customer, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static bool Contains(string? text, string term) =>
        !string.IsNullOrEmpty(text) && CultureInfo.CurrentCulture.CompareInfo.IndexOf(text, term, CompareOptions.IgnoreCase) >= 0;

    /// <summary>
    /// Kaydı ekler ya da <paramref name="original"/> yerine koyar (düzenleme). Başarılıysa null; geçersizse
    /// ya da başka bir kayıtla aynı müşteri+ad ise hata metni döner ve liste değişmez.
    /// </summary>
    public static string? Save(List<SavedMachine> list, SavedMachine machine, SavedMachine? original = null)
    {
        var error = Validate(machine);
        if (error is not null) return error;
        var m = Normalize(machine);
        var key = KeyOf(m);
        var oldIndex = original is null ? -1 : list.IndexOf(original);
        var clash = list.FindIndex(x => KeyOf(x) == key);
        if (clash >= 0 && clash != oldIndex) return "Bu müşteri ve makine adıyla kayıt zaten var.";
        if (oldIndex >= 0) list[oldIndex] = m; else list.Add(m);
        return null;
    }

    /// <summary>Aynı müşteri+ad güncellenir, olmayanlar eklenir, listedeki diğerleri korunur. Geçersizler atlanır.</summary>
    public static MergeResult Merge(List<SavedMachine> list, IEnumerable<SavedMachine> imported)
    {
        int added = 0, updated = 0, skipped = 0;
        foreach (var raw in imported)
        {
            if (raw is null || Validate(raw) is not null) { skipped++; continue; }
            var m = Normalize(raw);
            var i = list.FindIndex(x => KeyOf(x) == KeyOf(m));
            if (i >= 0) { list[i] = m; updated++; }
            else { list.Add(m); added++; }
        }
        return new MergeResult(added, updated, skipped);
    }

    public static string Export(IEnumerable<SavedMachine> machines) =>
        JsonSerializer.Serialize(new MachineFile { Machines = machines.Select(Normalize).ToList() }, Json);

    /// <summary>{"Machines":[...]} ya da doğrudan dizi kabul edilir. Bozuksa FormatException.</summary>
    public static List<SavedMachine> Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object) return root.Deserialize<MachineFile>(Json)?.Machines ?? [];
            if (root.ValueKind == JsonValueKind.Array) return root.Deserialize<List<SavedMachine>>(Json) ?? [];
        }
        catch (JsonException ex)
        {
            throw new FormatException("Dosya geçerli bir makine listesi değil.", ex);
        }
        throw new FormatException("Dosya geçerli bir makine listesi değil.");
    }

    private sealed class MachineFile
    {
        public List<SavedMachine> Machines { get; set; } = [];
    }
}
