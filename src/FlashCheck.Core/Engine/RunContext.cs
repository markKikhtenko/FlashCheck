using System.Diagnostics;
using FlashCheck.Core.Models;

namespace FlashCheck.Core.Engine;

/// <summary>Запрос на проведение диагностики.</summary>
public sealed record DiagnosticRequest(DeviceInfo Device, DiagnosticMode Mode, DiagnosticOptions Options, IDeviceAccess Access);

/// <summary>Непрерывная область накопителя с одним состоянием (для визуальной карты).</summary>
public readonly record struct MapSegment(long OffsetBytes, long LengthBytes, RegionState State);

/// <summary>Неизменяемый снимок хода выполнения для интерфейса.</summary>
public sealed record RunSnapshot
{
    public required StageKind Stage { get; init; }
    public required string StageTitle { get; init; }
    public required double StagePercent { get; init; }
    public required double OverallPercent { get; init; }
    public required long ProcessedBytes { get; init; }
    public required long TotalBytes { get; init; }
    public required TimeSpan Elapsed { get; init; }
    public required TimeSpan? Remaining { get; init; }
    public required double WriteMbps { get; init; }
    public required double ReadMbps { get; init; }
    public required long ErrorCount { get; init; }
    public required int LogCount { get; init; }
    public required int SampleCount { get; init; }
    public required int ErrorListCount { get; init; }
    public required IReadOnlyList<MapSegment> Map { get; init; }
    public required IReadOnlyList<SpeedSample> SpeedSamples { get; init; }
    public required IReadOnlyList<LogEntry> Log { get; init; }
}

/// <summary>
/// Состояние сеанса диагностики. Стратегии пишут сюда ход выполнения из рабочего потока,
/// интерфейс периодически читает Snapshot(). Потокобезопасен: копирование снимка не блокирует I/O надолго.
/// </summary>
public sealed class RunContext : IDisposable
{
    private const double BaseSampleInterval = 0.5;
    private const int MapCellTarget = 8192;
    private const int MaxLogEntries = 4000;

    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly SessionResult _result;
    private readonly DiagnosticOptions _options;
    private readonly ProgressPlan _plan;
    private readonly byte[] _map;
    private readonly long _cellSize;
    private readonly long _mapCapacity;

    private StageKind _stage = StageKind.Idle;
    private string _stageTitle = string.Empty;
    private double _stageFraction;
    private long _processed, _total;
    private double _stageStartedAt;
    private bool _finished;

    private long _phaseWriteBytes, _phaseReadBytes;
    private double _phaseStartedAt;
    private long _windowWriteBytes, _windowReadBytes;
    private double _windowStartedAt;
    private double _currentWriteMbps, _currentReadMbps;
    private double _lastByteAt = -1000;
    private long _totalWriteBytes, _totalReadBytes;

    private long _errorCount;

    public RunContext(DiagnosticRequest request)
    {
        Request = request;
        _options = request.Options;
        _plan = ProgressPlan.Create(request.Mode, _options);
        _result = new SessionResult
        {
            Mode = request.Mode,
            Device = request.Device,
            Options = request.Options,
            StartedUtc = DateTime.UtcNow,
        };
        _mapCapacity = Math.Max(1, request.Device.ReportedCapacityBytes);
        _cellSize = Math.Max(1, (_mapCapacity + MapCellTarget - 1) / MapCellTarget);
        _map = new byte[(int)Math.Min(MapCellTarget, (_mapCapacity + _cellSize - 1) / _cellSize)];
    }

    public DiagnosticRequest Request { get; }

    public SessionResult Result => _result;

    public DiagnosticOptions Options => _options;

    /// <summary>Ёмкость, в масштабе которой отрисовывается карта.</summary>
    public long MapCapacityBytes => _mapCapacity;

    public long MapCellBytes => _cellSize;

    public double ElapsedSeconds => _clock.Elapsed.TotalSeconds;

    // ---------- этапы ----------

    public void Stage(StageKind stage, string title)
    {
        lock (_gate)
        {
            double now = _clock.Elapsed.TotalSeconds;
            // Повторный вход в тот же этап (подфазы теста производительности) не сбрасывает
            // накопленную долю этапа и точку отсчёта времени.
            bool sameStage = stage == _stage && stage != StageKind.Idle;
            _stage = stage;
            _stageTitle = title;
            if (!sameStage)
            {
                _stageFraction = 0;
                _processed = 0;
                _total = 0;
                _stageStartedAt = now;
            }
            _phaseStartedAt = now;
            _phaseWriteBytes = 0;
            _phaseReadBytes = 0;
            _plan.Enter(stage);
            AppendLog(LogLevel.Info, "→ " + title);
        }
    }

    /// <summary>fraction — доля этапа 0..1; processed/total — байты этапа для надписи.</summary>
    public void StageProgress(double fraction, long processed, long total)
    {
        lock (_gate)
        {
            _stageFraction = Math.Clamp(fraction, 0, 1);
            _processed = processed;
            _total = total;
        }
    }

    /// <summary>Начинает новую фазу замера скорости (средние считаются заново).</summary>
    public void BeginPhase()
    {
        lock (_gate)
        {
            _phaseStartedAt = _clock.Elapsed.TotalSeconds;
            _phaseWriteBytes = 0;
            _phaseReadBytes = 0;
        }
    }

    public void AddWrite(long bytes)
    {
        lock (_gate)
        {
            _phaseWriteBytes += bytes;
            _totalWriteBytes += bytes;
            _windowWriteBytes += bytes;
            _lastByteAt = _clock.Elapsed.TotalSeconds;
            PumpSpeed();
        }
    }

    public void AddRead(long bytes)
    {
        lock (_gate)
        {
            _phaseReadBytes += bytes;
            _totalReadBytes += bytes;
            _windowReadBytes += bytes;
            _lastByteAt = _clock.Elapsed.TotalSeconds;
            PumpSpeed();
        }
    }

    /// <summary>Средняя скорость записи текущей фазы, МБ/с.</summary>
    public double PhaseWriteMbps
    {
        get
        {
            lock (_gate)
            {
                double seconds = _clock.Elapsed.TotalSeconds - _phaseStartedAt;
                return seconds > 0.0005 ? _phaseWriteBytes / seconds / 1_000_000.0 : 0;
            }
        }
    }

    public double PhaseReadMbps
    {
        get
        {
            lock (_gate)
            {
                double seconds = _clock.Elapsed.TotalSeconds - _phaseStartedAt;
                return seconds > 0.0005 ? _phaseReadBytes / seconds / 1_000_000.0 : 0;
            }
        }
    }

    /// <summary>Интервал между точками графика растёт так, чтобы их число не превышало ~20 000 за весь сеанс.</summary>
    private double SampleInterval
    {
        get
        {
            double elapsed = _clock.Elapsed.TotalSeconds;
            return Math.Max(BaseSampleInterval, elapsed / 20_000.0);
        }
    }

    private void PumpSpeed()
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = now - _windowStartedAt;
        if (dt < SampleInterval) return;
        _currentWriteMbps = _windowWriteBytes / dt / 1_000_000.0;
        _currentReadMbps = _windowReadBytes / dt / 1_000_000.0;
        _result.SpeedSamples.Add(new SpeedSample(now, Math.Round(_currentWriteMbps, 2), Math.Round(_currentReadMbps, 2)));
        _windowStartedAt = now;
        _windowWriteBytes = 0;
        _windowReadBytes = 0;
    }

    // ---------- ошибки, журнал, карта ----------

    public void Error(ErrorRegion region)
    {
        lock (_gate)
        {
            _errorCount++;
            _result.ErrorCount = _errorCount;
            if (_result.Errors.Count < _options.MaxErrorRegions)
                _result.Errors.Add(region);
        }
    }

    public long ErrorCount
    {
        get { lock (_gate) return _errorCount; }
    }

    public void Log(LogLevel level, string message)
    {
        lock (_gate) AppendLog(level, message);
    }

    private void AppendLog(LogLevel level, string message)
    {
        if (_result.Log.Count >= MaxLogEntries)
        {
            if (_result.Log.Count == MaxLogEntries)
                _result.Log.Add(new LogEntry(DateTime.UtcNow, LogLevel.Warning, "журнал сокращён: записей слишком много"));
            else
                return;
        }
        _result.Log.Add(new LogEntry(DateTime.UtcNow, level, message));
    }

    /// <summary>Отмечает на карте диапазон байт (в масштабе всей ёмкости накопителя).</summary>
    public void Map(long offsetBytes, long lengthBytes, RegionState state)
    {
        if (lengthBytes <= 0) lengthBytes = _cellSize;
        lock (_gate)
        {
            long first = Math.Clamp(offsetBytes / _cellSize, 0, _map.LongLength - 1);
            long last = Math.Clamp((offsetBytes + lengthBytes - 1) / _cellSize, first, _map.LongLength - 1);
            byte value = (byte)state;
            for (long i = first; i <= last; i++) _map[(int)i] = value;
        }
    }

    /// <summary>Помечает весь масштаб карты заданным состоянием (например, «записано» перед проверкой).</summary>
    public void MapAll(RegionState state)
    {
        lock (_gate) Array.Fill(_map, (byte)state);
    }

    public void MarkFinished(string title)
    {
        lock (_gate)
        {
            _finished = true;
            _stage = StageKind.Finished;
            _stageTitle = title;
            _stageFraction = 1;
        }
    }

    // ---------- снимок ----------

    public RunSnapshot Snapshot()
    {
        lock (_gate)
        {
            double now = _clock.Elapsed.TotalSeconds;
            double overall = _finished ? 1.0 : _plan.Overall(_stageFraction);
            TimeSpan? remaining = _finished ? TimeSpan.Zero : EstimateRemaining(now, overall);
            // Если данные не передаются дольше двух интервалов, скорость считается нулевой.
            bool idle = now - _lastByteAt > Math.Max(1.5, 2.5 * SampleInterval);

            var segments = new List<MapSegment>(64);
            if (_map.Length > 0)
            {
                byte current = _map[0];
                int start = 0;
                for (int i = 1; i <= _map.Length; i++)
                {
                    if (i == _map.Length || _map[i] != current)
                    {
                        segments.Add(new MapSegment(start * _cellSize, (i - start) * _cellSize, (RegionState)current));
                        if (i < _map.Length)
                        {
                            current = _map[i];
                            start = i;
                        }
                    }
                }
            }

            return new RunSnapshot
            {
                Stage = _stage,
                StageTitle = _stageTitle,
                StagePercent = _stageFraction * 100.0,
                OverallPercent = overall * 100.0,
                ProcessedBytes = _processed,
                TotalBytes = _total,
                Elapsed = _clock.Elapsed,
                Remaining = remaining,
                WriteMbps = idle ? 0 : _currentWriteMbps,
                ReadMbps = idle ? 0 : _currentReadMbps,
                ErrorCount = _errorCount,
                LogCount = _result.Log.Count,
                SampleCount = _result.SpeedSamples.Count,
                ErrorListCount = _result.Errors.Count,
                Map = segments,
                SpeedSamples = [.. _result.SpeedSamples],
                Log = [.. _result.Log],
            };
        }
    }

    /// <summary>
    /// Оценка оставшегося времени: остаток текущего этапа по наблюдаемой скорости плюс
    /// последующие этапы пропорционально их весу.
    /// </summary>
    private TimeSpan? EstimateRemaining(double now, double overall)
    {
        if (_finished || _stageFraction < 0.005 || _stageFraction >= 1.0) return null;
        double stageElapsed = Math.Max(0.001, now - _stageStartedAt);
        double stageTotalEstimate = stageElapsed / _stageFraction;
        double currentWeight = _plan.CurrentWeight;
        double remaining = stageTotalEstimate * (1.0 - _stageFraction);
        if (currentWeight > 0 && _plan.TotalWeight > 0)
            remaining += stageTotalEstimate * _plan.LaterWeight / currentWeight;
        if (overall >= 0.999) return TimeSpan.Zero;
        return TimeSpan.FromSeconds(Math.Min(remaining, 30.0 * 86400));
    }
    /// <summary>Снимки и результаты — обычные управляемые объекты; явного освобождения не требуется.</summary>
    public void Dispose()
    {
    }
}
