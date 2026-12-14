using System.Collections.ObjectModel;
using FlashCheck.Core;
using FlashCheck.Core.Engine;
using FlashCheck.Core.Models;
using FlashCheck.Core.Reports;
using FlashCheck.Core.Safety;
using FlashCheck.App.Localization;
using FlashCheck.App.Services;
using FlashCheck.App.ViewModels;

namespace FlashCheck.App.ViewModels;

/// <summary>Главная модель: устройства, режим, запуск/остановка проверки, вкладки.</summary>
public sealed class MainViewModel : ViewModelBase, IDisposable
{
    private readonly DeviceService _devices;
    private readonly HistoryService _history;
    private readonly AppSettings _settings;
    private readonly SessionRunner _runner = new();
    private DeviceInfo? _selected;
    private DiagnosticMode _mode = DiagnosticMode.Quick;
    private string _statusText = string.Empty;

    public MainViewModel(DeviceService devices, HistoryService history, AppSettings settings)
    {
        _devices = devices;
        _history = history;
        _settings = settings;
        Serial = new SerialModeViewModel(devices);
        Serial.Prefix = settings.BatchPrefix;
        Serial.Mode = (DiagnosticMode)Math.Clamp(settings.BatchModeIndex, 0, 3);
        Settings = new SettingsViewModel(settings);
        Update = new UpdateViewModel(settings);
        _mode = (DiagnosticMode)Math.Clamp(_settings.LastModeIndex, 0, 3);
        Session = new SessionViewModel();

        _runner.Snapshot += snapshot =>
        {
            Session.Update(snapshot);
        };
        _runner.Finished += result => OnFinished(result);

        _devices.DevicesChanged += () =>
        {
            OnPropertyChanged(nameof(Devices));
            if (_selected is not null && Devices.All(d => d.IdentityKey != _selected.IdentityKey))
            {
                Selected = Devices.FirstOrDefault();
            }
            else if (_selected is null)
            {
                Selected = Devices.FirstOrDefault();
            }
            TryStartNextSerial();
        };

        RefreshDevices();
        if (_selected is null) _selected = Devices.FirstOrDefault();
    }

    public ObservableCollection<DeviceInfo> Devices => _devices.Devices;

    public SessionViewModel Session { get; }

    public HistoryViewModel History { get; private set; } = null!;

    public SettingsViewModel Settings { get; }

    public UpdateViewModel Update { get; }

    public void AttachHistory(HistoryViewModel history) => History = history;

    public DeviceInfo? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                OnPropertyChanged(nameof(DeviceHeader));
                OnPropertyChanged(nameof(DeviceDetails));
                OnPropertyChanged(nameof(CanStart));
                OnPropertyChanged(nameof(IsWritableDevice));
                OnPropertyChanged(nameof(SmartRows));
            }
        }
    }

    public bool IsRunning => _runner.IsRunning;

    public DiagnosticMode Mode
    {
        get => _mode;
        set
        {
            if (Set(ref _mode, value))
            {
                _settings.LastModeIndex = (int)value;
                OnPropertyChanged(nameof(ModeDescription));
                OnPropertyChanged(nameof(DestructiveSelected));
            }
        }
    }

    public string ModeDescription => Mode switch
    {
        DiagnosticMode.Quick => Loc.T("mode.quick.desc"),
        DiagnosticMode.SafeFull => Loc.T("mode.safefull.desc"),
        DiagnosticMode.DestructiveFull => Loc.T("mode.destructive.desc"),
        _ => Loc.T("mode.benchmark.desc"),
    };

    public bool DestructiveSelected => Mode == DiagnosticMode.DestructiveFull;

    public string DeviceHeader => Selected is null ? Loc.T("msg.no.device") : Selected.DisplayName;

    public IReadOnlyList<DetailRow> DeviceDetails
    {
        get
        {
            if (Selected is not { } device) return [];
            var rows = new List<DetailRow>
            {
                new(Loc.T("device"), device.DisplayName),
                new(Loc.T("capacity"), Formatting.Bytes(device.ReportedCapacityBytes)),
                new(Loc.T("filesystem"), device.FileSystem ?? "—"),
                new(Loc.T("serial.number"), string.IsNullOrEmpty(device.SerialNumber) ? "— (устройство не сообщает)" : device.SerialNumber!),
                new(device.VolumeSerial is null ? "—" : "Серийный номер тома", device.VolumeSerial ?? "—"),
                new(Loc.T("bus"), $"{ReportGenerator.BusLabel(device.BusType)} · {device.Kind}"),
                new(Loc.T("sector"), $"{device.BytesPerLogicalSector} / {device.BytesPerPhysicalSector} Б"),
                new(Loc.T("free"), device.FreeBytes is { } free ? Formatting.Bytes(free) : "—"),
                new(Loc.T("identity"), device.IdentityKey),
            };
            if (device.IsEmulated) rows.Add(new("Источник", "встроенный эмулятор (демонстрация)"));
            if (device.IsReadOnly) rows.Add(new("Защита от записи", "да"));
            if (device.HasSystemPartitions || device.IsSystemDisk) rows.Add(new("Системный диск", "проверка запрещена"));
            return rows;
        }
    }

    public IReadOnlyList<SmartAttribute> SmartRows =>
        Selected?.Smart is { Count: > 0 } smart ? smart : [];

    public bool CanStart => Selected is not null && !_runner.IsRunning;

    public bool IsWritableDevice => Selected is not null && !Selected.IsReadOnly;

    public bool CanStop => _runner.IsRunning;

    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }

    public event Action<SessionResult>? SessionFinished;

    public void RefreshDevices()
    {
        _devices.Refresh();
        OnPropertyChanged(nameof(Devices));
        Selected ??= Devices.FirstOrDefault();
    }

    public DeviceInfo AddDemo(DemoScenario scenario)
    {
        var device = _devices.AddDemo(scenario);
        Selected = device;
        StatusText = Loc.T("msg.demo.note");
        return device;
    }

    public DiagnosticRequest BuildRequest(DeviceInfo device) => new(
        device, Mode, _settings.BuildOptions(), _devices.CreateAccess(device));

    /// <summary>Запуск проверки. Возвращает null, если запуск заблокирован; иначе — текст предупреждения.</summary>
    public string? Start(out DeviceInfo? startedFor)
    {
        startedFor = null;
        if (Selected is not { } device) return Loc.T("msg.no.device");
        if (_runner.IsRunning) return null;

        var safety = SafetyRules.Evaluate(device, Mode);
        if (!safety.Allowed)
            return "Запуск невозможен:\n" + string.Join("\n", safety.Reasons);

        var request = BuildRequest(device);
        startedFor = device;
        Session.Begin();
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanStop));
        _runner.Start(request);
        StatusText = $"Проверка запущена: {device.DisplayName}";
        return safety.Warnings.Count > 0 ? string.Join("\n", safety.Warnings) : null;
    }

    public bool NeedsConfirmation(DeviceInfo device) =>
        SafetyRules.Evaluate(device, Mode).RequiresConfirmation;

    public bool NeedsElevation(DeviceInfo device) =>
        SafetyRules.Evaluate(device, Mode).RequiresElevation && !Windows.Safety.ElevationHelper.IsElevated();

    public void Stop()
    {
        _runner.Stop();
    }

    private void OnFinished(SessionResult result)
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanStop));
        Session.Finish(result);
        StatusText = result.VerdictSummary;

        // Результат в историю.
        ApplyBatchInfo(result);
        _history.Database.AddRun(result);
        History.Reload();
        if (Serial.IsActive)
        {
            Serial.MarkHandled(result.Device);
            Serial.RegisterResult(result);
            Serial.RefreshBatchResults(_history);
        }
        SessionFinished?.Invoke(result);
    }

    public SerialModeViewModel Serial { get; }

    private void ApplyBatchInfo(SessionResult result)
    {
        if (!Serial.IsActive) return;
        result.BatchId = Serial.BatchId;
        result.SerialOrdinal = Serial.TakeOrdinalFor(result.Device);
        result.UserLabel = Serial.LabelFor(result.SerialOrdinal.Value);
        var comment = Serial.TakeComment();
        if (!string.IsNullOrWhiteSpace(comment)) result.Comment = comment;
    }

    public void StartSerial()
    {
        if (IsRunning || Serial.IsActive) return;
        _settings.BatchPrefix = Serial.Prefix;
        _settings.BatchModeIndex = (int)Serial.Mode;
        _settings.Save();
        Serial.Start();
        Mode = Serial.Mode;
        TryStartNextSerial();
    }

    public void StopSerial() => Serial.Stop();

    private void TryStartNextSerial()
    {
        if (!Serial.IsActive || IsRunning) return;
        var device = Devices.FirstOrDefault(d => !Serial.WasHandled(d));
        if (device is null) return;
        var safety = SafetyRules.Evaluate(device, Serial.Mode);
        if (!safety.Allowed || safety.RequiresConfirmation || safety.RequiresElevation)
        {
            Selected = device;
            StatusText = safety.Allowed
                ? "Новое устройство требует ручного подтверждения — запустите проверку на вкладке «Диагностика»."
                : "Новое устройство найдено, но проверка заблокирована правилами безопасности.";
            return;
        }
        Selected = device;
        Mode = Serial.Mode;
        Start(out _);
    }

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(ModeDescription));
        OnPropertyChanged(nameof(DeviceHeader));
        OnPropertyChanged(nameof(DeviceDetails));
    }

    public void Dispose() => _runner.Dispose();
}

public sealed record DetailRow(string Key, string Value);
