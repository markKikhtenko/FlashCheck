using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FlashCheck.App.Localization;
using FlashCheck.App.Services;
using FlashCheck.App.ViewModels;
using FlashCheck.Core.Models;
using FlashCheck.Windows.Format;
using FlashCheck.Windows.Safety;

namespace FlashCheck.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _main;
    private bool _initializing = true;

    public MainWindow(MainViewModel main)
    {
        _main = main;
        InitializeComponent();
        DataContext = main;
        Loc.LanguageChanged += OnLanguageChanged;
        _main.Update.PropertyChanged += OnUpdatePropertyChanged;
        _main.SessionFinished += OnSessionFinished;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        ModeCombo.SelectedIndex = (int)_main.Mode;
        SerialModeCombo.SelectedIndex = (int)_main.Serial.Mode;
        ThemeCombo.SelectedIndex = _main.Settings.Theme == "light" ? 1 : 0;
        LanguageCombo.SelectedIndex = _main.Settings.Language == "en" ? 1 : 0;
        _initializing = false;
        ApplyLocalization();
        UpdateDownloadButton();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindVisualParent<Button>(source) is not null)
            return;

        if (e.ClickCount == 2)
        {
            ToggleMaximized();
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e) => ToggleMaximized();

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_StateChanged(object? sender, EventArgs e) =>
        MaximizeButton.Content = WindowState == WindowState.Maximized ? "❐" : "□";

    private void ToggleMaximized() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private static T? FindVisualParent<T>(DependencyObject child) where T : DependencyObject
    {
        for (DependencyObject? current = child; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is T match) return match;
        return null;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_main.IsRunning && MessageBox.Show(
                "Проверка ещё выполняется. Остановить её и закрыть FlashCheck?",
                "FlashCheck",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }
        _main.Stop();
        Loc.LanguageChanged -= OnLanguageChanged;
        _main.Update.PropertyChanged -= OnUpdatePropertyChanged;
        _main.SessionFinished -= OnSessionFinished;
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => RunUi(_main.RefreshDevices);

    private void AddDemoButton_Click(object sender, RoutedEventArgs e)
    {
        var scenario = DemoCombo.SelectedIndex switch
        {
            1 => DemoScenario.Fake,
            2 => DemoScenario.Corrupted,
            3 => DemoScenario.Slow,
            _ => DemoScenario.Healthy,
        };
        RunUi(() => _main.AddDemo(scenario));
    }

    private void ModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModeCombo.SelectedIndex >= 0)
            _main.Mode = (DiagnosticMode)ModeCombo.SelectedIndex;
    }

    private void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (_main.Selected is not { } device)
        {
            MessageBox.Show(Loc.T("msg.no.device"), "FlashCheck", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_main.NeedsConfirmation(device))
        {
            bool confirmed = _main.Mode == DiagnosticMode.DestructiveFull
                ? ConfirmDestructive()
                : MessageBox.Show(
                    "Выбран внешний накопитель. FlashCheck создаст тестовые файлы только в свободном месте. Продолжить?",
                    Loc.T("confirm.external.title"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) == MessageBoxResult.Yes;
            if (!confirmed) return;
        }

        if (_main.NeedsElevation(device))
        {
            if (MessageBox.Show(
                    Loc.T("elevation.text"),
                    Loc.T("elevation.title"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (ElevationHelper.RelaunchElevated()) Close();
            return;
        }

        RunUi(() =>
        {
            string? message = _main.Start(out var startedFor);
            if (!string.IsNullOrWhiteSpace(message))
                MessageBox.Show(message, "FlashCheck", MessageBoxButton.OK,
                    startedFor is null ? MessageBoxImage.Warning : MessageBoxImage.Information);
        });
    }

    private void StopButton_Click(object sender, RoutedEventArgs e) => _main.Stop();

    private void SerialModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SerialModeCombo.SelectedIndex >= 0)
            _main.Serial.Mode = (DiagnosticMode)SerialModeCombo.SelectedIndex;
    }

    private void SerialStartButton_Click(object sender, RoutedEventArgs e)
    {
        if (_main.Serial.Mode == DiagnosticMode.DestructiveFull)
        {
            MessageBox.Show(
                "Разрушительный режим нельзя запускать автоматически для партии. Выберите безопасный режим либо запускайте каждую карту вручную.",
                "FlashCheck",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }
        _main.StartSerial();
    }

    private void SerialStopButton_Click(object sender, RoutedEventArgs e) => _main.StopSerial();

    private void HistoryRefreshButton_Click(object sender, RoutedEventArgs e) => RunUi(_main.History.Reload);

    private void CompareHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        string comparison = _main.History.CompareSelected();
        if (!string.IsNullOrWhiteSpace(comparison))
            MessageBox.Show(comparison, Loc.T("history.compare"), MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ExportSelectedHtml_Click(object sender, RoutedEventArgs e) => RunUi(_main.History.ExportSelectedHtml);
    private void ExportSelectedCsv_Click(object sender, RoutedEventArgs e) => RunUi(_main.History.ExportSelectedCsv);
    private void ExportSelectedJson_Click(object sender, RoutedEventArgs e) => RunUi(_main.History.ExportSelectedJson);
    private void ExportAllHtml_Click(object sender, RoutedEventArgs e) => RunUi(_main.History.ExportAllHtml);
    private void ExportAllCsv_Click(object sender, RoutedEventArgs e) => RunUi(_main.History.ExportAllCsv);
    private void ExportAllJson_Click(object sender, RoutedEventArgs e) => RunUi(_main.History.ExportAllJson);
    private void ClearHistoryButton_Click(object sender, RoutedEventArgs e) => RunUi(_main.History.ClearAll);

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initializing && ThemeCombo.SelectedIndex >= 0)
            _main.Settings.Theme = ThemeCombo.SelectedIndex == 1 ? "light" : "dark";
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initializing && LanguageCombo.SelectedIndex >= 0)
            _main.Settings.Language = LanguageCombo.SelectedIndex == 1 ? "en" : "ru";
    }

    private void CheckUpdateButton_Click(object sender, RoutedEventArgs e) => _main.Update.Check();
    private void DownloadUpdateButton_Click(object sender, RoutedEventArgs e) => _main.Update.Download();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            RunUi(_main.RefreshDevices);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _main.IsRunning)
        {
            _main.Stop();
            e.Handled = true;
        }
    }

    private bool ConfirmDestructive()
    {
        string word = Loc.T("msg.confirmation.word");
        var input = new TextBox { Margin = new Thickness(0, 8, 0, 14) };
        var confirm = new Button
        {
            Content = Loc.T("ok"),
            IsEnabled = false,
            MinWidth = 100,
            Style = (Style)FindResource("DangerButton"),
        };
        var cancel = new Button { Content = Loc.T("cancel"), MinWidth = 100, Margin = new Thickness(8, 0, 0, 0) };
        var dialog = new Window
        {
            Owner = this,
            Title = Loc.T("confirm.destructive.title"),
            Width = 510,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock
        {
            Text = Loc.T("confirm.destructive.text"),
            TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeights.SemiBold,
        });
        panel.Children.Add(new TextBlock
        {
            Text = Loc.T("confirm.destructive.type"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 14, 0, 0),
        });
        panel.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(confirm);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        input.TextChanged += (_, _) => confirm.IsEnabled = string.Equals(input.Text.Trim(), word, StringComparison.Ordinal);
        confirm.Click += (_, _) => dialog.DialogResult = true;
        cancel.Click += (_, _) => dialog.DialogResult = false;
        dialog.Loaded += (_, _) => input.Focus();
        return dialog.ShowDialog() == true;
    }

    private void OnLanguageChanged()
    {
        _main.RefreshLocalizedText();
        ApplyLocalization();
    }

    private void ApplyLocalization()
    {
        Title = Loc.T("app.title");
        DiagnosticsTab.Header = Loc.Language == "en" ? "Diagnostics" : "Диагностика";
        SerialTab.Header = Loc.T("serial.title");
        HistoryTab.Header = Loc.T("history.title");
        SettingsTab.Header = Loc.T("settings.title");
        DevicesHeader.Text = Loc.Language == "en" ? "Drives" : "Накопители";
        RefreshButton.Content = Loc.T("refresh");
        AddDemoButton.Content = Loc.T("demo.add");
        ModeHeader.Text = Loc.Language == "en" ? "Check mode" : "Режим проверки";
        StartButton.Content = Loc.T("run");
        StopButton.Content = Loc.T("stop");
        WriteCaption.Text = Loc.T("write.speed");
        ReadCaption.Text = Loc.T("read.speed");
        ElapsedCaption.Text = Loc.T("elapsed");
        EtaCaption.Text = Loc.T("eta");
        ErrorsCaption.Text = Loc.T("errors");
        ChartTab.Header = Loc.T("tab.chart");
        MapTab.Header = Loc.T("tab.map");
        LogTab.Header = Loc.T("tab.log");
        VerdictTab.Header = Loc.T("tab.verdict");
        SerialHeader.Text = Loc.T("serial.title");
        SerialDescription.Text = Loc.T("serial.desc");
        SerialStartButton.Content = Loc.T("serial.start");
        SerialStopButton.Content = Loc.T("serial.stop");
        HistoryRefreshButton.Content = Loc.T("refresh");
        OnlyDeviceCheck.Content = Loc.T("history.same.device");
        UpdatesCheck.Content = Loc.T("settings.updates");
        CheckUpdateButton.Content = Loc.T("update.check");
        DownloadUpdateButton.Content = Loc.T("update.download");

        SetModeLabels(ModeCombo);
        SetModeLabels(SerialModeCombo);
        ((ComboBoxItem)DemoCombo.Items[0]).Content = Loc.T("demo.healthy");
        ((ComboBoxItem)DemoCombo.Items[1]).Content = Loc.T("demo.fake");
        ((ComboBoxItem)DemoCombo.Items[2]).Content = Loc.T("demo.corrupted");
        ((ComboBoxItem)DemoCombo.Items[3]).Content = Loc.T("demo.slow");
    }

    private static void SetModeLabels(ComboBox combo)
    {
        ((ComboBoxItem)combo.Items[0]).Content = Loc.T("mode.quick");
        ((ComboBoxItem)combo.Items[1]).Content = Loc.T("mode.safefull");
        ((ComboBoxItem)combo.Items[2]).Content = Loc.T("mode.destructive");
        ((ComboBoxItem)combo.Items[3]).Content = Loc.T("mode.benchmark");
    }

    private void OnUpdatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(UpdateViewModel.DownloadVisible) or null)
            UpdateDownloadButton();
    }

    private void UpdateDownloadButton() =>
        DownloadUpdateButton.Visibility = _main.Update.DownloadVisible ? Visibility.Visible : Visibility.Collapsed;

    private async void OnSessionFinished(SessionResult result)
    {
        VerdictTab.IsSelected = true;
        if (_main.Serial.IsActive) SerialTab.IsSelected = true;
        if (result.Mode != DiagnosticMode.DestructiveFull ||
            result.Termination != Termination.Completed ||
            result.Device.IsEmulated ||
            result.Device.PhysicalDriveNumber is not { } diskNumber) return;

        if (MessageBox.Show(
                Loc.T("format.offer.text"),
                Loc.T("format.offer.title"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        var options = ShowFormatDialog(result);
        if (options is null) return;

        long partitionBytes = options.LimitToConfirmed && result.Capacity.ConfirmedCapacityBytes > 0
            ? result.Capacity.ConfirmedCapacityBytes
            : result.Device.ReportedCapacityBytes;
        IsEnabled = false;
        try
        {
            var prepared = await Task.Run(() => DiskPreparer.CreatePartitionAndFormat(
                diskNumber,
                result.Device.ReportedCapacityBytes,
                partitionBytes,
                options.FileSystem,
                options.Label,
                progress => Dispatcher.BeginInvoke(() => _main.StatusText = progress),
                CancellationToken.None));
            MessageBox.Show(
                prepared.Message,
                Loc.T("format.offer.title"),
                MessageBoxButton.OK,
                prepared.Success ? MessageBoxImage.Information : MessageBoxImage.Error);
            if (prepared.Success) _main.RefreshDevices();
        }
        catch (Exception exception)
        {
            MessageBox.Show(exception.Message, Loc.T("format.offer.title"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private FormatOptions? ShowFormatDialog(SessionResult result)
    {
        long confirmed = result.Capacity.ConfirmedCapacityBytes;
        bool canLimit = confirmed > 0 && confirmed < result.Device.ReportedCapacityBytes;
        var fileSystem = new ComboBox { Margin = new Thickness(0, 4, 0, 12) };
        var label = new TextBox { Text = "FLASHCHECK", Margin = new Thickness(0, 4, 0, 12) };
        var limit = new CheckBox
        {
            Content = Loc.T("format.size.limit"),
            IsChecked = canLimit,
            IsEnabled = canLimit,
            Margin = new Thickness(0, 0, 0, 16),
        };

        void RefreshFileSystems()
        {
            long size = limit.IsChecked == true && canLimit ? confirmed : result.Device.ReportedCapacityBytes;
            string recommended = VolumeFormatter.RecommendedFileSystem(size);
            string? previous = fileSystem.SelectedItem as string;
            fileSystem.Items.Clear();
            foreach (string value in VolumeFormatter.AvailableFileSystems(size)) fileSystem.Items.Add(value);
            fileSystem.SelectedItem = fileSystem.Items.Contains(previous) ? previous : recommended;
        }

        var dialog = new Window
        {
            Owner = this,
            Title = Loc.T("format.offer.title"),
            Width = 480,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var format = new Button
        {
            Content = Loc.T("format.run"),
            MinWidth = 110,
            Style = (Style)FindResource("AccentButton"),
        };
        var cancel = new Button { Content = Loc.T("cancel"), MinWidth = 100, Margin = new Thickness(8, 0, 0, 0) };
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = Loc.T("format.fs") });
        panel.Children.Add(fileSystem);
        panel.Children.Add(new TextBlock { Text = Loc.T("format.label") });
        panel.Children.Add(label);
        panel.Children.Add(limit);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(format);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        limit.Checked += (_, _) => RefreshFileSystems();
        limit.Unchecked += (_, _) => RefreshFileSystems();
        format.Click += (_, _) => dialog.DialogResult = true;
        cancel.Click += (_, _) => dialog.DialogResult = false;
        RefreshFileSystems();

        return dialog.ShowDialog() == true && fileSystem.SelectedItem is string selected
            ? new FormatOptions(selected, label.Text.Trim(), limit.IsChecked == true)
            : null;
    }

    private static void RunUi(Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            MessageBox.Show(exception.Message, "FlashCheck", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private sealed record FormatOptions(string FileSystem, string Label, bool LimitToConfirmed);
}
