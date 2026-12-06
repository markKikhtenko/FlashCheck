using FlashCheck.Core.Devices;
using FlashCheck.Core.Models;
using FlashCheck.Core.TestData;

namespace FlashCheck.Core.Engine.Strategies;

/// <summary>
/// Полная диагностика с уничтожением данных: запись уникальных тестовых блоков по всему
/// логическому адресному пространству, чтение с поблочной проверкой, определение фактически
/// подтверждённой ёмкости и построение карты ошибок. При признаках циклической перезаписи
/// выполняется контрольный проход, который прямо подтверждает (или опровергает) подделку.
/// </summary>
public sealed class DestructiveFullStrategy
{
    private const int FailureStreakLimit = 8;

    public void Run(DiagnosticRequest request, RunContext ctx, CancellationToken ct)
    {
        var options = request.Options;
        var result = ctx.Result;

        var raw = request.Access.TryOpenRaw(forWrite: true);
        if (raw is null)
        {
            result.Termination = Termination.NeedsElevation;
            ctx.Log(LogLevel.Warning, "сырой доступ для записи недоступен: для полной проверки с уничтожением данных нужны права администратора");
            return;
        }
        using var _ = raw;
        if (!raw.CanWrite)
        {
            ctx.Error(new ErrorRegion { OffsetBytes = 0, LengthBytes = raw.CapacityBytes, Kind = ErrorKind.WriteProtect, Message = "устройство открыто только для чтения" });
            result.Termination = Termination.Blocked;
            result.AbortReason = "устройство недоступно для записи";
            return;
        }

        long capacity = raw.CapacityBytes;
        int sector = Math.Max(512, raw.SectorSize);
        int block = StrategyHelpers.BlockFor(options, sector);
        long totalBlocks = Math.Max(1, (capacity + block - 1) / block);
        var buffer = new byte[block];
        var scratch = new byte[block];
        var state = new RegionState[totalBlocks];
        ulong salt = TestBlockBuilder.NewSalt();
        bool anythingWritten = false;

        try
        {
            ctx.Log(LogLevel.Info, $"адресное пространство: {Formatting.Bytes(capacity)}; сектор {sector} Б; тестовый блок {Formatting.Bytes(block, 0)}; всего блоков: {totalBlocks:N0}");

            // ================= Запись =================
            ctx.Stage(StageKind.Writing, "Запись уникальных тестовых данных по всей ёмкости");
            ctx.BeginPhase();
            long writeLimit = totalBlocks;
            bool writeProtected = false;
            int streak = 0;
            long streakStart = 0;

            for (long i = 0; i < totalBlocks; i++)
            {
                ct.ThrowIfCancellationRequested();
                long offset = i * block;
                int len = (int)Math.Min(block, capacity - offset);
                TestBlockBuilder.Fill(buffer, len, salt, (ulong)i);
                var r = raw.Write(offset, buffer, len);
                if (!r.Success)
                {
                    anythingWritten = true;
                    if (IoErrors.IsDeviceGone(r.Win32Error)) throw new DeviceGoneException(r.Win32Error);
                    if (IoErrors.IsWriteProtected(r.Win32Error))
                    {
                        writeProtected = true;
                        writeLimit = i;
                        ctx.Error(new ErrorRegion { OffsetBytes = offset, LengthBytes = capacity - offset, Kind = ErrorKind.WriteProtect, Win32Error = r.Win32Error, Message = IoErrors.Describe(r.Win32Error) });
                        ctx.Map(offset, capacity - offset, RegionState.WriteProtected);
                        ctx.Log(LogLevel.Warning, "устройство защищено от записи: фаза записи остановлена");
                        break;
                    }
                    streak++;
                    if (streak == 1) streakStart = i;
                    state[i] = RegionState.WriteError;
                    ctx.Map(offset, len, RegionState.WriteError);
                    ctx.Error(new ErrorRegion { OffsetBytes = offset, LengthBytes = len, Kind = IoErrors.WriteErrorKind(r.Win32Error), Win32Error = r.Win32Error, Message = r.ErrorMessage ?? IoErrors.Describe(r.Win32Error) });
                    if (streak >= FailureStreakLimit)
                    {
                        writeLimit = streakStart;
                        ctx.Log(LogLevel.Warning, $"запись не удаётся подряд начиная со смещения {Formatting.Bytes(streakStart * block)}: вероятная граница фактической ёмкости, запись остановлена");
                        break;
                    }
                }
                else
                {
                    streak = 0;
                    anythingWritten = true;
                    state[i] = RegionState.Written;
                    ctx.AddWrite(len);
                    ctx.Map(offset, len, RegionState.Written);
                }
                if ((i & 15) == 15 || i == totalBlocks - 1)
                    ctx.StageProgress((double)(i + 1) / totalBlocks, (i + 1) * block, totalBlocks * block);
            }
            raw.Flush();
            double seqWrite = ctx.PhaseWriteMbps;
            ctx.StageProgress(1, writeLimit * block, totalBlocks * block);
            ctx.Log(LogLevel.Info, writeProtected
                ? "запись прервана из-за защиты от записи"
                : $"фаза записи завершена: записано {Formatting.Bytes(writeLimit * block)}; средняя скорость записи {Formatting.Mbps(seqWrite)}");

            long okBlocks = 0, corruptedBlocks = 0, overwrittenBlocks = 0, readErrorBlocks = 0;
            long okBytes = 0, corruptedBytes = 0, overwrittenBytes = 0, readErrorBytes = 0;
            long? firstError = null;
            var shifts = new HashSet<long>();
            double seqRead = 0;
            bool wrap = false, wrapConfirmed = false;
            long realBlocks = 0;
            long? wrapStep = null;

            if (writeProtected && writeLimit == 0)
            {
                // Ничего не записано: докладываем только факт защиты от записи.
            }
            else
            {
                // ================= Чтение и проверка =================
                ctx.Stage(StageKind.Verifying, "Чтение и поблочная проверка целостности");
                ctx.BeginPhase();
                for (long i = 0; i < writeLimit; i++)
                {
                    if (state[i] == RegionState.WriteError) continue;
                    ct.ThrowIfCancellationRequested();
                    long offset = i * block;
                    int len = (int)Math.Min(block, capacity - offset);
                    var r = raw.Read(offset, buffer, len);
                    if (!r.Success)
                    {
                        if (IoErrors.IsDeviceGone(r.Win32Error)) throw new DeviceGoneException(r.Win32Error);
                        readErrorBlocks++;
                        readErrorBytes += len;
                        firstError ??= offset;
                        state[i] = RegionState.ReadError;
                        ctx.Map(offset, len, RegionState.ReadError);
                        ctx.Error(new ErrorRegion { OffsetBytes = offset, LengthBytes = len, Kind = IoErrors.ReadErrorKind(r.Win32Error), Win32Error = r.Win32Error, Message = r.ErrorMessage ?? IoErrors.Describe(r.Win32Error) });
                    }
                    else
                    {
                        ctx.AddRead(len);
                        var verdict = TestBlockBuilder.Verify(buffer, len, salt, (ulong)i, scratch);
                        if (verdict.IsOk)
                        {
                            okBlocks++;
                            okBytes += len;
                            state[i] = RegionState.Ok;
                            ctx.Map(offset, len, RegionState.Ok);
                        }
                        else if (verdict.State == BlockVerifyState.Overwritten)
                        {
                            overwrittenBlocks++;
                            overwrittenBytes += len;
                            firstError ??= offset;
                            shifts.Add(verdict.ReadBackBlockIndex!.Value - i);
                            state[i] = RegionState.Overwritten;
                            ctx.Map(offset, len, RegionState.Overwritten);
                            ctx.Error(new ErrorRegion { OffsetBytes = offset, LengthBytes = len, Kind = ErrorKind.Overwritten, ReadBackBlockIndex = verdict.ReadBackBlockIndex, Message = verdict.Detail ?? "данные повреждены" });
                        }
                        else
                        {
                            corruptedBlocks++;
                            corruptedBytes += len;
                            firstError ??= offset;
                            state[i] = RegionState.Corrupted;
                            ctx.Map(offset, len, RegionState.Corrupted);
                            ctx.Error(new ErrorRegion { OffsetBytes = offset, LengthBytes = len, Kind = ErrorKind.DataCorrupted, Message = verdict.Detail ?? "данные повреждены" });
                        }
                    }
                    if ((i & 15) == 15 || i == writeLimit - 1)
                        ctx.StageProgress((double)(i + 1) / writeLimit, (i + 1) * block, writeLimit * block);
                }
                seqRead = ctx.PhaseReadMbps;
                ctx.Log(LogLevel.Info, $"фаза чтения завершена: без ошибок {Formatting.Bytes(okBytes)}, повреждено {Formatting.Bytes(corruptedBytes)}, перезаписано {Formatting.Bytes(overwrittenBytes)}, ошибки чтения {Formatting.Bytes(readErrorBytes)}; средняя скорость чтения {Formatting.Mbps(seqRead)}");

                // ================= Анализ =================
                long gcd = 0;
                foreach (var shift in shifts) gcd = Gcd(gcd, Math.Abs(shift));
                if (overwrittenBlocks > 0)
                {
                    wrap = true;
                    realBlocks = okBlocks > 0 ? okBlocks : (gcd > 0 ? gcd : 0);
                    if (gcd > 0 && shifts.All(s => s != 0)) wrapStep = gcd * block;
                    ctx.Log(LogLevel.Error, $"обнаружена циклическая перезапись адресного пространства: в {overwrittenBlocks:N0} блоках прочитано содержимое других блоков; оценка фактической ёмкости — {Formatting.Bytes((wrapStep ?? realBlocks * block))}");
                }

                // ================= Контрольный проход =================
                if (wrap && realBlocks > 0)
                {
                    ctx.Stage(StageKind.Confirming, "Контрольный проход: подтверждение циклической перезаписи");
                    ctx.BeginPhase();
                    long count = Math.Min(totalBlocks, realBlocks <= totalBlocks / 2 ? realBlocks * 2 : totalBlocks);
                    ulong salt2 = TestBlockBuilder.NewSalt();
                    ctx.Log(LogLevel.Info, $"контрольный проход: запись {Formatting.Bytes(count * block)} новыми уникальными данными и чтение — если ёмкость поддельная, запись старшей половины уничтожит младшую");

                    long confirmLimit = count;
                    int confirmStreak = 0;
                    long confirmStreakStart = 0;
                    for (long i = 0; i < count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        long offset = i * block;
                        int len = (int)Math.Min(block, capacity - offset);
                        TestBlockBuilder.Fill(buffer, len, salt2, (ulong)i);
                        var w = raw.Write(offset, buffer, len);
                        anythingWritten = true;
                        if (!w.Success)
                        {
                            if (IoErrors.IsDeviceGone(w.Win32Error)) throw new DeviceGoneException(w.Win32Error);
                            confirmStreak++;
                            if (confirmStreak == 1) confirmStreakStart = i;
                            if (confirmStreak >= FailureStreakLimit) { confirmLimit = confirmStreakStart; break; }
                        }
                        else
                        {
                            confirmStreak = 0;
                            ctx.AddWrite(len);
                        }
                        ctx.StageProgress(0.5 * (i + 1) / count, (i + 1) * block, count * block);
                    }
                    raw.Flush();
                    ctx.BeginPhase();

                    long ok2 = 0, corrupted2 = 0, readError2 = 0;
                    var shifts2 = new HashSet<long>();
                    for (long i = 0; i < confirmLimit; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        long offset = i * block;
                        int len = (int)Math.Min(block, capacity - offset);
                        var rd = raw.Read(offset, buffer, len);
                        if (!rd.Success)
                        {
                            if (IoErrors.IsDeviceGone(rd.Win32Error)) throw new DeviceGoneException(rd.Win32Error);
                            readError2++;
                            state[i] = RegionState.ReadError;
                            ctx.Map(offset, len, RegionState.ReadError);
                        }
                        else
                        {
                            ctx.AddRead(len);
                            var verdict = TestBlockBuilder.Verify(buffer, len, salt2, (ulong)i, scratch);
                            if (verdict.IsOk) { ok2++; state[i] = RegionState.Ok; ctx.Map(offset, len, RegionState.Ok); }
                            else if (verdict.State == BlockVerifyState.Overwritten)
                            {
                                shifts2.Add(verdict.ReadBackBlockIndex!.Value - i);
                                state[i] = RegionState.Overwritten;
                                ctx.Map(offset, len, RegionState.Overwritten);
                            }
                            else { corrupted2++; state[i] = RegionState.Corrupted; ctx.Map(offset, len, RegionState.Corrupted); }
                        }
                        ctx.StageProgress(0.5 + 0.5 * (i + 1) / confirmLimit, (i + 1) * block, confirmLimit * block);
                    }

                    if (ok2 == realBlocks && shifts2.Count == 1 && shifts2.All(s => s == realBlocks))
                    {
                        wrapConfirmed = true;
                        ctx.Log(LogLevel.Error, $"контрольный проход ПОДТВЕРДИЛ подделку: после записи {Formatting.Bytes(count * block)} уцелели только {Formatting.Bytes(ok2 * block)} — фактическая ёмкость {Formatting.Bytes(ok2 * block)} при заявленных {Formatting.Bytes(capacity)}");
                    }
                    else if (ok2 == confirmLimit && shifts2.Count == 0)
                    {
                        wrap = false;
                        wrapConfirmed = false;
                        ctx.Log(LogLevel.Error, "контрольный проход не подтвердил циклическую перезапись: записанные данные уцелели. Нестабильность данных без признаков поддельной ёмкости");
                    }
                    else
                    {
                        ctx.Log(LogLevel.Error, $"контрольный проход: уцелело {Formatting.Bytes(ok2 * block)} из {Formatting.Bytes(confirmLimit * block)}; оценка фактической ёмкости — {Formatting.Bytes(Math.Min(ok2, realBlocks) * block)}");
                    }
                }
            }

            long writeFailedBytes = state.LongCount(s => s == RegionState.WriteError) * block;
            long verifiedBytes = okBytes + corruptedBytes + overwrittenBytes + readErrorBytes;
            long confirmedCapacity = wrap ? realBlocks * block : okBytes;
            bool boundary = !writeProtected && writeLimit < totalBlocks;

            result.Capacity = new CapacityReport
            {
                ReportedBytes = capacity,
                VerifiedBytes = verifiedBytes,
                OkBytes = okBytes,
                CorruptedBytes = corruptedBytes,
                OverwrittenBytes = overwrittenBytes,
                ReadErrorBytes = readErrorBytes,
                WriteFailedBytes = writeFailedBytes,
                FirstErrorOffsetBytes = firstError,
                WriteFailureBoundaryBytes = boundary ? writeLimit * block : null,
                WrapDetected = wrap,
                WrapConfirmed = wrapConfirmed,
                WrapStepBytes = wrap ? wrapStep ?? realBlocks * block : null,
                ConfirmedCapacityBytes = confirmedCapacity,
                FullCoverage = writeLimit == totalBlocks,
            };
            result.VerifiedBytes = verifiedBytes;
            result.CoveragePercent = Math.Min(100.0, verifiedBytes * 100.0 / Math.Max(1, capacity));
            result.Performance = new PerformanceReport
            {
                SeqWriteMbps = seqWrite,
                SeqReadMbps = seqRead,
                CacheBypassed = true,
            };
        }
        finally
        {
            // Собственные тестовые данные в начале накопителя убираются: накопитель остаётся
            // неинициализированным (без таблицы разделов), и Windows не пытается монтировать «мусор».
            if (anythingWritten)
            {
                try
                {
                    int clear = (int)Math.Min(1024L * 1024, capacity);
                    clear -= clear % sector;
                    Array.Clear(buffer, 0, clear);
                    if (raw.Write(0, buffer, clear).Success)
                    {
                        raw.Flush();
                        ctx.Log(LogLevel.Info, "таблица разделов очищена: накопитель не инициализирован и готов к форматированию");
                    }
                }
                catch (Exception e)
                {
                    ctx.Log(LogLevel.Warning, "не удалось очистить таблицу разделов: " + e.Message);
                }
            }
        }
    }

    private static long Gcd(long a, long b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return Math.Abs(a);
    }
}
