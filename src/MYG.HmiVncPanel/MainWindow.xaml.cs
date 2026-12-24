using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using MYG.HmiVncPanel.ViewModels;

namespace MYG.HmiVncPanel;

public partial class MainWindow : Window
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private readonly MainViewModel _vm;
    private bool _cleanupDone;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        vm.Confirm = text => MessageBox.Show(this, text, "HMI VNC Paneli", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

        vm.AskPassword = () => PasswordDialog.Ask(this);
        vm.AskMachine = (initial, title, validate) => MachineDialog.Ask(this, initial, title, validate);
        vm.PickExportPath = () =>
        {
            var d = new Microsoft.Win32.SaveFileDialog { Filter = "Makine listesi (*.json)|*.json", FileName = "kayitli-makineler.json", DefaultExt = ".json" };
            return d.ShowDialog(this) == true ? d.FileName : null;
        };
        vm.PickImportPath = () =>
        {
            var d = new Microsoft.Win32.OpenFileDialog { Filter = "Makine listesi (*.json)|*.json|Tüm dosyalar (*.*)|*.*" };
            return d.ShowDialog(this) == true ? d.FileName : null;
        };

        // Günlük hep son satırı göstersin
        ((INotifyCollectionChanged)vm.Logs).CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add)
            {
                // Yerleşim bittikten sonra kaydır (ScrollIntoView + piksel kaydırma WPF'te kilitlenebiliyor)
                Dispatcher.BeginInvoke(LogScroll.ScrollToEnd, System.Windows.Threading.DispatcherPriority.Background);
            }
        };

        IpBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && vm.StartForwardCommand.CanExecute(null))
            {
                vm.StartForwardCommand.Execute(null);
            }
        };

        SourceInitialized += (_, _) => ApplyDwmStyle();
        StateChanged += (_, _) => UpdateMaximizedLook();

        ContentRendered += async (_, _) => await vm.InitializeAsync();
        Activated += (_, _) =>
        {
            // Pencereye dönülünce açık pencere listesi güncellensin (meşgulken listeye dokunma)
            if (!vm.IsBusy) vm.RefreshWindowsCommand.Execute(null);
        };
    }

    /// <summary>Windows 11: yuvarlak köşe + koyu sistem menüsü/çerçeve. Windows 10'da sessizce yok sayılır.</summary>
    private void ApplyDwmStyle()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var round = DwmwcpRound;
        var dark = 1;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
    }

    /// <summary>
    /// Ekranı kaplayınca Windows pencereyi kenar kalınlığı kadar ekran dışına taşırır; içerik kesilmesin diye
    /// o kadar iç boşluk verilir. Büyüt/geri al simgesi de değişir.
    /// </summary>
    private void UpdateMaximizedLook()
    {
        var max = WindowState == WindowState.Maximized;
        var f = SystemParameters.WindowResizeBorderThickness;
        RootBorder.Margin = max ? new Thickness(f.Left + 4, f.Top + 4, f.Right + 4, f.Bottom + 4) : new Thickness(0);
        RootBorder.BorderThickness = new Thickness(max ? 0 : 1);
        MaxButton.Content = max ? "\uE923" : "\uE922";
        MaxButton.ToolTip = max ? "Önceki boyut" : "Ekranı kapla";
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnMaximizeRestore(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private async void OnShowQr(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Services.LocalAddress a
            && await _vm.GetQrUrlAsync(a) is { } url)
        {
            QrDialog.Show(this, a, url, _vm.Port);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnWindowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.ShareWindowCommand.CanExecute(null))
        {
            _vm.ShareWindowCommand.Execute(null);
        }
    }

    /// <summary>X ile kapatılınca da paylaşım ve yönlendirme kapatılır (eski paneldeki "Çıkış (her şeyi kapatır)").</summary>
    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_cleanupDone)
        {
            base.OnClosing(e);
            return;
        }
        e.Cancel = true;
        ClosingOverlay.Visibility = Visibility.Visible;
        IsEnabled = false;
        try
        {
            await _vm.ShutdownAsync();
        }
        finally
        {
            _cleanupDone = true;
            Close();
        }
    }
}
