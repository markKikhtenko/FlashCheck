using System.Text.Json.Serialization;

namespace FlashCheck.Core.Models;

/// <summary>Доступ к устройству для диагностического движка (Windows-слой или эмулятор).</summary>
public interface IDeviceAccess : IDisposable
{
    DeviceInfo Info { get; }

    /// <summary>Сырой блочный доступ; null — недоступен (нет прав, нет тома).</summary>
    Devices.IRawDevice? TryOpenRaw(bool forWrite);

    /// <summary>Файловый том для безопасных режимов; null — нет смонтированной файловой системы.</summary>
    Devices.ITestFileVolume? TryOpenVolume();

    /// <summary>Повторная проверка идентичности непосредственно перед работой с устройством.</summary>
    bool VerifyIdentityUnchanged(DeviceInfo snapshot);

    /// <summary>Удаляет оставшиеся собственные тестовые файлы (по шаблону имени) или ничего не делает.</summary>
    void CleanupTestFiles();
}

/// <summary>Параметры диагностики. Значения по умолчанию рассчитаны на типичные SD-карты и USB-флешки.</summary>
public sealed record DiagnosticOptions
{
    public int BlockSizeBytes { get; init; } = 1024 * 1024;

    /// <summary>Объём тестовой записи в быстрой диагностике.</summary>
    public long QuickTestBytes { get; init; } = 128L * 1024 * 1024;

    /// <summary>Число выборочных контрольных чтений в быстрой диагностике.</summary>
    public int QuickSpotReads { get; init; } = 64;

    /// <summary>Свободное место, которое остаётся нетронутым в файловых режимах.</summary>
    public long MinFreeBytes { get; init; } = 16L * 1024 * 1024;

    /// <summary>Максимальный размер одного тестового файла (FAT32 не допускает файлы больше 4 ГиБ).</summary>
    public long MaxTestFileBytes { get; init; } = 1024L * 1024 * 1024;

    /// <summary>Площадь тестового файла в тесте производительности.</summary>
    public long BenchmarkAreaBytes { get; init; } = 4L * 1024 * 1024 * 1024;
    public int SeqWriteSeconds { get; init; } = 10;
    public int StabilitySeconds { get; init; } = 30;
    public int SeqReadSeconds { get; init; } = 10;
    public int RandomSeconds { get; init; } = 8;
    public int RandomBlockBytes { get; init; } = 4096;

    /// <summary>Падение скорости записи ниже этой доли базовой, считающееся существенным.</summary>
    public double StabilityDropRatio { get; init; } = 0.5;

    /// <summary>Порог медленной последовательной записи для предупреждения, МБ/с; null — не проверять.</summary>
    public double? LowWriteSpeedMbps { get; init; }

    /// <summary>Минимальная доля ёмкости, которая должна быть проверена, чтобы вывод был заключением.</summary>
    public double MinCoverageForVerdict { get; init; } = 0.05;

    public int MaxErrorRegions { get; init; } = 4096;

    /// <summary>Бюджет времени на read-only обход файловой системы в быстрой диагностике, секунд.</summary>
    public int FileSystemScanSeconds { get; init; } = 15;

    public int QuickRandomSeconds { get; init; } = 3;
}

/// <summary>Точка замера скорости для графика.</summary>
public readonly record struct SpeedSample(double TimeSeconds, double WriteMbps, double ReadMbps);

/// <summary>Запись журнала сеанса.</summary>
public sealed record LogEntry(DateTime TimeUtc, LogLevel Level, string Message);

/// <summary>Область накопителя с зафиксированной проблемой.</summary>
public sealed record ErrorRegion
{
    public required long OffsetBytes { get; init; }
    public required long LengthBytes { get; init; }
    public required ErrorKind Kind { get; init; }
    public string Message { get; init; } = string.Empty;
    /// <summary>Номер блока, данные которого прочитались вместо ожидаемого (для Overwritten).</summary>
    public long? ReadBackBlockIndex { get; init; }
    public int Win32Error { get; init; }
}

/// <summary>Результат read-only проверки файловой системы.</summary>
public sealed record FileSystemReport
{
    public bool Accessible { get; init; }
    public long EntriesScanned { get; init; }
    public int DirectoriesScanned { get; init; }
    public int FilesFound { get; init; }
    public int SampledFilesRead { get; init; }
    public bool ScanTimedOut { get; init; }
    /// <summary>Загрузочный сектор соответствует файловой системе; null — не проверялся (нет сырого доступа).</summary>
    public bool? BootSectorValid { get; init; }
}

/// <summary>Результат проверки подлинности ёмкости.</summary>
public sealed record CapacityReport
{
    /// <summary>Ёмкость, о которой сообщил контроллер.</summary>
    public long ReportedBytes { get; init; }

    /// <summary>Байт фактически проверено чтением с контролем содержимого.</summary>
    public long VerifiedBytes { get; init; }
    public long OkBytes { get; init; }
    public long CorruptedBytes { get; init; }
    public long OverwrittenBytes { get; init; }
    public long ReadErrorBytes { get; init; }
    public long WriteFailedBytes { get; init; }

    public long? FirstErrorOffsetBytes { get; init; }

    /// <summary>Запись стабильно не удаётся начиная с этого смещения (граница фактической ёмкости).</summary>
    public long? WriteFailureBoundaryBytes { get; init; }

    /// <summary>Обнаружена циклическая перезапись адресного пространства — признак поддельной ёмкости.</summary>
    public bool WrapDetected { get; init; }

    /// <summary>Перезапись подтверждена контрольным проходом.</summary>
    public bool WrapConfirmed { get; init; }

    /// <summary>Шаг циклической перезаписи в байтах (оценка реальной ёмкости).</summary>
    public long? WrapStepBytes { get; init; }

    /// <summary>Ёмкость, подтверждённая записью и чтением.</summary>
    public long ConfirmedCapacityBytes { get; init; }

    /// <summary>Проверено всё заявленное адресное пространство.</summary>
    public bool FullCoverage { get; init; }

    /// <summary>Свободное место закончилось, проверена только часть ёмкости.</summary>
    public bool LimitedByFreeSpace { get; init; }

    public static CapacityReport Empty { get; } = new();
}

/// <summary>Результаты теста производительности.</summary>
public sealed record PerformanceReport
{
    public double SeqWriteMbps { get; init; }
    public double SeqReadMbps { get; init; }
    /// <summary>Скорость записи во второй половине длительного теста (после исчерпания внутреннего кэша).</summary>
    public double SustainedWriteMbps { get; init; }
    public double RandomReadIops { get; init; }
    public double RandomWriteIops { get; init; }
    public double RandomReadMbps { get; init; }
    public double RandomWriteMbps { get; init; }
    public double ReadLatencyAvgMs { get; init; }
    public double ReadLatencyP99Ms { get; init; }
    public double WriteLatencyAvgMs { get; init; }
    public double WriteLatencyP99Ms { get; init; }
    public double MinWriteMbps { get; init; }
    public double MaxWriteMbps { get; init; }
    public int WriteSpeedDrops { get; init; }
    public int IoErrorCount { get; init; }

    /// <summary>Чтение выполнялось в обход кэша операционной системы.</summary>
    public bool CacheBypassed { get; init; }

    public bool HasAnyMeasurement =>
        SeqWriteMbps > 0 || SeqReadMbps > 0 || RandomReadIops > 0 || RandomWriteIops > 0;

    public static PerformanceReport Empty { get; } = new();
}

/// <summary>Полный результат сеанса диагностики.</summary>
public sealed class SessionResult
{
    public Guid SessionId { get; init; } = Guid.NewGuid();
    public required DiagnosticMode Mode { get; init; }
    public required DeviceInfo Device { get; init; }

    [JsonIgnore]
    public DiagnosticOptions Options { get; init; } = new();

    public DateTime StartedUtc { get; init; } = DateTime.UtcNow;
    public DateTime FinishedUtc { get; set; } = DateTime.UtcNow;
    public Termination Termination { get; set; } = Termination.Completed;
    public string? AbortReason { get; set; }
    public bool IdentityReVerified { get; set; }

    public VerdictStatus Verdict { get; set; } = VerdictStatus.Inconclusive;
    public List<string> VerdictReasons { get; set; } = [];
    public string VerdictSummary { get; set; } = string.Empty;

    /// <summary>Доля заявленной ёмкости, проверенная с контролем содержимого, в процентах.</summary>
    public double CoveragePercent { get; set; }
    public long VerifiedBytes { get; set; }
    public CapacityReport Capacity { get; set; } = CapacityReport.Empty;
    public PerformanceReport Performance { get; set; } = PerformanceReport.Empty;
    public FileSystemReport? FileSystem { get; set; }
    public List<ErrorRegion> Errors { get; set; } = [];
    public long ErrorCount { get; set; }
    public List<SpeedSample> SpeedSamples { get; set; } = [];
    public List<LogEntry> Log { get; set; } = [];

    public int? SerialOrdinal { get; set; }
    public Guid? BatchId { get; set; }
    public string? UserLabel { get; set; }
    public string? Comment { get; set; }

    [JsonIgnore]
    public TimeSpan Duration => FinishedUtc - StartedUtc;
}
