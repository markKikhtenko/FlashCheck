using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using FlashCheck.Core;
using FlashCheck.Core.Engine;
using FlashCheck.Core.Models;
using FlashCheck.App.Localization;
using FlashCheck.App.ViewModels;

namespace FlashCheck.App.ViewModels;

/// <summary>
/// Состояние текущего или завершённого сеанса диагностики: этап, прогресс, скорости,
/// точки графика, карта и журнал. Обновляется из снимков RunContext.
/// </summary>
public sealed class SessionViewModel : ViewModelBase
{
    private const int MaxChartPoints = 3000;
    private readonly List<SpeedSample> _samples = [];
    private int _sourceSampleCount;

    private string _stageTitle = string.Empty;
    private double _stagePercent;
    private double _overallPercent;
    private string _elapsed = "00:00";
    private string _eta = "—";
    private string _writeSpeed = "—";
    private string _readSpeed = "—";
    private long _errorCount;
    private bool _running;
    private VerdictStatus _verdict = VerdictStatus.Inconclusive;
    private string _verdictTitle = Loc.T("verdict.none");
    private string _verdictSummary = string.Empty;
    private string _verdictBadge = VerdictNames.Short(VerdictStatus.Inconclusive);
    private Color _verdictColor = UiColors.Verdict(VerdictStatus.Inconclusive);
    private List<string> _verdictReasons = [];

    public ObservableCollection<LogEntry> Log { get; } = [];
    public ObservableCollection<MapSegment> Map { get; } = [];
    public List<SpeedSample> Samples => _samples;

    /// <summary>Версия списка точек для перерисовки графика.</summary>
    private int _samplesVersion;
    public int SamplesVersion => _samplesVersion;

    public string StageTitle { get => _stageTitle; private set => Set(ref _stageTitle, value); }
    public double StagePercent { get => _stagePercent; private set => Set(ref _stagePercent, value); }
    public double OverallPercent { get => _overallPercent; private set => Set(ref _overallPercent, value); }
    public string Elapsed { get => _elapsed; private set => Set(ref _elapsed, value); }
    public string Eta { get => _eta; private set => Set(ref _eta, value); }
    public string WriteSpeed { get => _writeSpeed; private set => Set(ref _writeSpeed, value); }
    public string ReadSpeed { get => _readSpeed; private set => Set(ref _readSpeed, value); }
    public long ErrorCount { get => _errorCount; private set => Set(ref _errorCount, value); }
    public bool Running { get => _running; private set => Set(ref _running, value); }
    public string VerdictTitle { get => _verdictTitle; private set => Set(ref _verdictTitle, value); }
    public string VerdictSummary { get => _verdictSummary; private set => Set(ref _verdictSummary, value); }
    public string VerdictBadge { get => _verdictBadge; private set => Set(ref _verdictBadge, value); }
    public Color VerdictColor { get => _verdictColor; private set => Set(ref _verdictColor, value); }
    public List<string> VerdictReasons { get => _verdictReasons; private set => Set(ref _verdictReasons, value); }

    public void Begin()
    {
        _samples.Clear();
        _sourceSampleCount = 0;
        _samplesVersion++;
        Log.Clear();
        Map.Clear();
        MapVersion++;
        Running = true;
        ErrorCount = 0;
        OverallPercent = 0;
        StagePercent = 0;
        Eta = "—";
        VerdictTitle = Loc.T("verdict.none");
        VerdictSummary = string.Empty;
        VerdictBadge = string.Empty;
        VerdictReasons = [];
        OnPropertyChanged(nameof(SamplesVersion));
        OnPropertyChanged(nameof(MapVersion));
    }

    /// <summary>Обновление из снимка хода выполнения.</summary>
    public void Update(RunSnapshot snapshot)
    {
        StageTitle = snapshot.StageTitle;
        StagePercent = snapshot.StagePercent;
        OverallPercent = snapshot.OverallPercent;
        Elapsed = Formatting.Duration(snapshot.Elapsed);
        Eta = snapshot.Remaining is { } remaining ? Formatting.Duration(remaining) : "…";
        WriteSpeed = Formatting.Mbps(snapshot.WriteMbps);
        ReadSpeed = Formatting.Mbps(snapshot.ReadMbps);
        ErrorCount = snapshot.ErrorCount;

        RefreshSamples(snapshot.SpeedSamples);

        if (snapshot.Log.Count != Log.Count)
        {
            Log.Clear();
            foreach (var entry in snapshot.Log) Log.Add(entry);
        }

        var cells = new List<MapSegment>(snapshot.Map.Count);
        foreach (var segment in snapshot.Map)
            cells.Add(segment);
        Map.Clear();
        foreach (var cell in cells) Map.Add(cell);
        MapVersion++;
        OnPropertyChanged(nameof(MapVersion));
    }

    public int MapVersion { get; private set; }

    /// <summary>Точки графика из RunContext (вызывается Runner'ом с доступом к контексту).</summary>
    public void RefreshSamples(IReadOnlyList<SpeedSample> samples)
    {
        if (samples.Count == _sourceSampleCount) return;
        _sourceSampleCount = samples.Count;
        _samples.Clear();
        if (samples.Count <= MaxChartPoints)
        {
            _samples.AddRange(samples);
        }
        else
        {
            for (int i = 0; i < MaxChartPoints; i++)
            {
                int sourceIndex = (int)((long)i * (samples.Count - 1) / (MaxChartPoints - 1));
                _samples.Add(samples[sourceIndex]);
            }
        }
        _samplesVersion++;
        OnPropertyChanged(nameof(SamplesVersion));
    }

    /// <summary>Завершение сеанса: фиксирует вердикт и журнал.</summary>
    public void Finish(SessionResult result)
    {
        Running = false;
        _sourceSampleCount = -1;
        RefreshSamples(result.SpeedSamples);

        Log.Clear();
        foreach (var entry in result.Log) Log.Add(entry);

        Map.Clear();
        foreach (var segment in VerdictSegments(result))
            Map.Add(segment);
        MapVersion++;
        OnPropertyChanged(nameof(MapVersion));

        _verdict = result.Verdict;
        VerdictBadge = VerdictNames.Short(result.Verdict);
        VerdictTitle = VerdictNames.Title(result.Verdict);
        VerdictSummary = result.VerdictSummary;
        VerdictColor = UiColors.Verdict(result.Verdict);
        VerdictReasons = result.VerdictReasons.ToList();
        OverallPercent = 100;
        Eta = "—";
        WriteSpeed = Formatting.Mbps(result.Performance.SeqWriteMbps);
        ReadSpeed = Formatting.Mbps(result.Performance.SeqReadMbps);
        ErrorCount = result.ErrorCount;
        Elapsed = Formatting.Duration(result.Duration);
        StageTitle = Loc.T("msg.session.done");
        StagePercent = 100;
    }

    /// <summary>Итоговая карта из отчёта о ёмкости.</summary>
    private static IEnumerable<MapSegment> VerdictSegments(SessionResult result)
    {
        var capacity = result.Capacity;
        long reported = Math.Max(1, capacity.ReportedBytes);
        yield return new MapSegment(0, capacity.OkBytes, RegionState.Ok);
        yield return new MapSegment(capacity.OkBytes, capacity.CorruptedBytes, RegionState.Corrupted);
        yield return new MapSegment(capacity.OkBytes + capacity.CorruptedBytes, capacity.OverwrittenBytes, RegionState.Overwritten);
        yield return new MapSegment(capacity.OkBytes + capacity.CorruptedBytes + capacity.OverwrittenBytes, capacity.ReadErrorBytes, RegionState.ReadError);
        yield return new MapSegment(capacity.OkBytes + capacity.CorruptedBytes + capacity.OverwrittenBytes + capacity.ReadErrorBytes,
            Math.Max(0, reported - capacity.VerifiedBytes), RegionState.Unchecked);
    }
}
