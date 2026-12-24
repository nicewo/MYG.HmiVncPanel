using System.Text.Json;
using MYG.HmiVncPanel.Services;

namespace MYG.HmiVncPanel.Tests;

/// <summary>MachineBook ve eski settings.json uyumu için basit testler.</summary>
internal static class TestRunner
{
    private static int _failed;

    private static SavedMachine M(string customer, string name, string ip, int port = 0, string note = "") =>
        new() { Customer = customer, Name = name, Ip = ip, Port = port, Note = note };

    private static void Check(bool ok, string name)
    {
        Console.WriteLine((ok ? "OK    " : "HATA  ") + name);
        if (!ok) _failed++;
    }

    private static int Main()
    {
        Check(MachineBook.IsValidIp("192.168.1.5") && MachineBook.IsValidIp(" 10.0.0.1 "), "IP: geçerli");
        Check(!MachineBook.IsValidIp("") && !MachineBook.IsValidIp("300.1.1.1") && !MachineBook.IsValidIp("1.2.3") && !MachineBook.IsValidIp("abc") && !MachineBook.IsValidIp("::1"), "IP: geçersizler");

        Check(MachineBook.Validate(M("A", "B", "1.2.3.4")) is null, "Doğrulama: geçerli kayıt");
        Check(MachineBook.Validate(M("", "B", "1.2.3.4")) is not null, "Doğrulama: müşteri boş");
        Check(MachineBook.Validate(M("A", " ", "1.2.3.4")) is not null, "Doğrulama: ad boş");
        Check(MachineBook.Validate(M("A", "B", "1.2.3")) is not null, "Doğrulama: geçersiz IP");
        Check(MachineBook.Validate(M("A", "B", "1.2.3.4", 70000)) is not null && MachineBook.Validate(M("A", "B", "1.2.3.4", -1)) is not null, "Doğrulama: port aralığı");

        var list = new List<SavedMachine>();
        Check(MachineBook.Save(list, M("Acme", "Fırın 1", "192.168.1.5")) is null && list.Count == 1, "Kaydet: yeni");
        list = [M("Acme", "Fırın 1", "192.168.1.5")];
        Check(MachineBook.Save(list, M("acme", "fırın 1", "192.168.1.9")) is not null && list.Count == 1 && list[0].Ip == "192.168.1.5", "Kaydet: aynı müşteri+ad reddedilir");
        Check(MachineBook.Save(list, M("Acme", "Fırın 2", "bozuk")) is not null && list.Count == 1, "Kaydet: geçersiz IP kaydedilmez");
        var orig = list[0];
        Check(MachineBook.Save(list, M("Acme", "Fırın 1", "192.168.1.7", 5901), orig) is null && list.Count == 1 && list[0].Ip == "192.168.1.7" && list[0].Port == 5901, "Düzenle: yerinde güncellenir");
        MachineBook.Save(list, M("Acme", "Fırın 2", "192.168.1.8"));
        Check(MachineBook.Save(list, M("Acme", "Fırın 2", "192.168.1.7"), list[0]) is not null, "Düzenle: başka kaydın adına çakışma reddedilir");

        var data = new List<SavedMachine>
        {
            M("Beta Seramik", "Pres 3", "10.0.0.30", 0, "ana hat"),
            M("Acme", "Fırın 1", "192.168.1.5"),
            M("Acme", "Silo", "192.168.2.20", 0, "yedek"),
        };
        Check(MachineBook.Search(data, "").Count == 3 && MachineBook.Search(data, null).Count == 3, "Arama: boş sorgu hepsi");
        Check(MachineBook.Search(data, "acme").Select(x => x.Name).SequenceEqual(["Fırın 1", "Silo"]), "Arama: müşteriye göre, sıralı");
        Check(MachineBook.Search(data, "192.168.2").Count == 1, "Arama: IP");
        Check(MachineBook.Search(data, "acme yedek").Count == 1, "Arama: çok sözcük (VE)");
        Check(MachineBook.Search(data, "ana").Count == 1, "Arama: not");
        Check(MachineBook.Search(data, "yok yok").Count == 0, "Arama: sonuç yok");

        var target = new List<SavedMachine> { M("Acme", "Fırın 1", "192.168.1.5"), M("Zeta", "Kule", "172.16.0.2") };
        var r = MachineBook.Merge(target, [M("ACME", "fırın 1", "192.168.1.99"), M("Yeni", "Makine", "10.1.1.1"), M("Kötü", "IP", "x"), M("", "", "1.1.1.1")]);
        Check(r == new MergeResult(1, 1, 2), "Birleştir: sayılar");
        Check(target.Count == 3 && target.Any(x => x.Customer == "Zeta") && target.First(x => x.Customer.Equals("acme", StringComparison.OrdinalIgnoreCase)).Ip == "192.168.1.99", "Birleştir: eşleşen güncellenir, kalanlar korunur");

        var json = MachineBook.Export(target);
        var back = MachineBook.Parse(json);
        Check(back.Count == 3 && back.Any(x => x.Name == "Kule" && x.Ip == "172.16.0.2"), "Dışa/içe aktar: gidiş-dönüş");
        Check(MachineBook.Parse("[{\"Customer\":\"A\",\"Name\":\"B\",\"Ip\":\"1.2.3.4\"}]").Count == 1, "İçe aktar: düz dizi kabul");
        Check(Throws(() => MachineBook.Parse("bozuk")) && Throws(() => MachineBook.Parse("42")), "İçe aktar: bozuk dosya FormatException");

        var old = JsonSerializer.Deserialize<AppSettings>("{\"Port\":5900,\"RecentIps\":[\"1.2.3.4\"]}");
        Check(old is { Machines.Count: 0 } && old.RecentIps.Count == 1, "Eski settings.json: Machines yok → boş liste");
        var nullMachines = JsonSerializer.Deserialize<AppSettings>("{\"Machines\":null}");
        Check(nullMachines is not null, "settings.json: Machines null açılır");

        Console.WriteLine(_failed == 0 ? "Tüm testler geçti." : $"{_failed} test başarısız.");
        return _failed == 0 ? 0 : 1;
    }

    private static bool Throws(Action a)
    {
        try { a(); return false; }
        catch (FormatException) { return true; }
    }
}
