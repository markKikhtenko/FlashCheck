using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using FlashCheck.Core;
using FlashCheck.Core.Engine;
using FlashCheck.Core.History;
using FlashCheck.Core.Models;
using FlashCheck.Core.Reports;
using FlashCheck.App.Localization;
using FlashCheck.App.Services;
using FlashCheck.App.ViewModels;

namespace FlashCheck.App.ViewModels;

/// <summary>История проверок: фильтры, сравнение повторных проверок, экспорт HTML/CSV/JSON.</summary>
public sealed class HistoryViewModel : ViewModelBase
{
    private readonly HistoryService _history;
    private readonly Func<DeviceInfo?> _selectedDevice;
    private HistoryRecord? _selectedRecord;
    private bool _onlySelectedDevice;
    private string _details = string.Empty;

    public HistoryViewModel(HistoryService history, Func<DeviceInfo?> selectedDevice)
    {
        _history = history;
        _selectedDevice = selectedDevice;
    }

    public ObservableCollection<HistoryRecord> Records { get; } = [];

    public HistoryRecord? SelectedRecord
    {
        get => _selectedRecord;
        set
        {
            if (Set(ref _selectedRecord, value))
            {
                Details = Describe(value);
                OnPropertyChanged(nameof(CanCompare));
                OnPropertyChanged(nameof(CanExportSelected));
            }
        }
    }

    public bool OnlySelectedDevice
    {
        get => _onlySelectedDevice;
        set
        {
            if (Set(ref _onlySelectedDevice, value)) Reload();
        }
    }

    public string Details { get => _details; private set => Set(ref _details, value); }

    public bool CanCompare => SelectedRecord is not null &&
        _history.Database.GetRuns(historyKey: SelectedRecord.DeviceHistoryKey).Count > 1;

    public bool CanExportSelected => SelectedRecord is not null;

    public void Reload()
    {
        string? key = _onlySelectedDevice ? _selectedDevice()?.HistoryKey : null;
        Records.Clear();
        foreach (var record in _history.Database.GetRuns(historyKey: key))
            Records.Add(record);
        OnPropertyChanged(nameof(HasAny));
    }

    public bool HasAny => Records.Count > 0;

    /// <summary>Текстовые подробности выбранной записи: заключение, ошибки, сравнение с прошлой проверкой.</summary>
    private string Describe(HistoryRecord? record)
    {
        if (record is null) return string.Empty;
        var lines = new List<string>
        {
            $"{record.DisplayTitle} · {VerdictNames.Mode(record.Mode)} · {VerdictNames.Title(record.Verdict)}",
            $"Начало: {Formatting.DateTimeLocal(record.StartedUtc)}   Длительность: {Formatting.Duration(record.Duration)}",
            $"Ёмкость заявлена {Formatting.Bytes(record.ReportedCapacityBytes)}, подтверждено {Formatting.Bytes(record.ConfirmedCapacityBytes)}, проверено {Formatting.Bytes(record.VerifiedBytes)} ({Formatting.Percent(record.CoveragePercent, 0)})",
            $"Запись {Formatting.Mbps(record.SeqWriteMbps)}, чтение {Formatting.Mbps(record.SeqReadMbps)}, 4K: {record.RandomReadIops:N0}/{record.RandomWriteIops:N0} IOPS",
        };
        if (record.VerdictReasons.Length > 0)
        {
            lines.Add(string.Empty);
            lines.AddRange(record.VerdictReasons.Split('\n'));
        }
        var previous = _history.Database.GetRuns(historyKey: record.DeviceHistoryKey)
            .Where(r => r.Id != record.Id && r.StartedUtc < record.StartedUtc)
            .OrderByDescending(r => r.StartedUtc)
            .FirstOrDefault();
        if (previous is not null)
        {
            lines.Add(string.Empty);
            lines.Add(ReportGenerator.CompareRecords(previous, record));
        }
        return string.Join('\n', lines);
    }

    /// <summary>Сравнение двух проверок одного накопителя из списка.</summary>
    public string CompareSelected()
    {
        var key = SelectedRecord?.DeviceHistoryKey;
        if (key is null) return string.Empty;
        var runs = _history.Database.GetRuns(historyKey: key).OrderBy(r => r.StartedUtc).ToList();
        if (runs.Count < 2) return string.Empty;
        var lines = new List<string> { $"Накопитель: {runs[0].DisplayTitle}" };
        for (int i = 1; i < runs.Count; i++)
        {
            lines.Add($"— Проверка {i}:");
            lines.Add(ReportGenerator.CompareRecords(runs[i - 1], runs[i]));
        }
        return string.Join('\n', lines);
    }

    /// <summary>Диалог сохранения: возвращает путь или null.</summary>
    private static string? PickFile(string title, string filter, string defaultName)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = filter,
            FileName = defaultName,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private static string Stamp() => DateTime.Now.ToString("yyyyMMdd-HHmm");

    public void ExportSelectedHtml()
    {
        if (SelectedRecord is not { } record) return;
        string? path = PickFile("HTML", "HTML (*.html)|*.html", $"FlashCheck-{record.Id}-{Stamp()}.html");
        if (path is null) return;
        var result = _history.Database.GetFullResult(record.Id);
        var errors = _history.Database.GetErrors(record.Id);
        if (result is null)
        {
            ReportGenerator.SaveHtml(_history.Database.GetRuns().Where(r => r.Id == record.Id).ToList(), path, "FlashCheck");
        }
        else
        {
            ReportGenerator.SaveHtml(result, path);
        }
        OpenFile(path);
    }

    public void ExportSelectedCsv()
    {
        if (SelectedRecord is not { } record) return;
        string? path = PickFile("CSV", "CSV (*.csv)|*.csv", $"FlashCheck-{record.Id}-{Stamp()}.csv");
        if (path is null) return;
        ReportGenerator.SaveCsv([record], path);
        OpenFile(path);
    }

    public void ExportSelectedJson()
    {
        if (SelectedRecord is not { } record) return;
        string? path = PickFile("JSON", "JSON (*.json)|*.json", $"FlashCheck-{record.Id}-{Stamp()}.json");
        if (path is null) return;
        var full = _history.Database.GetFullResult(record.Id);
        if (full is not null) ReportGenerator.SaveJson(full, path);
        else ReportGenerator.SaveJson([record], path);
        OpenFile(path);
    }

    public void ExportAllHtml()
    {
        string? path = PickFile("HTML", "HTML (*.html)|*.html", $"FlashCheck-history-{Stamp()}.html");
        if (path is null) return;
        ReportGenerator.SaveHtml(_history.Database.GetRuns(10_000), path, Loc.T("history.title"), _history.Database.GetStatistics());
        OpenFile(path);
    }

    public void ExportAllCsv()
    {
        string? path = PickFile("CSV", "CSV (*.csv)|*.csv", $"FlashCheck-history-{Stamp()}.csv");
        if (path is null) return;
        ReportGenerator.SaveCsv(_history.Database.GetRuns(10_000), path);
        OpenFile(path);
    }

    public void ExportAllJson()
    {
        string? path = PickFile("JSON", "JSON (*.json)|*.json", $"FlashCheck-history-{Stamp()}.json");
        if (path is null) return;
        ReportGenerator.SaveJson(_history.Database.GetRuns(10_000), path);
        OpenFile(path);
    }

    /// <summary>Полное удаление истории с подтверждением.</summary>
    public void ClearAll()
    {
        if (MessageBox.Show(Loc.T("history.clear") + "?", Loc.T("history.title"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _history.Database.ClearAll();
        Reload();
    }

    private static void OpenFile(string path)
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
            });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
        {
            MessageBox.Show(path, Loc.T("msg.saved"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
