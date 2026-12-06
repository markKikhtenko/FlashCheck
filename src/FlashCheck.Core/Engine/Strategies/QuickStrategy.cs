using System.Diagnostics;
using FlashCheck.Core.Devices;
using FlashCheck.Core.Models;
using FlashCheck.Core.TestData;

namespace FlashCheck.Core.Engine.Strategies;

/// <summary>
/// Быстрая диагностика: доступность устройства, read-only проверка файловой системы,
/// выборочные чтения, запись и чтение небольшого объёма тестовых данных в свободной области,
/// предварительная оценка производительности. Существующие файлы не изменяются.
/// </summary>
public sealed class QuickStrategy
{
    private const long TestFileIndex = 1;
    private const long RandomFileIndex = 2;

    public void Run(DiagnosticRequest request, RunContext ctx, CancellationToken ct)
    {
        var options = request.Options;
        var result = ctx.Result;
        int block = options.BlockSizeBytes;
        long declared = Math.Max(1, request.Device.ReportedCapacityBytes);
        var buffer = new byte[block];
        var scratch = new byte[block];
        ulong salt = TestBlockBuilder.NewSalt();

        long verified = 0, okBytes = 0, corruptedBytes = 0, readErrorBytes = 0, overwrittenBytes = 0;
        long? firstError = null;
        double seqWrite = 0, seqRead = 0;
        (double Iops, double AvgMs, double P99Ms) randomRead = (0, 0, 0), randomWrite = (0, 0, 0);

        var volume = request.Access.TryOpenVolume();
        IRawDevice? raw = null;
        try
        {
            long capacity = volume?.CapacityBytes ?? declared;
            int sector = Math.Max(512, volume?.SectorSize ?? request.Device.BytesPerLogicalSector);

            // ---------- 1. Файловая система без изменений ----------
            ctx.Stage(StageKind.FileSystemCheck, "Проверка файловой системы (без изменений)");
            FileSystemProbe.ScanOutcome? scan = null;
            FileSystemReport fsReport;
            if (volume is null)
            {
                ctx.Log(LogLevel.Error, "файловая система не смонтирована: носитель не читается, повреждён или не отформатирован");
                ctx.Error(new ErrorRegion { OffsetBytes = 0, LengthBytes = capacity, Kind = ErrorKind.FileSystem, Message = "файловая система не распознана" });
                ctx.Map(0, capacity, RegionState.Corrupted);
                fsReport = new FileSystemReport { Accessible = false };
            }
            else
            {
                ctx.Log(LogLevel.Info, $"том {volume.VolumeName}: ёмкость {Formatting.Bytes(capacity)}, свободно {Formatting.Bytes(volume.FreeBytes)}; изменения не вносятся");
                scan = FileSystemProbe.Scan(volume.RootPath, TimeSpan.FromSeconds(Math.Max(1, options.FileSystemScanSeconds)), ct);
                foreach (var message in scan.Errors.Take(16))
                    ctx.Error(new ErrorRegion { OffsetBytes = 0, LengthBytes = 0, Kind = ErrorKind.FileSystem, Message = message });
                fsReport = scan.Report;
                if (scan.Report.ScanTimedOut)
                    ctx.Log(LogLevel.Warning, $"обход файловой системы остановлен по времени: прочитано файлов {fsReport.FilesFound}, каталогов {fsReport.DirectoriesScanned}");
                if (scan.Errors.Count > 0)
                {
                    ctx.Log(LogLevel.Error, $"ошибок файловой системы при чтении метаданных: {scan.Errors.Count} (первая: {scan.Errors[0]})");
                }
                else
                {
                    ctx.Log(LogLevel.Info, $"прочитано записей каталогов: {fsReport.EntriesScanned}, файлов: {fsReport.FilesFound}; ошибок файловой системы не обнаружено");
                }

                raw = request.Access.TryOpenRaw(false);
                if (raw is not null)
                {
                    if (FileSystemProbe.CheckBootSector(raw, request.Device.FileSystem, out var detail) is { } bootValid)
                    {
                        fsReport = fsReport with { BootSectorValid = bootValid };
                        if (bootValid) ctx.Log(LogLevel.Info, "загрузочный сектор соответствует файловой системе");
                        else
                        {
                            ctx.Log(LogLevel.Error, detail);
                            ctx.Error(new ErrorRegion { OffsetBytes = 0, LengthBytes = sector, Kind = ErrorKind.FileSystem, Message = detail });
                        }
                    }
                }
                else
                {
                    ctx.Log(LogLevel.Info, "сырой доступ недоступен без прав администратора: загрузочный сектор и чтение по всей ёмкости не проверяются");
                }
            }
            result.FileSystem = fsReport;
            ctx.StageProgress(1, 1, 1);

            // ---------- 2. Выборочные контрольные чтения ----------
            ctx.Stage(StageKind.Reading, "Выборочные контрольные чтения");
            ctx.BeginPhase();
            if (raw is not null)
            {
                int count = Math.Max(1, options.QuickSpotReads);
                int done = 0;
                for (int i = 0; i < count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    long offset = (long)((double)i * capacity / count);
                    offset -= offset % sector;
                    int len = Math.Min(block, (int)Math.Min(block, capacity - offset));
                    len -= len % sector;
                    if (len <= 0) continue;
                    var r = raw.Read(offset, buffer, len);
                    if (!r.Success)
                    {
                        if (IoErrors.IsDeviceGone(r.Win32Error)) throw new DeviceGoneException(r.Win32Error);
                        firstError ??= offset;
                        readErrorBytes += len;
                        ctx.Error(new ErrorRegion { OffsetBytes = offset, LengthBytes = len, Kind = IoErrors.ReadErrorKind(r.Win32Error), Win32Error = r.Win32Error, Message = r.ErrorMessage ?? IoErrors.Describe(r.Win32Error) });
                        ctx.Map(offset, len, RegionState.ReadError);
                    }
                    else
                    {
                        verified += len;
                        okBytes += len;
                        ctx.AddRead(len);
                        ctx.Map(offset, len, RegionState.Ok);
                    }
                    done++;
                    ctx.StageProgress((double)(i + 1) / count, i + 1, count);
                }
                ctx.Log(LogLevel.Info, $"выполнено контрольных чтений по всей ёмкости: {done} по {Formatting.Bytes(Math.Min(block, capacity))}");
            }
            else if (scan is { LargestFiles.Count: > 0 })
            {
                var sample = new byte[256 * 1024];
                int targets = Math.Min(scan.LargestFiles.Count, Math.Max(4, options.QuickSpotReads / 2));
                int filesRead = 0;
                for (int i = 0; i < targets; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var (path, length) = scan.LargestFiles[i];
                    if (length <= 0) continue;
                    try
                    {
                        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        foreach (long start in new[] { 0L, Math.Max(0, length - sample.Length) })
                        {
                            file.Seek(start, SeekOrigin.Begin);
                            int n = StrategyHelpers.ReadExactly(file, sample, (int)Math.Min(sample.Length, length));
                            verified += n;
                            okBytes += n;
                            ctx.AddRead(n);
                        }
                        filesRead++;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        StrategyHelpers.ThrowIfGone(e);
                        int code = IoErrors.Win32Code(e);
                        if (e is UnauthorizedAccessException && code == IoErrors.AccessDenied) continue;
                        firstError ??= 0;
                        readErrorBytes += length;
                        ctx.Error(new ErrorRegion { OffsetBytes = 0, LengthBytes = length, Kind = ErrorKind.ReadError, Win32Error = code, Message = "ошибка чтения существующего файла (размер " + Formatting.Bytes(length) + "): " + IoErrors.Describe(code) });
                    }
                    ctx.StageProgress((double)(i + 1) / targets, i + 1, targets);
                }
                fsReport = fsReport with { SampledFilesRead = filesRead };
                result.FileSystem = fsReport;
                ctx.Log(LogLevel.Info, $"прочитаны начальный и конечный фрагменты {filesRead} крупнейших файлов (содержимое не анализируется и не сохраняется)");
            }
            else
            {
                ctx.Log(LogLevel.Warning, "выборочные чтения пропущены: нет ни сырого доступа, ни файлов для чтения");
            }

            // ---------- 3. Запись и проверка тестовых данных ----------
            bool writeProtected = false;
            if (volume is null)
            {
                ctx.Log(LogLevel.Warning, "тестовая запись невозможна: нет смонтированного тома");
            }
            else
            {
                long free = volume.FreeBytes;
                long testBytes = Math.Min(options.QuickTestBytes, Math.Max(0, free - options.MinFreeBytes));
                testBytes -= testBytes % sector;
                if (testBytes < (long)sector * 4)
                {
                    ctx.Log(LogLevel.Warning, "недостаточно свободного места для тестовой записи");
                    ctx.Error(new ErrorRegion { OffsetBytes = 0, LengthBytes = 0, Kind = ErrorKind.DiskFull, Message = "недостаточно свободного места для записи тестовых данных" });
                }
                else
                {
                    ctx.Stage(StageKind.Writing, $"Запись тестовых данных ({Formatting.Bytes(testBytes)})");
                    ctx.BeginPhase();
                    string path = volume.GetTestFilePath(TestFileIndex);
                    bool ioFailed = false;
                    try
                    {
                        using (var file = volume.CreateTestFile(TestFileIndex))
                        {
                            long written = 0;
                            long index = 0;
                            while (written < testBytes)
                            {
                                ct.ThrowIfCancellationRequested();
                                int len = (int)Math.Min(block, testBytes - written);
                                len -= len % sector;
                                if (len <= 0) break;
                                TestBlockBuilder.Fill(buffer, len, salt, (ulong)index);
                                file.Write(buffer, 0, len);
                                written += len;
                                index++;
                                ctx.AddWrite(len);
                                if ((index & 7) == 0) ctx.StageProgress((double)written / testBytes, written, testBytes);
                            }
                            file.Flush();
                        }
                        seqWrite = ctx.PhaseWriteMbps;
                        ctx.StageProgress(1, testBytes, testBytes);
                        ctx.Log(LogLevel.Info, $"записано тестовых данных: {Formatting.Bytes(testBytes)}; скорость записи {Formatting.Mbps(seqWrite)}");
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        StrategyHelpers.ThrowIfGone(e);
                        int code = IoErrors.Win32Code(e);
                        if (IoErrors.IsWriteProtected(code)) writeProtected = true;
                        else ioFailed = true;
                        ctx.Error(new ErrorRegion { OffsetBytes = 0, LengthBytes = testBytes, Kind = IoErrors.WriteErrorKind(code), Win32Error = code, Message = IoErrors.Describe(code) });
                        ctx.Log(IoErrors.IsDiskFull(code) ? LogLevel.Warning : LogLevel.Error,
                            IoErrors.IsWriteProtected(code) ? "устройство защищено от записи: тест записи невозможен" : "ошибка тестовой записи: " + IoErrors.Describe(code));
                    }

                    if (!writeProtected && !ioFailed)
                    {
                        ctx.Stage(StageKind.Verifying, "Чтение и проверка тестовых данных");
                        ctx.BeginPhase();
                        using var file = volume.OpenTestFile(path);
                        long read = 0;
                        while (read < testBytes)
                        {
                            ct.ThrowIfCancellationRequested();
                            int len = (int)Math.Min(block, testBytes - read);
                            len -= len % sector;
                            int n;
                            try
                            {
                                n = StrategyHelpers.ReadExactly(file, buffer, len);
                            }
                            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                            {
                                StrategyHelpers.ThrowIfGone(e);
                                firstError ??= read;
                                readErrorBytes += testBytes - read;
                                ctx.Error(new ErrorRegion { OffsetBytes = read, LengthBytes = len, Kind = ErrorKind.ReadError, Win32Error = IoErrors.Win32Code(e), Message = IoErrors.Describe(e) });
                                break;
                            }
                            if (n < len)
                            {
                                firstError ??= read;
                                readErrorBytes += len - n;
                                ctx.Error(new ErrorRegion { OffsetBytes = read, LengthBytes = len - n, Kind = ErrorKind.ReadError, Message = "тестовый файл читается не полностью" });
                                break;
                            }
                            ctx.AddRead(n);
                            verified += n;
                            var verdict = TestBlockBuilder.Verify(buffer, len, salt, (ulong)(read / block), scratch);
                            if (verdict.IsOk)
                            {
                                okBytes += n;
                            }
                            else
                            {
                                firstError ??= read;
                                if (verdict.State == BlockVerifyState.Overwritten) overwrittenBytes += n;
                                else corruptedBytes += n;
                                ctx.Error(new ErrorRegion
                                {
                                    OffsetBytes = read,
                                    LengthBytes = n,
                                    Kind = verdict.State == BlockVerifyState.Overwritten ? ErrorKind.Overwritten : ErrorKind.DataCorrupted,
                                    ReadBackBlockIndex = verdict.ReadBackBlockIndex,
                                    Message = verdict.Detail ?? "данные повреждены",
                                });
                            }
                            read += n;
                            ctx.StageProgress((double)read / testBytes, read, testBytes);
                        }
                        seqRead = ctx.PhaseReadMbps;
                        ctx.Log(LogLevel.Info, $"тестовые данные прочитаны; скорость чтения {Formatting.Mbps(seqRead)}");
                    }

                    // ---------- 4. Предварительная оценка производительности ----------
                    if (!writeProtected)
                    {
                        ctx.Stage(StageKind.Benchmark, "Предварительная оценка производительности (4K)");
                        int randomSeconds = Math.Max(1, options.QuickRandomSeconds);
                        using var rw = PrepareRandomFile(volume, RandomFileIndex, sector, options.MinFreeBytes, out long randomArea, ctx, ct);
                        if (randomArea > 0)
                        {
                            randomRead = RunRandom(rw, randomArea, options.RandomBlockBytes, randomSeconds / 2.0, write: false, ctx, ct);
                            randomWrite = RunRandom(rw, randomArea, options.RandomBlockBytes, randomSeconds / 2.0, write: true, ctx, ct);
                            ctx.Log(LogLevel.Info, $"произвольное чтение 4K: {randomRead.Iops:0} IOPS, запись 4K: {randomWrite.Iops:0} IOPS");
                        }
                        else
                        {
                            ctx.Log(LogLevel.Warning, "произвольный тест 4K пропущен: недостаточно свободного места");
                        }
                        ctx.StageProgress(1, 1, 1);
                    }
                }
            }

            result.Performance = new PerformanceReport
            {
                SeqWriteMbps = seqWrite,
                SeqReadMbps = seqRead,
                RandomReadIops = randomRead.Iops,
                RandomWriteIops = randomWrite.Iops,
                RandomReadMbps = randomRead.Iops * options.RandomBlockBytes / 1_000_000.0,
                RandomWriteMbps = randomWrite.Iops * options.RandomBlockBytes / 1_000_000.0,
                ReadLatencyAvgMs = randomRead.AvgMs,
                ReadLatencyP99Ms = randomRead.P99Ms,
                WriteLatencyAvgMs = randomWrite.AvgMs,
                WriteLatencyP99Ms = randomWrite.P99Ms,
                CacheBypassed = volume?.UsesUnbufferedIo == true || raw is not null,
            };
            result.VerifiedBytes = verified;
            result.CoveragePercent = Math.Min(100.0, verified * 100.0 / Math.Max(1, declared));
            result.Capacity = new CapacityReport
            {
                ReportedBytes = declared,
                VerifiedBytes = verified,
                OkBytes = okBytes,
                CorruptedBytes = corruptedBytes,
                OverwrittenBytes = overwrittenBytes,
                ReadErrorBytes = readErrorBytes,
                FirstErrorOffsetBytes = firstError,
                WrapDetected = overwrittenBytes > 0,
                ConfirmedCapacityBytes = okBytes,
                FullCoverage = false,
            };
        }
        finally
        {
            raw?.Dispose();
            volume?.Dispose();
        }
    }

    /// <summary>Создаёт файл для случайного теста; не превышает резерв свободного места и переживает его исчерпание.</summary>
    private static Stream PrepareRandomFile(ITestFileVolume volume, long index, int sector, long minFree, out long area, RunContext ctx, CancellationToken ct)
    {
        const long target = 64L * 1024 * 1024;
        long size = Math.Min(target, Math.Max(0, volume.FreeBytes - Math.Max(minFree, volume.SectorSize * 16)));
        size -= size % sector;
        if (size < 4L * 1024 * 1024)
        {
            area = 0;
            ctx.Log(LogLevel.Warning, "произвольный тест 4K пропущен: недостаточно свободного места");
            return Stream.Null;
        }
        try
        {
            var stream = volume.CreateTestFile(index);
            var chunk = new byte[256 * 1024];
            long written = 0;
            try
            {
                while (written < size)
                {
                    ct.ThrowIfCancellationRequested();
                    int n = (int)Math.Min(chunk.Length, size - written);
                    TestData.Xoshiro256.Fill(chunk.AsSpan(0, n), 0x52414E44ul);
                    try
                    {
                        stream.Write(chunk, 0, n);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        StrategyHelpers.ThrowIfGone(e);
                        break; // место кончилось — тестируем то, что успели записать
                    }
                    written += n;
                }
                stream.Flush();
                stream.Seek(0, SeekOrigin.Begin);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
            area = written - written % sector;
            if (area <= 0)
            {
                stream.Dispose();
                ctx.Log(LogLevel.Warning, "произвольный тест 4K пропущен: недостаточно свободного места");
                return Stream.Null;
            }
            return stream;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StrategyHelpers.ThrowIfGone(e);
            area = 0;
            ctx.Log(LogLevel.Warning, "произвольный тест 4K пропущен: " + IoErrors.Describe(e));
            return Stream.Null;
        }
    }

    private static (double Iops, double AvgMs, double P99Ms) RunRandom(
        Stream stream, long area, int blockSize, double seconds, bool write, RunContext ctx, CancellationToken ct)
    {
        var latencies = new List<double>(100_000);
        var data = new byte[blockSize];
        ulong state = 0x9E3779B97F4A7C15ul;
        long slots = Math.Max(1, (area - blockSize) / blockSize + 1);
        long ops = 0;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            ct.ThrowIfCancellationRequested();
            state ^= state << 13; state ^= state >> 7; state ^= state << 17;
            long position = (long)(state % (ulong)slots) * blockSize;
            double started = sw.Elapsed.TotalMilliseconds;
            try
            {
                stream.Seek(position, SeekOrigin.Begin);
                if (write)
                {
                    stream.Write(data, 0, blockSize);
                }
                else if (StrategyHelpers.ReadExactly(stream, data, blockSize) < blockSize)
                {
                    throw new IoFlashException("неполное чтение тестового файла", 38);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                StrategyHelpers.ThrowIfGone(e);
                int code = IoErrors.Win32Code(e);
                if (!IoErrors.IsDiskFull(code))
                {
                    ctx.Error(new ErrorRegion { OffsetBytes = position, LengthBytes = blockSize, Kind = write ? IoErrors.WriteErrorKind(code) : IoErrors.ReadErrorKind(code), Win32Error = code, Message = IoErrors.Describe(code) });
                }
                break;
            }
            latencies.Add(sw.Elapsed.TotalMilliseconds - started);
            if (write) ctx.AddWrite(blockSize); else ctx.AddRead(blockSize);
            ops++;
        }
        double elapsed = Math.Max(0.001, sw.Elapsed.TotalSeconds);
        latencies.Sort();
        double avg = latencies.Count > 0 ? latencies.Average() : 0;
        double p99 = latencies.Count > 0 ? latencies[(int)Math.Min(latencies.Count - 1, latencies.Count * 0.99)] : 0;
        return (ops / elapsed, avg, p99);
    }
}
