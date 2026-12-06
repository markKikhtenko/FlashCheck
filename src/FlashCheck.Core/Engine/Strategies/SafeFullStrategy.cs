using FlashCheck.Core.Devices;
using FlashCheck.Core.Models;
using FlashCheck.Core.Safety;
using FlashCheck.Core.TestData;

namespace FlashCheck.Core.Engine.Strategies;

/// <summary>
/// Полная безопасная диагностика: заполнение всего свободного пространства тома уникальными
/// тестовыми файлами, затем чтение и побайтовая проверка. Существующие файлы не затрагиваются;
/// тестовые файлы удаляются по завершении. Процент фактически проверенной ёмкости фиксируется явно.
/// </summary>
public sealed class SafeFullStrategy
{
    public void Run(DiagnosticRequest request, RunContext ctx, CancellationToken ct)
    {
        var options = request.Options;
        var result = ctx.Result;
        var volume = request.Access.TryOpenVolume()
            ?? throw new SafetyViolationException(["нет смонтированного тома: безопасная проверка выполняется через файловую систему"]);
        using var _ = volume;

        int sector = Math.Max(512, volume.SectorSize);
        int block = StrategyHelpers.BlockFor(options, sector);
        long capacity = volume.CapacityBytes;
        long freeAtStart = volume.FreeBytes;
        var buffer = new byte[block];
        var scratch = new byte[block];
        ulong salt = TestBlockBuilder.NewSalt();

        ctx.Log(LogLevel.Info, $"том {volume.VolumeName}: ёмкость {Formatting.Bytes(capacity)}, свободно {Formatting.Bytes(freeAtStart)}; запись только собственных тестовых файлов, существующие данные не изменяются");
        if (freeAtStart - options.MinFreeBytes < (long)sector * 4)
        {
            ctx.Log(LogLevel.Warning, "свободного места слишком мало для проверки");
            ctx.Error(new ErrorRegion { OffsetBytes = 0, LengthBytes = 0, Kind = ErrorKind.DiskFull, Message = "на томе недостаточно свободного места для тестовых файлов" });
            result.Capacity = new CapacityReport { ReportedBytes = capacity, LimitedByFreeSpace = true };
            return;
        }

        // ---------- Запись ----------
        ctx.Stage(StageKind.Writing, "Заполнение свободного места тестовыми файлами");
        ctx.BeginPhase();
        long planTarget = Math.Max(freeAtStart - options.MinFreeBytes, 1);
        var files = new List<(string Path, long Bytes, long FirstBlock)>();
        long blockCounter = 0, writtenBytes = 0, fileIndex = 0;
        int consecutiveFailures = 0;
        bool diskFull = false, writeProtected = false, writeBroken = false;

        while (!diskFull && !writeProtected && !writeBroken)
        {
            ct.ThrowIfCancellationRequested();
            if (volume.FreeBytes - options.MinFreeBytes < sector) break;

            long firstBlock = blockCounter;
            long fileBytes = 0;
            bool failed = false;
            string path = volume.GetTestFilePath(fileIndex);
            try
            {
                using var file = volume.CreateTestFile(fileIndex);
                while (fileBytes < options.MaxTestFileBytes)
                {
                    long available = volume.FreeBytes - options.MinFreeBytes;
                    int len = (int)Math.Min(block, available);
                    len -= len % sector;
                    if (len <= 0) break;
                    ct.ThrowIfCancellationRequested();
                    TestBlockBuilder.Fill(buffer, len, salt, (ulong)blockCounter);
                    file.Write(buffer, 0, len);
                    fileBytes += len;
                    writtenBytes += len;
                    blockCounter++;
                    ctx.AddWrite(len);
                    if (blockCounter % 8 == 0)
                        ctx.StageProgress(Math.Min(1.0, writtenBytes / (double)planTarget), writtenBytes, planTarget);
                }
                file.Flush();
                consecutiveFailures = 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                StrategyHelpers.ThrowIfGone(e);
                int code = IoErrors.Win32Code(e);
                if (IoErrors.IsDiskFull(code))
                {
                    diskFull = true;
                }
                else if (IoErrors.IsWriteProtected(code))
                {
                    writeProtected = true;
                    ctx.Error(new ErrorRegion { OffsetBytes = firstBlock * block, LengthBytes = capacity - firstBlock * block, Kind = ErrorKind.WriteProtect, Win32Error = code, Message = IoErrors.Describe(code) });
                    ctx.Log(LogLevel.Warning, "устройство защищено от записи: фаза записи остановлена");
                }
                else
                {
                    failed = true;
                    consecutiveFailures++;
                    ctx.Error(new ErrorRegion
                    {
                        OffsetBytes = firstBlock * block + fileBytes,
                        LengthBytes = block,
                        Kind = IoErrors.WriteErrorKind(code),
                        Win32Error = code,
                        Message = IoErrors.Describe(code),
                    });
                    ctx.Log(LogLevel.Error, $"ошибка записи тестового файла №{fileIndex + 1} после {Formatting.Bytes(fileBytes)}: {IoErrors.Describe(code)}");
                    if (consecutiveFailures >= 8)
                    {
                        writeBroken = true;
                        ctx.Log(LogLevel.Error, "запись систематически не удаляется: фаза записи остановлена");
                    }
                }
            }
            if (fileBytes > 0 || failed) files.Add((path, fileBytes, firstBlock));
            fileIndex++;
        }

        double seqWrite = ctx.PhaseWriteMbps;
        ctx.StageProgress(1, writtenBytes, planTarget);
        ctx.Log(LogLevel.Info, diskFull
            ? $"свободное место заполнено: записано {Formatting.Bytes(writtenBytes)} в {files.Count} файлов; скорость записи {Formatting.Mbps(seqWrite)}"
            : $"фаза записи завершена: {Formatting.Bytes(writtenBytes)} в {files.Count} файлов; скорость записи {Formatting.Mbps(seqWrite)}");

        if (writtenBytes == 0)
        {
            result.Capacity = new CapacityReport { ReportedBytes = capacity, LimitedByFreeSpace = true };
            return;
        }

        // ---------- Чтение и проверка ----------
        ctx.Stage(StageKind.Verifying, $"Проверка записанных данных ({Formatting.Bytes(writtenBytes)})");
        ctx.BeginPhase();
        long okBytes = 0, corruptedBytes = 0, overwrittenBytes = 0, readErrorBytes = 0, readBytes = 0;
        long? firstError = null;
        var shifts = new HashSet<long>();

        foreach (var (path, fileBytes, firstBlock) in files)
        {
            if (fileBytes == 0) continue;
            ct.ThrowIfCancellationRequested();
            try
            {
                using var file = volume.OpenTestFile(path);
                long handled = 0;
                while (handled < fileBytes)
                {
                    ct.ThrowIfCancellationRequested();
                    int len = (int)Math.Min(block, fileBytes - handled);
                    len -= len % sector;
                    long sequenceOffset = firstBlock * block + handled;
                    long expectedIndex = firstBlock + handled / block;
                    int n;
                    try
                    {
                        n = StrategyHelpers.ReadExactly(file, buffer, len);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        StrategyHelpers.ThrowIfGone(e);
                        firstError ??= sequenceOffset;
                        readErrorBytes += fileBytes - handled;
                        ctx.Error(new ErrorRegion { OffsetBytes = sequenceOffset, LengthBytes = fileBytes - handled, Kind = ErrorKind.ReadError, Win32Error = IoErrors.Win32Code(e), Message = IoErrors.Describe(e) });
                        ctx.Map(sequenceOffset, fileBytes - handled, RegionState.ReadError);
                        break;
                    }
                    if (n < len)
                    {
                        firstError ??= sequenceOffset;
                        readErrorBytes += fileBytes - handled;
                        ctx.Error(new ErrorRegion { OffsetBytes = sequenceOffset, LengthBytes = fileBytes - handled, Kind = ErrorKind.ReadError, Message = "тестовый файл читается не полностью: возможно, повреждена файловая система" });
                        ctx.Map(sequenceOffset, fileBytes - handled, RegionState.ReadError);
                        break;
                    }
                    ctx.AddRead(n);
                    readBytes += n;
                    var verdict = TestBlockBuilder.Verify(buffer, len, salt, (ulong)expectedIndex, scratch);
                    if (verdict.IsOk)
                    {
                        okBytes += n;
                        ctx.Map(sequenceOffset, n, RegionState.Ok);
                    }
                    else if (verdict.State == BlockVerifyState.Overwritten)
                    {
                        overwrittenBytes += n;
                        firstError ??= sequenceOffset;
                        shifts.Add(verdict.ReadBackBlockIndex!.Value - expectedIndex);
                        ctx.Error(new ErrorRegion { OffsetBytes = sequenceOffset, LengthBytes = n, Kind = ErrorKind.Overwritten, ReadBackBlockIndex = verdict.ReadBackBlockIndex, Message = verdict.Detail ?? "данные повреждены" });
                        ctx.Map(sequenceOffset, n, RegionState.Overwritten);
                    }
                    else
                    {
                        corruptedBytes += n;
                        firstError ??= sequenceOffset;
                        ctx.Error(new ErrorRegion { OffsetBytes = sequenceOffset, LengthBytes = n, Kind = ErrorKind.DataCorrupted, Message = verdict.Detail ?? "данные повреждены" });
                        ctx.Map(sequenceOffset, n, RegionState.Corrupted);
                    }
                    handled += n;
                    if (handled % (block * 8) == 0)
                        ctx.StageProgress(readBytes / (double)writtenBytes, readBytes, writtenBytes);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                StrategyHelpers.ThrowIfGone(e);
                firstError ??= firstBlock * block;
                readErrorBytes += fileBytes;
                ctx.Error(new ErrorRegion { OffsetBytes = firstBlock * block, LengthBytes = fileBytes, Kind = ErrorKind.ReadError, Win32Error = IoErrors.Win32Code(e), Message = "тестовый файл не открывается: " + IoErrors.Describe(e) });
            }
        }

        double seqRead = ctx.PhaseReadMbps;
        ctx.StageProgress(1, writtenBytes, writtenBytes);

        // ---------- Анализ ----------
        bool wrap = overwrittenBytes > 0;
        long? step = null;
        if (wrap)
        {
            long gcd = 0;
            foreach (var shift in shifts) gcd = Gcd(gcd, Math.Abs(shift));
            if (gcd > 0 && shifts.All(s => s != 0)) step = gcd * block;
            ctx.Log(LogLevel.Error, "обнаружена циклическая перезапись: в тестовых файлах прочитано содержимое других блоков того же сеанса — признак поддельной ёмкости");
        }

        long verified = okBytes + corruptedBytes + overwrittenBytes + readErrorBytes;
        result.Capacity = new CapacityReport
        {
            ReportedBytes = capacity,
            VerifiedBytes = verified,
            OkBytes = okBytes,
            CorruptedBytes = corruptedBytes,
            OverwrittenBytes = overwrittenBytes,
            ReadErrorBytes = readErrorBytes,
            FirstErrorOffsetBytes = firstError,
            WrapDetected = wrap,
            WrapStepBytes = step,
            ConfirmedCapacityBytes = step is { } s ? Math.Min(s, okBytes) : okBytes,
            FullCoverage = false,
            LimitedByFreeSpace = true,
        };
        result.VerifiedBytes = verified;
        result.CoveragePercent = Math.Min(100.0, verified * 100.0 / Math.Max(1, capacity));
        result.Performance = new PerformanceReport
        {
            SeqWriteMbps = seqWrite,
            SeqReadMbps = seqRead,
            CacheBypassed = volume.UsesUnbufferedIo,
        };
        ctx.Log(LogLevel.Info, $"проверено {Formatting.Bytes(verified)} — {result.CoveragePercent:0.#} % заявленной ёмкости (свободное пространство); ошибок целостности: {Formatting.Bytes(corruptedBytes)}, ошибок чтения: {Formatting.Bytes(readErrorBytes)}, перезапись: {Formatting.Bytes(overwrittenBytes)}; скорость чтения {Formatting.Mbps(seqRead)}");
    }

    private static long Gcd(long a, long b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return Math.Abs(a);
    }
}
