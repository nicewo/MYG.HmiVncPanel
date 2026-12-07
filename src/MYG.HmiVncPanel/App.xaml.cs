using System.Windows;
using System.Windows.Threading;
using MYG.HmiVncPanel.Services;
using MYG.HmiVncPanel.ViewModels;

namespace MYG.HmiVncPanel;

public partial class App : Application
{
    private AppLog? _log;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _log = new AppLog();
        DispatcherUnhandledException += OnUnhandled;
        UiHangDetector.Start(Dispatcher, _log);

        var vm = new MainViewModel(_log, new SettingsService(), new PortForwardService(_log), new VncShareService(_log),
            new UpdateService(_log), new VncInstaller(_log));
        // Windows kapanırken / yeniden başlarken / oturum kapanırken: yönlendirme kalıcı kalmasın
        SessionEnding += (_, _) => vm.ShutdownNow();

        var window = new MainWindow(vm);
        MainWindow = window;
        window.Show();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _log?.Error($"Beklenmeyen hata: {e.Exception}");
        e.Handled = true;
    }
}
