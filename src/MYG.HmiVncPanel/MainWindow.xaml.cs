using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using MYG.HmiVncPanel.ViewModels;

namespace MYG.HmiVncPanel;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private bool _cleanupDone;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        vm.Confirm = text => MessageBox.Show(this, text, "HMI VNC Paneli", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

        vm.AskPassword = () => PasswordDialog.Ask(this);

        // Günlük hep son satırı göstersin
        ((INotifyCollectionChanged)vm.Logs).CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && vm.Logs.Count > 0)
            {
                LogList.ScrollIntoView(vm.Logs[^1]);
            }
        };

        IpBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && vm.StartForwardCommand.CanExecute(null))
            {
                vm.StartForwardCommand.Execute(null);
            }
        };

        ContentRendered += async (_, _) => await vm.InitializeAsync();
        Activated += (_, _) =>
        {
            // Pencereye dönülünce açık pencere listesi güncellensin (meşgulken listeye dokunma)
            if (!vm.IsBusy) vm.RefreshWindowsCommand.Execute(null);
        };
    }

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
