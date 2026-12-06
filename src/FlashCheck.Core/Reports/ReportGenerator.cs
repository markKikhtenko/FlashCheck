using System.Globalization;
using System.Text;
using System.Text.Json;
using FlashCheck.Core.Engine;
using FlashCheck.Core.Health;
using FlashCheck.Core.History;
using FlashCheck.Core.Models;

namespace FlashCheck.Core.Reports;

/// <summary>Экспорт результатов диагностики в HTML, CSV и JSON. Работает локально, без сети.</summary>
public static class ReportGenerator
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public static string ExportJson(SessionResult result) => JsonSerializer.Serialize(result, JsonOptions);

    public static string ExportJson(IEnumerable<HistoryRecord> records) => JsonSerializer.Serialize(records, JsonOptions);

    public static void SaveJson(SessionResult result, string path) => File.WriteAllText(path, ExportJson(result), new UTF8Encoding(false));

    public static void SaveJson(IEnumerable<HistoryRecord> records, string path) => File.WriteAllText(path, ExportJson(records), new UTF8Encoding(false));

    // ---------------- CSV ----------------

    public static string ExportCsv(IEnumerable<HistoryRecord> records)
    {
        var sb = new StringBuilder();
        sb.Append("№;Начало (локальное);Окончание;Длительность, с;Режим;Вердикт;Заключение;Устройство;Серийный номер;Заявленная ёмкость (Б);Подтверждённая ёмкость (Б);Проверено (Б);Покрытие, %;Запись, МБ/с;Чтение, МБ/с;4K чтение, IOPS;4K запись, IOPS;Ошибок;Первая ошибка (смещение);Поддельная ёмкость;Завершение;№ в партии;Метка;Комментарий\r\n");
        foreach (var r in records)
        {
            sb.Append(string.Join(";",
                r.Id,
                r.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                r.FinishedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                r.Duration.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture),
                Csv(VerdictNames.Mode(r.Mode)),
                Csv(VerdictNames.Short(r.Verdict)),
                Csv(r.VerdictSummary),
                Csv(r.DeviceName),
                Csv(r.DeviceSerial),
                r.ReportedCapacityBytes,
                r.ConfirmedCapacityBytes,
                r.VerifiedBytes,
                r.CoveragePercent.ToString("F1", CultureInfo.InvariantCulture),
                r.SeqWriteMbps.ToString("F1", CultureInfo.InvariantCulture),
                r.SeqReadMbps.ToString("F1", CultureInfo.InvariantCulture),
                r.RandomReadIops.ToString("F0", CultureInfo.InvariantCulture),
                r.RandomWriteIops.ToString("F0", CultureInfo.InvariantCulture),
                r.ErrorCount,
                r.FirstErrorOffsetBytes?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                r.WrapDetected ? "да" : "нет",
                Csv(r.Termination.ToString()),
                r.SerialOrdinal?.ToString() ?? string.Empty,
                Csv(r.UserLabel ?? string.Empty),
                Csv(r.Comment ?? string.Empty)));
            sb.Append("\r\n");
        }
        return sb.ToString();
    }

    /// <summary>CSV с BOM — Excel корректно открывает кириллицу.</summary>
    public static void SaveCsv(IEnumerable<HistoryRecord> records, string path) =>
        File.WriteAllText(path, ExportCsv(records), new UTF8Encoding(true));

    private static string Csv(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";

    // ---------------- HTML ----------------

    private const string HtmlStyle = """
        body{font-family:'Segoe UI',Arial,sans-serif;margin:0;background:#eef1f6;color:#1c2330}
        .wrap{max-width:1060px;margin:0 auto;padding:24px 16px 48px}
        .card{background:#fff;border-radius:12px;padding:22px 26px;margin:16px 0;box-shadow:0 1px 6px rgba(15,23,42,.08)}
        h1{font-size:24px;margin:0 0 4px}h2{font-size:17px;margin:0 0 12px;color:#31415e;border-bottom:1px solid #e4e9f2;padding-bottom:8px}
        .sub{color:#66708c;font-size:13px;margin-bottom:10px}
        table{border-collapse:collapse;width:100%;font-size:14px}
        th{text-align:left;padding:5px 10px 5px 0;color:#5f6b87;font-weight:600;white-space:nowrap;vertical-align:top}
        td{padding:5px 10px 5px 0;word-break:break-word}
        tr:nth-child(even) td{background:#f8fafd}
        .badge{display:inline-block;padding:6px 16px;border-radius:8px;font-weight:700;font-size:15px}
        .b-Pass{background:#e7f7ec;color:#1a7f37}.b-Warning{background:#fff8e1;color:#9a6700}
        .b-Fail{background:#fdeceb;color:#c0392b}.b-Fake{background:#f5ecfb;color:#7d3c98}.b-Inconclusive{background:#eef0f4;color:#57606f}
        .map{display:flex;height:30px;border-radius:6px;overflow:hidden;border:1px solid #d5dbe7;margin:10px 0 6px}
        .map div{flex-grow:1;flex-basis:0}
        .lg{font-size:12px;color:#5f6b87;margin-bottom:14px}
        .lg span{margin-right:14px;white-space:nowrap}
        .dot{display:inline-block;width:10px;height:10px;border-radius:2px;margin-right:4px;vertical-align:middle}
        .log{background:#101828;color:#d5dbe5;font:12px/1.55 Consolas,'Courier New',monospace;padding:12px 14px;border-radius:8px;max-height:340px;overflow:auto;white-space:pre-wrap}
        .reasons{margin:8px 0 0;padding-left:20px}
        .reasons li{margin:3px 0}
        .note{color:#66708c;font-size:12px;margin-top:18px}
        """;

    private static readonly Dictionary<RegionState, (string Color, string Label)> MapLegend = new()
    {
        [RegionState.Ok] = ("#2fb56b", "проверено без ошибок"),
        [RegionState.Written] = ("#7fb3ff", "записано, не проверено"),
        [RegionState.Corrupted] = ("#f0a13a", "повреждено"),
        [RegionState.Overwritten] = ("#b06ad4", "циклическая перезапись"),
        [RegionState.ReadError] = ("#e5534b", "ошибка чтения"),
        [RegionState.WriteError] = ("#8b0000", "ошибка записи"),
        [RegionState.WriteProtected] = ("#98a2b3", "защищено от записи"),
        [RegionState.Unchecked] = ("#c9d2e0", "не проверено"),
    };

    public static string ExportHtml(SessionResult result, IReadOnlyList<HistoryError>? errors = null, bool english = false)
    {
        var title = english ? VerdictNames.TitleEnglish(result.Verdict) : VerdictNames.Title(result.Verdict);
        var mode = english ? VerdictNames.ModeEnglish(result.Mode) : VerdictNames.Mode(result.Mode);
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"").Append(english ? "en" : "ru").Append("\"><head><meta charset=\"utf-8\"><title>FlashCheck — ")
          .Append(Escape(title)).Append("</title><style>").Append(HtmlStyle).Append("</style></head><body><div class=\"wrap\">");

        sb.Append("<div class='card'><h1>Отчёт FlashCheck</h1><div class='sub'>")
          .Append(Escape(Formatting.DateTimeLocal(result.StartedUtc))).Append(" · ")
          .Append(Escape(mode)).Append(" · ").Append(Escape(Formatting.Duration(result.Duration)))
          .Append(" · сеанс ").Append(result.SessionId.ToString("N")[..12]).Append("</div>");
        sb.Append("<span class='badge b-").Append(result.Verdict).Append("'>").Append(Escape(title)).Append("</span>");
        sb.Append("<ul class='reasons'>");
        foreach (var reason in result.VerdictReasons) sb.Append("<li>").Append(Escape(reason)).Append("</li>");
        sb.Append("</ul></div>");

        // Устройство
        sb.Append("<div class='card'><h2>Устройство</h2><table>");
        Row(sb, "Наименование", result.Device.DisplayName);
        Row(sb, "Производитель", result.Device.Vendor ?? "—");
        Row(sb, "Модель", result.Device.Product ?? "—");
        Row(sb, "Серийный номер устройства", string.IsNullOrWhiteSpace(result.Device.SerialNumber) ? "устройство его не сообщает" : result.Device.SerialNumber);
        Row(sb, "Серийный номер тома", string.IsNullOrWhiteSpace(result.Device.VolumeSerial) ? "—" : result.Device.VolumeSerial);
        Row(sb, "Буква диска", result.Device.DriveLetter ?? "—");
        Row(sb, "Тип подключения", BusLabel(result.Device.BusType));
        Row(sb, "Файловая система", result.Device.FileSystem ?? "—");
        Row(sb, "Размер сектора", $"{result.Device.BytesPerLogicalSector} Б (логический) / {result.Device.BytesPerPhysicalSector} Б (физический)");
        if (result.SerialOrdinal is { } ordinal) Row(sb, "Номер в партии", ordinal.ToString());
        if (!string.IsNullOrWhiteSpace(result.UserLabel)) Row(sb, "Метка", result.UserLabel);
        if (!string.IsNullOrWhiteSpace(result.Comment)) Row(sb, "Комментарий", result.Comment);
        if (result.Device.IsEmulated) Row(sb, "Источник данных", "встроенный эмулятор (демонстрационный режим)");
        if (result.Device.Smart is { Count: > 0 } smart)
        {
            sb.Append("</table><h2 style='margin-top:16px'>SMART-показатели</h2><table>");
            foreach (var attribute in smart.Take(24))
                Row(sb, $"#{attribute.Id} {attribute.Name}", attribute.IsWarning ? attribute.Value + " — ВНИМАНИЕ" : attribute.Value.ToString());
        }
        sb.Append("</table></div>");

        // Ёмкость
        var capacity = result.Capacity;
        sb.Append("<div class='card'><h2>Ёмкость и целостность</h2><table>");
        Row(sb, "Заявленная ёмкость", Formatting.Bytes(capacity.ReportedBytes));
        Row(sb, "Проверенный объём", $"{Formatting.Bytes(result.VerifiedBytes)} ({result.CoveragePercent:0.#} % заявленной ёмкости)");
        Row(sb, "Подтверждённая ёмкость", Formatting.Bytes(capacity.ConfirmedCapacityBytes));
        Row(sb, "Прочитано без ошибок", Formatting.Bytes(capacity.OkBytes));
        Row(sb, "Повреждено данных", Formatting.Bytes(capacity.CorruptedBytes));
        if (capacity.OverwrittenBytes > 0) Row(sb, "Перезаписано (циклически)", Formatting.Bytes(capacity.OverwrittenBytes));
        if (capacity.ReadErrorBytes > 0) Row(sb, "Не читается", Formatting.Bytes(capacity.ReadErrorBytes));
        if (capacity.WriteFailedBytes > 0) Row(sb, "Запись не удалась", Formatting.Bytes(capacity.WriteFailedBytes));
        if (capacity.FirstErrorOffsetBytes is { } firstError) Row(sb, "Область первой ошибки", $"смещение {firstError:N0} Б");
        if (capacity.WriteFailureBoundaryBytes is { } boundary) Row(sb, "Граница записи", Formatting.Bytes(boundary));
        if (capacity.WrapDetected)
        {
            Row(sb, "Циклическая перезапись", capacity.WrapConfirmed ? "подтверждена контрольным проходом" : "обнаружена");
            Row(sb, "Оценка фактической ёмкости", Formatting.Bytes(capacity.WrapStepBytes ?? capacity.ConfirmedCapacityBytes));
        }
        sb.Append("</table>");
        sb.Append("<div class='map'>").Append(MapHtml(result)).Append("</div>");
        sb.Append("<div class='lg'>");
        foreach (var (state, (color, label)) in MapLegend) sb.Append("<span><span class='dot' style='background:").Append(color).Append("'></span>").Append(label).Append("</span>");
        sb.Append("</div></div>");

        // Производительность
        var perf = result.Performance;
        if (perf.HasAnyMeasurement)
        {
            sb.Append("<div class='card'><h2>Производительность</h2><table>");
            Row(sb, "Последовательная запись", Formatting.Mbps(perf.SeqWriteMbps));
            Row(sb, "Последовательное чтение", Formatting.Mbps(perf.SeqReadMbps));
            if (perf.SustainedWriteMbps > 0) Row(sb, "Устойчивая скорость записи", Formatting.Mbps(perf.SustainedWriteMbps));
            if (perf.RandomReadIops > 0) Row(sb, "Случайное чтение 4K", $"{perf.RandomReadIops:N0} IOPS ({Formatting.Mbps(perf.RandomReadMbps)}), задержка: средняя {Formatting.Latency(perf.ReadLatencyAvgMs)}, 99 % до {Formatting.Latency(perf.ReadLatencyP99Ms)}");
            if (perf.RandomWriteIops > 0) Row(sb, "Случайная запись 4K", $"{perf.RandomWriteIops:N0} IOPS ({Formatting.Mbps(perf.RandomWriteMbps)}), задержка: средняя {Formatting.Latency(perf.WriteLatencyAvgMs)}, 99 % до {Formatting.Latency(perf.WriteLatencyP99Ms)}");
            if (perf.WriteSpeedDrops > 0) Row(sb, "Стабильность записи", $"{perf.WriteSpeedDrops} существенных падений, диапазон {Formatting.Mbps(perf.MinWriteMbps)}–{Formatting.Mbps(perf.MaxWriteMbps)}");
            Row(sb, "Кэш операционной системы", perf.CacheBypassed ? "обойдён при чтении" : "не обойдён: скорость чтения может быть завышена");
            sb.Append("</table>");
            sb.Append(SpeedChartSvg(result.SpeedSamples));
            sb.Append("</div>");
        }

        // Ошибки
        var errorList = errors ?? result.Errors.Select(e => new HistoryError(e.OffsetBytes, e.LengthBytes, e.Kind.ToString(), e.Message, e.ReadBackBlockIndex)).ToList();
        if (errorList.Count > 0)
        {
            sb.Append("<div class='card'><h2>Ошибки (первые 500)</h2><table><tr><th>Смещение, Б</th><th>Длина, Б</th><th>Тип</th><th>Описание</th></tr>");
            foreach (var error in errorList.Take(500))
            {
                sb.Append("<tr><td>").Append(error.OffsetBytes.ToString("N0", CultureInfo.InvariantCulture))
                  .Append("</td><td>").Append(error.LengthBytes.ToString("N0", CultureInfo.InvariantCulture))
                  .Append("</td><td>").Append(Escape(error.Kind))
                  .Append("</td><td>").Append(Escape(error.Message));
                if (error.ReadBackBlockIndex is { } readBack) sb.Append(" (прочитан блок ").Append(readBack).Append(")");
                sb.Append("</td></tr>");
            }
            sb.Append("</table></div>");
        }

        // Журнал
        sb.Append("<div class='card'><h2>Журнал выполнения</h2><div class='log'>");
        foreach (var entry in result.Log)
            sb.Append(entry.TimeUtc.ToLocalTime().ToString("HH:mm:ss.fff")).Append("  [").Append(entry.Level).Append("]  ").Append(Escape(entry.Message)).Append('\n');
        sb.Append("</div></div>");

        sb.Append("<div class='note'>Отчёт сформирован приложением FlashCheck. Диагностика выполнялась локально, данные никуда не передавались.</div></div></body></html>");
        return sb.ToString();
    }

    public static void SaveHtml(SessionResult result, string path, bool english = false) =>
        File.WriteAllText(path, ExportHtml(result, null, english), new UTF8Encoding(false));

    private static string MapHtml(SessionResult result)
    {
        var capacity = result.Capacity;
        long reported = Math.Max(1, capacity.ReportedBytes);
        var parts = new List<(long Bytes, RegionState State)>
        {
            (capacity.OkBytes, RegionState.Ok),
            (capacity.CorruptedBytes, RegionState.Corrupted),
            (capacity.OverwrittenBytes, RegionState.Overwritten),
            (capacity.ReadErrorBytes, RegionState.ReadError),
            (capacity.WriteFailedBytes, RegionState.WriteError),
        };
        long known = parts.Sum(p => p.Bytes);
        if (known < reported) parts.Add((reported - known, RegionState.Unchecked));
        var sb = new StringBuilder();
        foreach (var (bytes, state) in parts.Where(p => p.Bytes > 0))
        {
            sb.Append("<div style='background:").Append(MapLegend[state].Color)
              .Append(";flex-grow:").Append(Math.Max(1, bytes * 1000 / reported)).Append("'></div>");
        }
        return sb.ToString();
    }

    private static string SpeedChartSvg(IReadOnlyList<SpeedSample> samples)
    {
        var points = samples.Where(s => s.WriteMbps > 0 || s.ReadMbps > 0).ToList();
        if (points.Count < 2) return string.Empty;
        const double width = 1000, height = 220;
        double maxSpeed = Math.Max(1.0, points.Max(s => Math.Max(s.WriteMbps, s.ReadMbps)) * 1.1);
        double maxTime = points[^1].TimeSeconds;
        if (maxTime <= 0) maxTime = 1;

        string Line(Func<SpeedSample, double> value)
        {
            var sb = new StringBuilder();
            foreach (var sample in points)
            {
                if (value(sample) <= 0) continue;
                sb.Append((sample.TimeSeconds / maxTime * width).ToString("F1", CultureInfo.InvariantCulture))
                  .Append(',')
                  .Append((height - 30 - value(sample) / maxSpeed * (height - 50)).ToString("F1", CultureInfo.InvariantCulture))
                  .Append(' ');
            }
            return sb.ToString();
        }

        var grid = new StringBuilder();
        for (int i = 1; i <= 4; i++)
        {
            double y = 30 + i * (height - 50) / 4;
            double label = maxSpeed * (1 - i / 4.0);
            grid.Append("<line x1='0' y1='").Append(y.ToString("F1", CultureInfo.InvariantCulture)).Append("' x2='").Append(width)
                .Append("' y2='").Append(y.ToString("F1", CultureInfo.InvariantCulture)).Append("' stroke='#e8ecf3'/>")
                .Append("<text x='6' y='").Append((y - 4).ToString("F1", CultureInfo.InvariantCulture)).Append("' font-size='11' fill='#8a93a6'>")
                .Append(label.ToString("F0", CultureInfo.InvariantCulture)).Append("</text>");
        }

        return $"<svg viewBox='0 0 {width} {height}' style='width:100%;margin-top:14px;background:#fafbfe;border:1px solid #e4e9f2;border-radius:8px'>"
            + grid
            + $"<polyline fill='none' stroke='#d9534f' stroke-width='2' points='{Line(s => s.WriteMbps)}'/>"
            + $"<polyline fill='none' stroke='#3b82f6' stroke-width='2' points='{Line(s => s.ReadMbps)}'/>"
            + $"<text x='8' y='16' font-size='12' fill='#5f6b87'>скорость, МБ/с — красная запись, синяя чтение, максимум {maxSpeed:0}</text></svg>";
    }

    /// <summary>Сводный HTML-отчёт по списку проверок (история или партия).</summary>
    public static string ExportHtml(IEnumerable<HistoryRecord> records, string? title = null, HistoryStatistics? statistics = null)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"ru\"><head><meta charset=\"utf-8\"><title>FlashCheck — история проверок</title><style>").Append(HtmlStyle)
          .Append("</style></head><body><div class='wrap'><div class='card'><h1>").Append(Escape(title ?? "История проверок FlashCheck")).Append("</h1>");
        if (statistics is { } stats)
        {
            sb.Append("<table style='max-width:640px'><tr><th>Всего проверок</th><td>").Append(stats.Total)
              .Append("</td><th>PASS</th><td>").Append(stats.Pass)
              .Append("</td><th>WARNING</th><td>").Append(stats.Warning)
              .Append("</td></tr><tr><th>FAIL</th><td>").Append(stats.Fail)
              .Append("</td><th>FAKE</th><td>").Append(stats.Fake)
              .Append("</td><th>INCONCLUSIVE</th><td>").Append(stats.Inconclusive).Append("</td></tr></table>");
        }
        sb.Append("</div><div class='card'><table><tr><th>№</th><th>Дата</th><th>Устройство</th><th>Режим</th><th>Вердикт</th><th>Ёмкость заявл. / подтв.</th><th>Проверено</th><th>Запись / чтение</th><th>Ошибок</th><th>Метка</th><th>Комментарий</th></tr>");
        foreach (var record in records)
        {
            sb.Append("<tr><td>").Append(record.Id)
              .Append("</td><td>").Append(record.StartedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm"))
              .Append("</td><td>").Append(Escape(record.DeviceName))
              .Append("</td><td>").Append(Escape(VerdictNames.Mode(record.Mode)))
              .Append("</td><td><span class='badge b-").Append(record.Verdict).Append("'>").Append(VerdictNames.Short(record.Verdict)).Append("</span></td>")
              .Append("<td>").Append(Formatting.Bytes(record.ReportedCapacityBytes)).Append(" / ").Append(Formatting.Bytes(record.ConfirmedCapacityBytes)).Append("</td>")
              .Append("<td>").Append(Formatting.Percent(record.CoveragePercent, 0)).Append("</td>")
              .Append("<td>").Append(Formatting.Mbps(record.SeqWriteMbps)).Append(" / ").Append(Formatting.Mbps(record.SeqReadMbps)).Append("</td>")
              .Append("<td>").Append(record.ErrorCount).Append("</td>")
              .Append("<td>").Append(Escape(record.UserLabel ?? (record.SerialOrdinal is { } ordinal ? $"№{ordinal}" : "—"))).Append("</td>")
              .Append("<td>").Append(Escape(record.Comment ?? string.Empty)).Append("</td></tr>");
        }
        sb.Append("</table></div></div></body></html>");
        return sb.ToString();
    }

    public static void SaveHtml(IEnumerable<HistoryRecord> records, string path, string? title = null, HistoryStatistics? statistics = null) =>
        File.WriteAllText(path, ExportHtml(records, title, statistics), new UTF8Encoding(false));

    private static void Row(StringBuilder sb, string key, string value) =>
        sb.Append("<tr><th>").Append(Escape(key)).Append("</th><td>").Append(Escape(value)).Append("</td></tr>");

    private static string Escape(string text) => text
        .Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal)
        .Replace("\"", "&quot;", StringComparison.Ordinal);

    public static string BusLabel(DeviceBusType bus) => bus switch
    {
        DeviceBusType.Usb => "USB",
        DeviceBusType.Sd => "SD",
        DeviceBusType.Mmc => "MMC/eMMC",
        DeviceBusType.Ieee1394 => "FireWire",
        DeviceBusType.Sata => "SATA",
        DeviceBusType.Nvme => "NVMe",
        DeviceBusType.Sas => "SAS",
        DeviceBusType.Ata => "ATA (IDE)",
        DeviceBusType.Atapi => "ATAPI",
        DeviceBusType.Scsi => "SCSI",
        DeviceBusType.Raid => "RAID-контроллер",
        DeviceBusType.Spaces => "Дисковое пространство Windows",
        DeviceBusType.Virtual => "Виртуальный диск",
        _ => bus.ToString(),
    };

    /// <summary>Текстовое сравнение повторных проверок одного накопителя.</summary>
    public static string CompareRecords(HistoryRecord older, HistoryRecord newer)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Предыдущая проверка: {older.StartedUtc.ToLocalTime():dd.MM.yyyy HH:mm} — {VerdictNames.Short(older.Verdict)}, запись {Formatting.Mbps(older.SeqWriteMbps)}, чтение {Formatting.Mbps(older.SeqReadMbps)}, ошибок {older.ErrorCount}");
        sb.AppendLine($"Текущая проверка:    {newer.StartedUtc.ToLocalTime():dd.MM.yyyy HH:mm} — {VerdictNames.Short(newer.Verdict)}, запись {Formatting.Mbps(newer.SeqWriteMbps)}, чтение {Formatting.Mbps(newer.SeqReadMbps)}, ошибок {newer.ErrorCount}");
        double deltaWrite = newer.SeqWriteMbps - older.SeqWriteMbps;
        double deltaRead = newer.SeqReadMbps - older.SeqReadMbps;
        sb.AppendLine($"Изменение скорости: запись {deltaWrite:+0.#;-0.#;0} МБ/с, чтение {deltaRead:+0.#;-0.#;0} МБ/с");
        if (older.Verdict != newer.Verdict)
            sb.AppendLine($"Вердикт изменился: {VerdictNames.Short(older.Verdict)} → {VerdictNames.Short(newer.Verdict)}");
        return sb.ToString();
    }
}
