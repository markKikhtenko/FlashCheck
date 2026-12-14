using System.Windows;
using System.Windows.Threading;
using FlashCheck.App.Localization;
using FlashCheck.App.Services;
using FlashCheck.App.Themes;
using FlashCheck.App.ViewModels;

namespace FlashCheck.App;

public partial class App : Application
{
    private AppSettings? _settings;
    private DeviceService? _devices;
    private HistoryService? _history;
    private MainViewModel? _main;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        try
        {
            _settings = AppSettings.Load();
            Loc.SetLanguage(_settings.Language);
            ThemeManager.Apply(_settings.Theme);

            _devices = new DeviceService();
            _history = new HistoryService();
            _main = new MainViewModel(_devices, _history, _settings);
            var historyViewModel = new HistoryViewModel(_history, () => _main.Selected);
            _main.AttachHistory(historyViewModel);
            historyViewModel.Reload();

            var window = new MainWindow(_main);
            MainWindow = window;
            window.Show();
            _devices.Start();

            if (_settings.CheckUpdatesOnStart)
                Dispatcher.BeginInvoke(DispatcherPriority.Background, _main.Update.Check);
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                "FlashCheck не удалось запустить.\n\n" + exception.Message,
                "FlashCheck",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        _main?.Dispose();
        _devices?.Dispose();
        _history?.Dispose();
        _settings?.Save();
        base.OnExit(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            "Непредвиденная ошибка:\n\n" + e.Exception.Message,
            "FlashCheck",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }
}
