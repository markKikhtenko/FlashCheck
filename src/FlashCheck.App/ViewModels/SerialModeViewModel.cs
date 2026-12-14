using System.Collections.ObjectModel;
using FlashCheck.Core.Engine;
using FlashCheck.Core.History;
using FlashCheck.Core.Models;
using FlashCheck.App.Localization;
using FlashCheck.App.Services;
using FlashCheck.App.ViewModels;

namespace FlashCheck.App.ViewModels;

/// <summary>
/// Серийная проверка: один профиль на партию накопителей, порядковые номера и метки,
/// сводная статистика партии. Приложение само определяет новое устройство.
/// </summary>
public sealed class SerialModeViewModel : ViewModelBase
{
    private readonly DeviceService _devices;
    private SerialBatch? _batch;
    private string _prefix = "SD";
    private DiagnosticMode _mode = DiagnosticMode.Quick;
    private string _pendingComment = string.Empty;
    private string _lastResult = string.Empty;
    public SerialModeViewModel(DeviceService devices)
    {
        _devices = devices;
    }

    public Guid? BatchId => _batch?.Id;
    public bool IsActive => _batch is not null;
    public string PendingComment { get => _pendingComment; set => Set(ref _pendingComment, value); }

    public string Prefix
    {
        get => _prefix;
        set
        {
            if (Set(ref _prefix, value) && !IsActive) _batch = null;
            OnPropertyChanged(nameof(BatchTitle));
        }
    }

    public DiagnosticMode Mode
    {
        get => _mode;
        set => Set(ref _mode, value);
    }

    public string BatchTitle => IsActive
        ? $"{Loc.T("msg.batch.active")} · {LabelFor(_batch!.NextOrdinal)}"
        : Loc.T("serial.title");

    public int DoneCount => _batch is null ? 0 : Math.Max(0, _batch.NextOrdinal - 1);

    public string LastResult { get => _lastResult; private set => Set(ref _lastResult, value); }

    /// <summary>Результаты текущей партии (обновляются из истории).</summary>
    public ObservableCollection<HistoryRecord> BatchResults { get; } = [];

    public HistoryStatistics BatchStats { get; private set; } = HistoryStatistics.Empty;

    public string StatsText => $"PASS: {BatchStats.Pass}   WARNING: {BatchStats.Warning}   FAIL: {BatchStats.Fail}   FAKE: {BatchStats.Fake}   INCONCLUSIVE: {BatchStats.Inconclusive}";

    /// <summary>Начинает новую партию.</summary>
    public void Start()
    {
        _batch = new SerialBatch(Guid.NewGuid(), DateTime.UtcNow, string.IsNullOrWhiteSpace(Prefix) ? "SD" : Prefix.Trim(), Mode);
        PendingComment = string.Empty;
        LastResult = string.Empty;
        RefreshBatchResults(null);
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(BatchTitle));
        OnPropertyChanged(nameof(DoneCount));
    }

    /// <summary>Завершает партию.</summary>
    public void Stop()
    {
        _batch = null;
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(BatchTitle));
        OnPropertyChanged(nameof(DoneCount));
    }

    public int TakeOrdinalFor(DeviceInfo device)
    {
        var batch = _batch ?? throw new InvalidOperationException("серийная партия не активна");
        return batch.ReserveOrdinal();
    }

    public string LabelFor(int ordinal) => (_batch ?? new SerialBatch(Guid.Empty, DateTime.UtcNow, Prefix, Mode)).LabelFor(ordinal);

    /// <summary>Накопитель уже обрабатывался в партии?</summary>
    public bool WasHandled(DeviceInfo device) => _batch is not null && _batch.HandledIdentityKeys.Contains(device.IdentityKey);

    public void MarkHandled(DeviceInfo device) => _batch?.HandledIdentityKeys.Add(device.IdentityKey);

    /// <summary>Комментарий, который пользователь ввёл для следующей карты.</summary>
    public string TakeComment()
    {
        string comment = PendingComment;
        PendingComment = string.Empty;
        OnPropertyChanged(nameof(PendingComment));
        return comment;
    }

    /// <summary>Обновляет сводку партии из истории.</summary>
    public void RefreshBatchResults(HistoryService? history)
    {
        if (_batch is null || history is null)
        {
            BatchResults.Clear();
            BatchStats = HistoryStatistics.Empty;
            OnPropertyChanged(nameof(StatsText));
            return;
        }
        var records = history.Database.GetRuns(batchId: _batch.Id);
        BatchResults.Clear();
        foreach (var record in records.OrderBy(r => r.SerialOrdinal ?? int.MaxValue)) BatchResults.Add(record);
        BatchStats = history.Database.GetStatistics(batchId: _batch.Id);
        OnPropertyChanged(nameof(StatsText));
        OnPropertyChanged(nameof(DoneCount));
    }

    /// <summary>Формирует итоговую строку по завершённой проверке партии.</summary>
    public void RegisterResult(SessionResult result)
    {
        string label = result.UserLabel ?? string.Empty;
        LastResult = $"{label}: {VerdictNames.Short(result.Verdict)} — {result.VerdictSummary}";
        OnPropertyChanged(nameof(BatchTitle));
        OnPropertyChanged(nameof(DoneCount));
    }
}
