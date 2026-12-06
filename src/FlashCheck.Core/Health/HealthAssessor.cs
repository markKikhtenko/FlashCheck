using FlashCheck.Core.Models;

namespace FlashCheck.Core.Health;

/// <summary>
/// Автоматическая оценка состояния накопителя по результатам диагностики.
/// Низкая или нестабильная скорость сама по себе не считается физическим износом
/// и никогда не даёт FAIL; фиктивный процент остаточного ресурса NAND не рассчитывается.
/// </summary>
public static class HealthAssessor
{
    public static void Apply(SessionResult result, DiagnosticOptions options)
    {
        var reasons = new List<string>();

        void Set(VerdictStatus verdict, string summary)
        {
            result.Verdict = verdict;
            result.VerdictSummary = summary;
            result.VerdictReasons = reasons;
        }

        string coverage = $"{Formatting.Bytes(result.VerifiedBytes)} ({result.CoveragePercent:0.#} % ёмкости)";

        switch (result.Termination)
        {
            case Termination.NeedsElevation:
                Set(VerdictStatus.Inconclusive, "Проверка не выполнена: требуются права администратора.");
                return;
            case Termination.Blocked:
                reasons.Add(result.AbortReason ?? "операция заблокирована правилами безопасности");
                Set(VerdictStatus.Inconclusive, "Проверка заблокирована правилами безопасности.");
                return;
            case Termination.Cancelled:
                reasons.Add("проверка остановлена пользователем");
                if (result.VerifiedBytes > 0) reasons.Add($"до остановки проверено {coverage}");
                Set(VerdictStatus.Inconclusive, "Недостаточно данных: проверка прервана.");
                return;
            case Termination.DeviceRemoved:
                reasons.Add("устройство было отключено во время проверки");
                if (result.VerifiedBytes > 0) reasons.Add($"до отключения проверено {coverage}");
                Set(VerdictStatus.Inconclusive, "Недостаточно данных: устройство отключено во время проверки.");
                return;
            case Termination.Error:
                reasons.Add(result.AbortReason ?? "внутренняя ошибка приложения");
                Set(VerdictStatus.Inconclusive, "Недостаточно данных: проверка прервана из-за ошибки.");
                return;
        }

        var errors = result.Errors;

        // 1. Защита от записи: записывающая часть не выполнена — вывод сделать нельзя.
        if (errors.Any(e => e.Kind == ErrorKind.WriteProtect))
        {
            reasons.Add("устройство защищено от записи (переключатель Lock либо атрибут «только чтение»): тесты записи не выполнены");
            reasons.Add(errors.Any(e => e.Kind is ErrorKind.ReadError or ErrorKind.DataCorrupted or ErrorKind.FileSystem)
                ? "кроме того, при чтении обнаружены ошибки"
                : "ошибок чтения в проверенных областях не обнаружено");
            Set(VerdictStatus.Inconclusive, "Недостаточно данных: устройство защищено от записи.");
            return;
        }

        // 2. Поддельная ёмкость: данные старших адресов перезаписывают младшие.
        var capacity = result.Capacity;
        if (capacity.WrapDetected)
        {
            reasons.Add(capacity.WrapConfirmed
                ? $"контрольный проход подтвердил: после записи {Formatting.Bytes(capacity.WrapStepBytes ?? 0)} уцелели только {Formatting.Bytes(capacity.ConfirmedCapacityBytes)}"
                : $"обнаружена циклическая перезапись адресов: в {Formatting.Bytes(capacity.OverwrittenBytes)} прочитано содержимое других блоков");
            reasons.Add($"фактическая ёмкость — около {Formatting.Bytes(capacity.ConfirmedCapacityBytes)} при заявленных {Formatting.Bytes(capacity.ReportedBytes)}");
            reasons.Add("запись сверх фактической ёмкости приводит к перезаписи и потере данных");
            if (capacity.WrapConfirmed && capacity.FullCoverage) reasons.Add("проверено всё заявленное адресное пространство");
            Set(VerdictStatus.Fake, "Подозрение на поддельную ёмкость.");
            return;
        }

        // 3. Ошибки ввода-вывода, целостности или файловой системы.
        bool hasDefects = errors.Any(e => e.Kind is ErrorKind.ReadError or ErrorKind.WriteError or ErrorKind.DataCorrupted
            or ErrorKind.Overwritten or ErrorKind.Timeout or ErrorKind.FileSystem);
        if (hasDefects)
        {
            var parts = new List<string>();
            AddCount(parts, errors, ErrorKind.ReadError, "областей с ошибками чтения");
            AddCount(parts, errors, ErrorKind.WriteError, "областей с ошибками записи");
            AddCount(parts, errors, ErrorKind.DataCorrupted, "областей с повреждёнными данными");
            AddCount(parts, errors, ErrorKind.Overwritten, "областей с перезаписанными данными");
            AddCount(parts, errors, ErrorKind.Timeout, "сбоев по тайм-ауту");
            AddCount(parts, errors, ErrorKind.FileSystem, "ошибок файловой системы");
            reasons.Add("обнаружено: " + string.Join(", ", parts));
            if (capacity.FirstErrorOffsetBytes is { } first) reasons.Add($"первая проблема — на смещении {first:N0} байт");
            reasons.Add($"проверено {coverage}");
            if (capacity.WriteFailureBoundaryBytes is { } boundary)
                reasons.Add($"запись не удаётся начиная с {Formatting.Bytes(boundary)}: возможно, фактическая ёмкость меньше заявленной");
            Set(VerdictStatus.Fail, "Неисправен: обнаружены ошибки чтения, записи или целостности данных.");
            return;
        }

        // 4. Слишком маленький охват или невозможность выполнить проверку записи.
        if (result.Mode == DiagnosticMode.Quick && errors.Any(e => e.Kind == ErrorKind.DiskFull) && result.Performance.SeqWriteMbps <= 0)
        {
            reasons.Add("на томе нет свободного места: тестовая запись и проверка сохранения данных не выполнены");
            reasons.Add("прочие доступные проверки (чтение, файловая система) ошибок не выявили");
            Set(VerdictStatus.Inconclusive, "Недостаточно данных: проверка записи не выполнялась.");
            return;
        }
        if (result.Mode == DiagnosticMode.SafeFull && result.CoveragePercent < options.MinCoverageForVerdict * 100.0)
        {
            reasons.Add($"свободного места было недостаточно: проверено лишь {coverage}");
            reasons.Add("для полноценной проверки освободите место или выполните полную проверку с уничтожением данных");
            Set(VerdictStatus.Inconclusive, "Недостаточно данных: проверена слишком малая часть ёмкости.");
            return;
        }
        if (result.Mode == DiagnosticMode.Benchmark && !result.Performance.HasAnyMeasurement)
        {
            reasons.Add("замеры не выполнены");
            Set(VerdictStatus.Inconclusive, "Недостаточно данных: замеры производительности не выполнены.");
            return;
        }

        // 5. Некритичные отклонения.
        var perf = result.Performance;
        var warnings = new List<string>();
        if (perf.WriteSpeedDrops > 0)
        {
            warnings.Add(result.Mode == DiagnosticMode.Benchmark
                ? $"нестабильная скорость записи: {perf.WriteSpeedDrops} существенных падений при длительной записи — с {Formatting.Mbps(perf.MaxWriteMbps)} до {Formatting.Mbps(perf.MinWriteMbps)}, устойчивая скорость {Formatting.Mbps(perf.SustainedWriteMbps)}"
                : $"нестабильная скорость записи: {perf.WriteSpeedDrops} существенных падений (от {Formatting.Mbps(perf.MaxWriteMbps)} до {Formatting.Mbps(perf.MinWriteMbps)})");
        }
        if (options.LowWriteSpeedMbps is { } threshold && perf.SeqWriteMbps > 0 && perf.SeqWriteMbps < threshold)
            warnings.Add($"скорость последовательной записи {Formatting.Mbps(perf.SeqWriteMbps)} ниже порога {Formatting.Mbps(threshold)}");
        if (result.FileSystem is { ScanTimedOut: true })
            warnings.Add("обход файловой системы остановлен по времени: проверена только часть каталогов");

        if (warnings.Count > 0)
        {
            reasons.AddRange(warnings);
            reasons.Add("низкая или нестабильная скорость — характеристика производительности устройства, а не признак неисправности");
            Set(VerdictStatus.Warning, "Ограниченно пригоден: есть некритичные отклонения.");
            return;
        }

        // 6. Ошибок нет.
        switch (result.Mode)
        {
            case DiagnosticMode.Quick:
                reasons.Add($"ошибок чтения и записи не обнаружено; проверено {coverage}");
                reasons.Add("быстрая диагностика охватывает часть ёмкости и не позволяет судить о подлинности всей ёмкости — для этого нужна полная проверка");
                Set(VerdictStatus.Pass, "Исправен в пределах проверенной области.");
                break;
            case DiagnosticMode.SafeFull:
                reasons.Add($"всё свободное место заполнено тестовыми данными и прочитано без ошибок: {coverage}");
                if (!capacity.FullCoverage)
                    reasons.Add("области, занятые существующими файлами, не проверялись: целостность всей ёмкости не подтверждена");
                Set(VerdictStatus.Pass, "Исправен: проверенная область читается и записывается без ошибок.");
                break;
            case DiagnosticMode.DestructiveFull:
                reasons.Add(capacity.FullCoverage
                    ? $"всё адресное пространство ({Formatting.Bytes(capacity.ReportedBytes)}) записано уникальными данными и прочитано без ошибок"
                    : $"проверено {coverage} без ошибок");
                reasons.Add($"подтверждённая ёмкость: {Formatting.Bytes(capacity.ConfirmedCapacityBytes)}");
                Set(VerdictStatus.Pass, "Исправен: данные записываются и читаются без ошибок.");
                break;
            case DiagnosticMode.Benchmark:
                reasons.Add("ошибок ввода-вывода не зафиксировано, скорость записи стабильна");
                if (!perf.CacheBypassed) reasons.Add("чтение выполнялось через кэш операционной системы: скорость чтения может быть завышена");
                Set(VerdictStatus.Pass, "Исправен: ошибок ввода-вывода не зафиксировано.");
                break;
            default:
                Set(VerdictStatus.Inconclusive, "Недостаточно данных.");
                break;
        }
    }

    private static void AddCount(List<string> parts, List<ErrorRegion> errors, ErrorKind kind, string label)
    {
        long count = errors.Count(e => e.Kind == kind);
        if (count > 0) parts.Add($"{count:N0} {label}");
    }
}

/// <summary>Анализ стабильности скорости записи по временно́му ряду.</summary>
public static class StabilityAnalyzer
{
    public readonly record struct Result(double BaselineMbps, double MinMbps, double MaxMbps, int Drops);

    /// <summary>
    /// Базовая скорость — максимум скользящего среднего по трём точкам (устойчивый пик).
    /// Падение — две подряд точки ниже dropRatio от базовой. Возвращает число таких провалов.
    /// </summary>
    public static Result Analyze(IReadOnlyList<double> speeds, double dropRatio)
    {
        if (speeds is null || speeds.Count == 0) return new Result(0, 0, 0, 0);

        double baseline = 0;
        for (int i = 0; i < speeds.Count; i++)
        {
            double sum = 0;
            int n = 0;
            for (int j = i; j < Math.Min(speeds.Count, i + 3); j++)
            {
                sum += speeds[j];
                n++;
            }
            baseline = Math.Max(baseline, sum / n);
        }

        int drops = 0, consecutive = 0;
        foreach (var speed in speeds)
        {
            if (baseline > 0 && speed < baseline * dropRatio)
            {
                consecutive++;
                if (consecutive == 2) drops++;
            }
            else
            {
                consecutive = 0;
            }
        }
        return new Result(baseline, speeds.Min(), speeds.Max(), drops);
    }
}
