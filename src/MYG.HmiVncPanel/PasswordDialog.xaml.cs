using System.Windows;

namespace MYG.HmiVncPanel;

public partial class PasswordDialog : Window
{
    public string Password { get; private set; } = "";

    public PasswordDialog()
    {
        InitializeComponent();
        Loaded += (_, _) => Pw1.Focus();
    }

    /// <summary>Şifre sorar; vazgeçilirse null.</summary>
    public static string? Ask(Window owner)
    {
        var d = new PasswordDialog { Owner = owner };
        return d.ShowDialog() == true ? d.Password : null;
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        var p = Pw1.Password;
        string? error =
            p.Length < 4 ? "En az 4 karakter gir."
            : p != Pw2.Password ? "İki şifre aynı değil."
            : p.Any(c => c < 0x20 || c > 0x7E) ? "Yalnız İngilizce harf, rakam ve işaret kullan (Türkçe karakter yok)."
            : null;
        if (error is not null)
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        Password = p;
        DialogResult = true;
    }
}
