using System.Globalization;
using System.Windows;
using MYG.HmiVncPanel.Services;

namespace MYG.HmiVncPanel;

public partial class MachineDialog : Window
{
    private readonly Func<SavedMachine, string?> _validate;

    public SavedMachine? Result { get; private set; }

    private MachineDialog(SavedMachine initial, string title, Func<SavedMachine, string?> validate)
    {
        InitializeComponent();
        _validate = validate;
        Title = title;
        TitleText.Text = title;
        CustomerBox.Text = initial.Customer;
        NameBox.Text = initial.Name;
        IpBox.Text = initial.Ip;
        PortBox.Text = initial.Port.ToString(CultureInfo.InvariantCulture);
        NoteBox.Text = initial.Note;
        Loaded += (_, _) => (string.IsNullOrEmpty(initial.Customer) ? CustomerBox : NameBox).Focus();
    }

    /// <summary>Makine bilgisini sorar; vazgeçilirse null.</summary>
    public static SavedMachine? Ask(Window owner, SavedMachine initial, string title, Func<SavedMachine, string?> validate)
    {
        var d = new MachineDialog(initial, title, validate) { Owner = owner };
        return d.ShowDialog() == true ? d.Result : null;
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        string? error = null;
        if (!int.TryParse(PortBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port))
        {
            error = "Port 0 (genel port) ile 65535 arasında bir sayı olmalı.";
        }
        var m = MachineBook.Normalize(new SavedMachine
        {
            Customer = CustomerBox.Text,
            Name = NameBox.Text,
            Ip = IpBox.Text,
            Port = port,
            Note = NoteBox.Text,
        });
        error ??= _validate(m);
        if (error is not null)
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        Result = m;
        DialogResult = true;
    }
}
