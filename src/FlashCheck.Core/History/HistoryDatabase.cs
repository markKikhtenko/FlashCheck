using System.Text.Json;
using System.Text.Json.Serialization;
using FlashCheck.Core.Models;
using Microsoft.Data.Sqlite;

namespace FlashCheck.Core.History;

/// <summary>Краткая запись истории проверок.</summary>
public sealed class HistoryRecord
{
    public long Id { get; set; }
    public DateTime StartedUtc { get; set; }
    public DateTime FinishedUtc { get; set; }
    public DiagnosticMode Mode { get; set; }
    public VerdictStatus Verdict { get; set; }
    public string VerdictSummary { get; set; } = string.Empty;
    public string VerdictReasons { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string DeviceProduct { get; set; } = string.Empty;
    public string DeviceSerial { get; set; } = string.Empty;
    public string DeviceHistoryKey { get; set; } = string.Empty;
    public string BusType { get; set; } = string.Empty;
    public bool IsEmulated { get; set; }
    public long ReportedCapacityBytes { get; set; }
    public long ConfirmedCapacityBytes { get; set; }
    public long VerifiedBytes { get; set; }
    public double CoveragePercent { get; set; }
    public double SeqWriteMbps { get; set; }
    public double SeqReadMbps { get; set; }
    public double RandomReadIops { get; set; }
    public double RandomWriteIops { get; set; }
    public long ErrorCount { get; set; }
    public long? FirstErrorOffsetBytes { get; set; }
    public bool WrapDetected { get; set; }
    public Termination Termination { get; set; }
    public int? SerialOrdinal { get; set; }
    public Guid? BatchId { get; set; }
    public string? UserLabel { get; set; }
    public string? Comment { get; set; }

    public TimeSpan Duration => FinishedUtc - StartedUtc;

    /// <summary>Отображаемое имя: пользовательская метка, иначе наименование устройства.</summary>
    public string DisplayTitle => !string.IsNullOrWhiteSpace(UserLabel) ? UserLabel : DeviceName;
}

/// <summary>Область ошибки, сохранённая в истории.</summary>
public sealed record HistoryError(long OffsetBytes, long LengthBytes, string Kind, string Message, long? ReadBackBlockIndex);

/// <summary>Сводная статистика проверок.</summary>
public readonly record struct HistoryStatistics(int Total, int Pass, int Warning, int Fail, int Fake, int Inconclusive)
{
    public static HistoryStatistics Empty => new(0, 0, 0, 0, 0, 0);
}

/// <summary>
/// Локальное хранилище результатов (SQLite). Работает полностью офлайн; повторные проверки
/// одного накопителя группируются по DeviceHistoryKey и доступны для сравнения.
/// </summary>
public sealed class HistoryDatabase : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly SqliteConnection _connection;
    private readonly object _gate = new();

    public HistoryDatabase(string databasePath)
    {
        var full = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = full, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString());
        _connection.Open();
        using var pragma = _connection.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON;";
        pragma.ExecuteNonQuery();
        Migrate();
    }

    private void Migrate()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS runs (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                session_id TEXT NOT NULL,
                started_utc TEXT NOT NULL,
                finished_utc TEXT NOT NULL,
                mode TEXT NOT NULL,
                verdict TEXT NOT NULL,
                verdict_summary TEXT NOT NULL DEFAULT '',
                verdict_reasons TEXT NOT NULL DEFAULT '',
                device_name TEXT NOT NULL DEFAULT '',
                device_product TEXT NOT NULL DEFAULT '',
                device_serial TEXT NOT NULL DEFAULT '',
                device_history_key TEXT NOT NULL DEFAULT '',
                bus_type TEXT NOT NULL DEFAULT '',
                is_emulated INTEGER NOT NULL DEFAULT 0,
                reported_capacity INTEGER NOT NULL DEFAULT 0,
                confirmed_capacity INTEGER NOT NULL DEFAULT 0,
                verified_bytes INTEGER NOT NULL DEFAULT 0,
                coverage_percent REAL NOT NULL DEFAULT 0,
                seq_write_mbps REAL NOT NULL DEFAULT 0,
                seq_read_mbps REAL NOT NULL DEFAULT 0,
                random_read_iops REAL NOT NULL DEFAULT 0,
                random_write_iops REAL NOT NULL DEFAULT 0,
                error_count INTEGER NOT NULL DEFAULT 0,
                first_error_offset INTEGER,
                wrap_detected INTEGER NOT NULL DEFAULT 0,
                termination TEXT NOT NULL DEFAULT 'Completed',
                serial_ordinal INTEGER,
                batch_id TEXT,
                user_label TEXT,
                comment TEXT,
                full_json TEXT NOT NULL DEFAULT '{}'
            );
            CREATE INDEX IF NOT EXISTS idx_runs_key ON runs(device_history_key);
            CREATE INDEX IF NOT EXISTS idx_runs_started ON runs(started_utc);
            CREATE INDEX IF NOT EXISTS idx_runs_batch ON runs(batch_id);
            CREATE TABLE IF NOT EXISTS speed_samples (
                run_id INTEGER NOT NULL REFERENCES runs(id) ON DELETE CASCADE,
                t_seconds REAL NOT NULL,
                write_mbps REAL NOT NULL,
                read_mbps REAL NOT NULL
            );
            CREATE TABLE IF NOT EXISTS error_regions (
                run_id INTEGER NOT NULL REFERENCES runs(id) ON DELETE CASCADE,
                offset_bytes INTEGER NOT NULL,
                length_bytes INTEGER NOT NULL,
                kind TEXT NOT NULL,
                message TEXT NOT NULL DEFAULT '',
                read_back_block_index INTEGER
            );
            CREATE TABLE IF NOT EXISTS batches (
                id TEXT PRIMARY KEY,
                started_utc TEXT NOT NULL,
                label_prefix TEXT NOT NULL,
                mode TEXT NOT NULL,
                next_ordinal INTEGER NOT NULL DEFAULT 1
            );
            """;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Сохраняет результат сеанса и возвращает идентификатор записи.</summary>
    public long AddRun(SessionResult result)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();
            long id;
            using (var cmd = _connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = """
                    INSERT INTO runs (session_id, started_utc, finished_utc, mode, verdict, verdict_summary, verdict_reasons,
                        device_name, device_product, device_serial, device_history_key, bus_type, is_emulated,
                        reported_capacity, confirmed_capacity, verified_bytes, coverage_percent,
                        seq_write_mbps, seq_read_mbps, random_read_iops, random_write_iops,
                        error_count, first_error_offset, wrap_detected, termination,
                        serial_ordinal, batch_id, user_label, comment, full_json)
                    VALUES ($sessionId, $started, $finished, $mode, $verdict, $summary, $reasons,
                        $name, $product, $serial, $hkey, $bus, $emulated,
                        $reported, $confirmed, $verified, $coverage,
                        $sw, $sr, $ri, $wi,
                        $errc, $ferr, $wrap, $termination,
                        $ordinal, $batch, $label, $comment, $full)
                    RETURNING id;
                    """;
                cmd.Parameters.AddWithValue("$sessionId", result.SessionId.ToString());
                cmd.Parameters.AddWithValue("$started", result.StartedUtc.ToString("O"));
                cmd.Parameters.AddWithValue("$finished", result.FinishedUtc.ToString("O"));
                cmd.Parameters.AddWithValue("$mode", result.Mode.ToString());
                cmd.Parameters.AddWithValue("$verdict", result.Verdict.ToString());
                cmd.Parameters.AddWithValue("$summary", result.VerdictSummary);
                cmd.Parameters.AddWithValue("$reasons", string.Join("\n", result.VerdictReasons));
                cmd.Parameters.AddWithValue("$name", result.Device.DisplayName);
                cmd.Parameters.AddWithValue("$product", result.Device.Product ?? result.Device.Vendor ?? string.Empty);
                cmd.Parameters.AddWithValue("$serial", result.Device.SerialNumber ?? string.Empty);
                cmd.Parameters.AddWithValue("$hkey", result.Device.HistoryKey);
                cmd.Parameters.AddWithValue("$bus", result.Device.BusType.ToString());
                cmd.Parameters.AddWithValue("$emulated", result.Device.IsEmulated ? 1 : 0);
                cmd.Parameters.AddWithValue("$reported", result.Capacity.ReportedBytes);
                cmd.Parameters.AddWithValue("$confirmed", result.Capacity.ConfirmedCapacityBytes);
                cmd.Parameters.AddWithValue("$verified", result.VerifiedBytes);
                cmd.Parameters.AddWithValue("$coverage", result.CoveragePercent);
                cmd.Parameters.AddWithValue("$sw", result.Performance.SeqWriteMbps);
                cmd.Parameters.AddWithValue("$sr", result.Performance.SeqReadMbps);
                cmd.Parameters.AddWithValue("$ri", result.Performance.RandomReadIops);
                cmd.Parameters.AddWithValue("$wi", result.Performance.RandomWriteIops);
                cmd.Parameters.AddWithValue("$errc", result.ErrorCount);
                cmd.Parameters.AddWithValue("$ferr", (object?)result.Capacity.FirstErrorOffsetBytes ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$wrap", result.Capacity.WrapDetected ? 1 : 0);
                cmd.Parameters.AddWithValue("$termination", result.Termination.ToString());
                cmd.Parameters.AddWithValue("$ordinal", (object?)result.SerialOrdinal ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$batch", (object?)result.BatchId?.ToString() ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$label", (object?)result.UserLabel ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$comment", (object?)result.Comment ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$full", JsonSerializer.Serialize(result, JsonOptions));
                id = (long)(cmd.ExecuteScalar() ?? 0L);
            }

            using (var cmd = _connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = "INSERT INTO speed_samples (run_id, t_seconds, write_mbps, read_mbps) VALUES ($r, $t, $w, $rd)";
                var run = cmd.Parameters.Add("$r", SqliteType.Integer);
                var time = cmd.Parameters.Add("$t", SqliteType.Real);
                var write = cmd.Parameters.Add("$w", SqliteType.Real);
                var read = cmd.Parameters.Add("$rd", SqliteType.Real);
                run.Value = id;
                foreach (var sample in result.SpeedSamples)
                {
                    time.Value = sample.TimeSeconds;
                    write.Value = sample.WriteMbps;
                    read.Value = sample.ReadMbps;
                    cmd.ExecuteNonQuery();
                }
            }

            using (var cmd = _connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = "INSERT INTO error_regions (run_id, offset_bytes, length_bytes, kind, message, read_back_block_index) VALUES ($r, $o, $l, $k, $m, $b)";
                var run = cmd.Parameters.Add("$r", SqliteType.Integer);
                var offset = cmd.Parameters.Add("$o", SqliteType.Integer);
                var length = cmd.Parameters.Add("$l", SqliteType.Integer);
                var kind = cmd.Parameters.Add("$k", SqliteType.Text);
                var message = cmd.Parameters.Add("$m", SqliteType.Text);
                var readBack = cmd.Parameters.Add("$b", SqliteType.Integer);
                run.Value = id;
                foreach (var error in result.Errors)
                {
                    offset.Value = error.OffsetBytes;
                    length.Value = error.LengthBytes;
                    kind.Value = error.Kind.ToString();
                    message.Value = error.Message;
                    readBack.Value = (object?)error.ReadBackBlockIndex ?? DBNull.Value;
                    cmd.ExecuteNonQuery();
                }
            }
            transaction.Commit();
            return id;
        }
    }

    public void UpdateAnnotation(long runId, string? userLabel, string? comment)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "UPDATE runs SET user_label = $label, comment = $comment WHERE id = $id";
            cmd.Parameters.AddWithValue("$label", (object?)userLabel ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$comment", (object?)comment ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$id", runId);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteRun(long runId)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "PRAGMA foreign_keys = ON; DELETE FROM runs WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", runId);
            cmd.ExecuteNonQuery();
        }
    }

    public void ClearAll()
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM runs; DELETE FROM batches;";
            cmd.ExecuteNonQuery();
        }
    }

    public int CountRuns()
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM runs";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public List<HistoryRecord> GetRuns(int limit = 2000, string? historyKey = null, Guid? batchId = null)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, started_utc, finished_utc, mode, verdict, verdict_summary, verdict_reasons,
                       device_name, device_product, device_serial, device_history_key, bus_type, is_emulated,
                       reported_capacity, confirmed_capacity, verified_bytes, coverage_percent,
                       seq_write_mbps, seq_read_mbps, random_read_iops, random_write_iops,
                       error_count, first_error_offset, wrap_detected, termination,
                       serial_ordinal, batch_id, user_label, comment
                FROM runs
                """ + (historyKey is not null ? " WHERE device_history_key = $key" : batchId is not null ? " WHERE batch_id = $batch" : string.Empty)
                + " ORDER BY started_utc DESC LIMIT $limit";
            if (historyKey is not null) cmd.Parameters.AddWithValue("$key", historyKey);
            if (batchId is not null) cmd.Parameters.AddWithValue("$batch", batchId.Value.ToString());
            cmd.Parameters.AddWithValue("$limit", limit);
            using var reader = cmd.ExecuteReader();
            var list = new List<HistoryRecord>();
            while (reader.Read()) list.Add(ReadRecord(reader));
            return list;
        }
    }

    private static HistoryRecord ReadRecord(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        StartedUtc = Parse(r.GetString(1)),
        FinishedUtc = Parse(r.GetString(2)),
        Mode = Enum.Parse<DiagnosticMode>(r.GetString(3)),
        Verdict = Enum.Parse<VerdictStatus>(r.GetString(4)),
        VerdictSummary = r.GetString(5),
        VerdictReasons = r.GetString(6),
        DeviceName = r.GetString(7),
        DeviceProduct = r.GetString(8),
        DeviceSerial = r.GetString(9),
        DeviceHistoryKey = r.GetString(10),
        BusType = r.GetString(11),
        IsEmulated = r.GetInt64(12) != 0,
        ReportedCapacityBytes = r.GetInt64(13),
        ConfirmedCapacityBytes = r.GetInt64(14),
        VerifiedBytes = r.GetInt64(15),
        CoveragePercent = r.GetDouble(16),
        SeqWriteMbps = r.GetDouble(17),
        SeqReadMbps = r.GetDouble(18),
        RandomReadIops = r.GetDouble(19),
        RandomWriteIops = r.GetDouble(20),
        ErrorCount = r.GetInt64(21),
        FirstErrorOffsetBytes = r.IsDBNull(22) ? null : r.GetInt64(22),
        WrapDetected = r.GetInt64(23) != 0,
        Termination = Enum.TryParse<Termination>(r.GetString(24), out var termination) ? termination : Termination.Completed,
        SerialOrdinal = r.IsDBNull(25) ? null : (int)r.GetInt64(25),
        BatchId = r.IsDBNull(26) || !Guid.TryParse(r.GetString(26), out var batch) ? null : batch,
        UserLabel = r.IsDBNull(27) ? null : r.GetString(27),
        Comment = r.IsDBNull(28) ? null : r.GetString(28),
    };

    private static DateTime Parse(string text) =>
        DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var value)
            ? value : DateTime.MinValue;

    /// <summary>Полный результат сеанса по идентификатору; null, если запись удалена.</summary>
    public SessionResult? GetFullResult(long runId)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT full_json, user_label, comment FROM runs WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", runId);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;
            var result = JsonSerializer.Deserialize<SessionResult>(reader.GetString(0), JsonOptions);
            if (result is null) return null;
            result.UserLabel = reader.IsDBNull(1) ? null : reader.GetString(1);
            result.Comment = reader.IsDBNull(2) ? null : reader.GetString(2);
            return result;
        }
    }

    public List<HistoryError> GetErrors(long runId)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT offset_bytes, length_bytes, kind, message, read_back_block_index FROM error_regions WHERE run_id = $id ORDER BY offset_bytes LIMIT 5000";
            cmd.Parameters.AddWithValue("$id", runId);
            using var reader = cmd.ExecuteReader();
            var list = new List<HistoryError>();
            while (reader.Read())
            {
                list.Add(new HistoryError(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetInt64(4)));
            }
            return list;
        }
    }

    public List<SpeedSample> GetSpeedSamples(long runId)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT t_seconds, write_mbps, read_mbps FROM speed_samples WHERE run_id = $id ORDER BY t_seconds";
            cmd.Parameters.AddWithValue("$id", runId);
            using var reader = cmd.ExecuteReader();
            var list = new List<SpeedSample>();
            while (reader.Read()) list.Add(new SpeedSample(reader.GetDouble(0), reader.GetDouble(1), reader.GetDouble(2)));
            return list;
        }
    }

    /// <summary>Сводная статистика: по всей истории либо по одной серийной партии.</summary>
    public HistoryStatistics GetStatistics(Guid? batchId = null, bool includeEmulated = true)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT verdict, COUNT(*) FROM runs WHERE 1=1"
                + (batchId is not null ? " AND batch_id = $batch" : string.Empty)
                + (includeEmulated ? string.Empty : " AND is_emulated = 0")
                + " GROUP BY verdict";
            if (batchId is not null) cmd.Parameters.AddWithValue("$batch", batchId.Value.ToString());
            using var reader = cmd.ExecuteReader();
            int total = 0, pass = 0, warning = 0, fail = 0, fake = 0, inconclusive = 0;
            while (reader.Read())
            {
                int count = (int)reader.GetInt64(1);
                total += count;
                switch (Enum.TryParse<VerdictStatus>(reader.GetString(0), out var verdict) ? verdict : VerdictStatus.Inconclusive)
                {
                    case VerdictStatus.Pass: pass += count; break;
                    case VerdictStatus.Warning: warning += count; break;
                    case VerdictStatus.Fail: fail += count; break;
                    case VerdictStatus.Fake: fake += count; break;
                    default: inconclusive += count; break;
                }
            }
            return new HistoryStatistics(total, pass, warning, fail, fake, inconclusive);
        }
    }

    // ---------- серийные партии ----------

    public void SaveBatch(SerialBatch batch)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO batches (id, started_utc, label_prefix, mode, next_ordinal)
                VALUES ($id, $started, $prefix, $mode, $next)
                ON CONFLICT(id) DO UPDATE SET next_ordinal = excluded.next_ordinal, mode = excluded.mode, label_prefix = excluded.label_prefix
                """;
            cmd.Parameters.AddWithValue("$id", batch.Id.ToString());
            cmd.Parameters.AddWithValue("$started", batch.StartedUtc.ToString("O"));
            cmd.Parameters.AddWithValue("$prefix", batch.LabelPrefix);
            cmd.Parameters.AddWithValue("$mode", batch.Mode.ToString());
            cmd.Parameters.AddWithValue("$next", batch.NextOrdinal);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteBatch(Guid batchId)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM batches WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", batchId.ToString());
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Активная серийная партия (последняя сохранённая), если она есть.</summary>
    public SerialBatch? GetLatestBatch()
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT id, started_utc, label_prefix, mode, next_ordinal FROM batches ORDER BY started_utc DESC LIMIT 1";
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;
            return new SerialBatch(
                Guid.Parse(reader.GetString(0)),
                Parse(reader.GetString(1)),
                reader.GetString(2),
                Enum.TryParse<DiagnosticMode>(reader.GetString(3), out var mode) ? mode : DiagnosticMode.Quick)
            {
                NextOrdinal = (int)reader.GetInt64(4),
            };
        }
    }

    public void Dispose() => _connection.Dispose();
}

/// <summary>Серийная проверка: один профиль на партию накопителей, каждому — порядковый номер и метка.</summary>
public sealed class SerialBatch
{
    public SerialBatch(Guid id, DateTime startedUtc, string labelPrefix, DiagnosticMode mode)
    {
        Id = id;
        StartedUtc = startedUtc;
        LabelPrefix = labelPrefix;
        Mode = mode;
    }

    public Guid Id { get; }
    public DateTime StartedUtc { get; }
    public string LabelPrefix { get; }
    public DiagnosticMode Mode { get; }
    public int NextOrdinal { get; set; } = 1;

    /// <summary>Источники идентификации уже обработанных в партии устройств, чтобы не предлагать их повторно.</summary>
    public HashSet<string> HandledIdentityKeys { get; } = [];

    public int ReserveOrdinal()
    {
        int ordinal = NextOrdinal;
        NextOrdinal++;
        return ordinal;
    }

    public string LabelFor(int ordinal, int width = 2) => $"{LabelPrefix}-{ordinal.ToString("D" + Math.Max(1, width))}";
}
