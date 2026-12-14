using System.Diagnostics;
using FlashCheck.Core.Devices;
using FlashCheck.Core.Health;
using FlashCheck.Core.Models;
using FlashCheck.Core.Safety;
using FlashCheck.Core.TestData;

namespace FlashCheck.Core.Engine.Strategies;

/// <summary>
/// Тест производительности: последовательная запись и чтение, случайное чтение/запись 4K,
/// IOPS и задержки, стабильность скорости при длительной записи. Работает через один
/// собственный тестовый файл ограниченного размера; ввод-вывод выполняется в обход кэша ОС,
/// когда это позволяет файловая система, поэтому результаты не отражают скорость оперативной памяти.
/// </summary>
public sealed class BenchmarkStrategy
{
    private const long BenchFileIndex = 3;

    public void Run(DiagnosticRequest request, RunContext ctx, CancellationToken ct)
    {
        var options = request.Options;
        var result = ctx.Result;
        var volume = request.Access.TryOpenVolume()
            ?? throw new SafetyViolationException(["нет смонтированного тома: тест производительности выполняется через файловую систему"]);
        using var _ = volume;

        int sector = Math.Max(512, volume.SectorSize);
        int block = StrategyHelpers.BlockFor(options, sector);
        int randomBlock = Math.Max(sector, options.RandomBlockBytes / sector * sector);
        long capacity = volume.CapacityBytes;
        long free = volume.FreeBytes;
        long area = Math.Min(options.BenchmarkAreaBytes, Math.Max(0, free - options.MinFreeBytes));
        area -= area % block;
        if (area < (long)block * 8)
        {
            ctx.Log(LogLevel.Warning, "недостаточно свободного места для теста производительности");
            ctx.Error(new ErrorRegion { OffsetBytes = 0, LengthBytes = 0, Kind = ErrorKind.DiskFull, Message = "для теста производительности нужно хотя бы " + Formatting.Bytes((long)block * 8) + " свободного места" });
            result.Capacity = new CapacityReport { ReportedBytes = capacity, LimitedByFreeSpace = true };
            return;
        }

        int seqWriteSeconds = Math.Max(1, options.SeqWriteSeconds);
        int stabilitySeconds = Math.Max(0, options.StabilitySeconds);
        int seqReadSeconds = Math.Max(1, options.SeqReadSeconds);
        int randomSeconds = Math.Max(1, options.RandomSeconds);
        int writeSeconds = seqWriteSeconds + stabilitySeconds;
        int readTotalSeconds = randomSeconds * 2 + seqReadSeconds;

        ctx.Log(LogLevel.Info, $"том {volume.VolumeName}: ёмкость {Formatting.Bytes(capacity)}, свободно {Formatting.Bytes(free)}; площадь теста — до {Formatting.Bytes(area)}; ввод-вывод {(volume.UsesUnbufferedIo ? "выполняется в обход кэша операционной системы" : "идёт через кэш операционной системы: результаты чтения могут быть завышены")}");

        var data = new byte[block];
        Xoshiro256.Fill(data, 0x42454E431ul);
        string path = volume.GetTestFilePath(BenchFileIndex);
        int ioErrors = 0;

        // ================= Последовательная запись + стабильность =================
        ctx.Stage(StageKind.Writing, stabilitySeconds > 0
            ? $"Последовательная запись ({seqWriteSeconds} с) и стабильность при длительной записи ({stabilitySeconds} с)"
            : $"Последовательная запись ({seqWriteSeconds} с)");
        ctx.BeginPhase();
        double writeStart = ctx.ElapsedSeconds;
        long extent = 0;
        double seqWrite = 0, sustained = 0;

        using (var file = volume.CreateTestFile(BenchFileIndex))
        {
            var sw = Stopwatch.StartNew();
            long written = 0;
            bool boundary = stabilitySeconds == 0;
            while (sw.Elapsed.TotalSeconds < writeSeconds)
            {
                ct.ThrowIfCancellationRequested();
                if (written >= area)
                {
                    file.Seek(0, SeekOrigin.Begin);
                    written = 0;
                }
                try
                {
                    file.Write(data, 0, block);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    StrategyHelpers.ThrowIfGone(e);
                    int code = IoErrors.Win32Code(e);
                    ioErrors++;
                    ctx.Error(new ErrorRegion { OffsetBytes = written, LengthBytes = block, Kind = IoErrors.WriteErrorKind(code), Win32Error = code, Message = IoErrors.Describe(code) });
                    ctx.Log(LogLevel.Error, "ошибка записи: " + IoErrors.Describe(code));
                    break;
                }
                written += block;
                extent = Math.Max(extent, written);
                ctx.AddWrite(block);
                if (!boundary && sw.Elapsed.TotalSeconds >= seqWriteSeconds)
                {
                    seqWrite = ctx.PhaseWriteMbps;
                    ctx.BeginPhase();
                    boundary = true;
                }
                ctx.StageProgress(sw.Elapsed.TotalSeconds / writeSeconds, (long)(sw.Elapsed.TotalSeconds * 1000), writeSeconds * 1000L);
            }
            if (stabilitySeconds == 0) seqWrite = ctx.PhaseWriteMbps;
            else sustained = ctx.PhaseWriteMbps;
            file.Flush();
        }

        var timeline = result.SpeedSamples.Where(s => s.TimeSeconds >= writeStart).Select(s => s.WriteMbps).ToList();
        var stability = StabilityAnalyzer.Analyze(timeline, options.StabilityDropRatio);
        int writeSpeedDrops = stability.Drops;
        // На сильно загруженной системе точки временного ряда могут усреднить границу
        // быстрого кэша. Сравнение средних фаз сохраняет обнаружение устойчивого падения.
        if (stabilitySeconds > 0 && writeSpeedDrops == 0 && seqWrite > 0 && sustained > 0 &&
            sustained < seqWrite * options.StabilityDropRatio)
        {
            writeSpeedDrops = 1;
        }
        ctx.Log(LogLevel.Info, stabilitySeconds > 0
            ? $"последовательная запись {Formatting.Mbps(seqWrite)}; устойчивая скорость при длительной записи {Formatting.Mbps(sustained)}; разброс {Formatting.Mbps(stability.MinMbps)}–{Formatting.Mbps(stability.MaxMbps)}; существенных падений: {writeSpeedDrops}"
            : $"последовательная запись {Formatting.Mbps(seqWrite)}; разброс {Formatting.Mbps(stability.MinMbps)}–{Formatting.Mbps(stability.MaxMbps)}");

        var random = new byte[randomBlock];
        Xoshiro256.Fill(random, 0x344B52414Eul);
        IRawDevice? raw = null;
        try
        {
            using var file = volume.OpenTestFile(path, readWrite: true);
            raw = request.Access.TryOpenRaw(false);

            // ================= Случайная запись 4K =================
            ctx.Stage(StageKind.Benchmark, "Случайная запись 4K");
            var write = RandomViaStream(file, extent, random, randomSeconds, write: true, ctx, ref ioErrors, ct,
                f => ctx.StageProgress(f * randomSeconds / readTotalSeconds, (long)(f * randomSeconds * 1000), readTotalSeconds * 1000L));

            // ================= Последовательное чтение =================
            ctx.Stage(StageKind.Benchmark, raw is not null ? "Последовательное чтение (напрямую с устройства)" : "Последовательное чтение");
            double offsetSeconds = randomSeconds;
            double seqRead = raw is not null
                ? SequentialRawRead(raw, block, data, seqReadSeconds, ctx, ref ioErrors, ct,
                    f => ctx.StageProgress((offsetSeconds + f * seqReadSeconds) / readTotalSeconds, (long)((offsetSeconds + f * seqReadSeconds) * 1000), readTotalSeconds * 1000L))
                : SequentialFileRead(file, extent, block, data, seqReadSeconds, ctx, ref ioErrors, ct,
                    f => ctx.StageProgress((offsetSeconds + f * seqReadSeconds) / readTotalSeconds, (long)((offsetSeconds + f * seqReadSeconds) * 1000), readTotalSeconds * 1000L));
            offsetSeconds += seqReadSeconds;

            // ================= Случайное чтение 4K =================
            ctx.Stage(StageKind.Benchmark, raw is not null ? "Случайное чтение 4K (напрямую с устройства)" : "Случайное чтение 4K");
            double startOffset = offsetSeconds;
            var read = raw is not null
                ? RandomViaRaw(raw, random, randomSeconds, ctx, ref ioErrors, ct,
                    f => ctx.StageProgress((startOffset + f * randomSeconds) / readTotalSeconds, (long)((startOffset + f * randomSeconds) * 1000), readTotalSeconds * 1000L))
                : RandomViaStream(file, extent, random, randomSeconds, write: false, ctx, ref ioErrors, ct,
                    f => ctx.StageProgress((startOffset + f * randomSeconds) / readTotalSeconds, (long)((startOffset + f * randomSeconds) * 1000), readTotalSeconds * 1000L));
            ctx.StageProgress(1, readTotalSeconds * 1000L, readTotalSeconds * 1000L);

            result.Performance = new PerformanceReport
            {
                SeqWriteMbps = seqWrite,
                SeqReadMbps = seqRead,
                SustainedWriteMbps = stabilitySeconds > 0 ? sustained : seqWrite,
                RandomReadIops = read.Iops,
                RandomWriteIops = write.Iops,
                RandomReadMbps = read.Iops * randomBlock / 1_000_000.0,
                RandomWriteMbps = write.Iops * randomBlock / 1_000_000.0,
                ReadLatencyAvgMs = read.AverageMs,
                ReadLatencyP99Ms = read.P99Ms,
                WriteLatencyAvgMs = write.AverageMs,
                WriteLatencyP99Ms = write.P99Ms,
                MinWriteMbps = stability.MinMbps,
                MaxWriteMbps = stability.MaxMbps,
                WriteSpeedDrops = writeSpeedDrops,
                IoErrorCount = ioErrors,
                CacheBypassed = raw is not null || volume.UsesUnbufferedIo,
            };
            result.VerifiedBytes = extent;
            result.CoveragePercent = Math.Min(100.0, extent * 100.0 / Math.Max(1, capacity));
            result.Capacity = new CapacityReport
            {
                ReportedBytes = capacity,
                VerifiedBytes = extent,
                OkBytes = ioErrors == 0 ? extent : 0,
                ConfirmedCapacityBytes = extent,
                FullCoverage = false,
                LimitedByFreeSpace = true,
            };
            ctx.Log(LogLevel.Info, $"итог: запись {Formatting.Mbps(seqWrite)}, чтение {Formatting.Mbps(seqRead)}, случайное чтение 4K {read.Iops:0} IOPS, случайная запись 4K {write.Iops:0} IOPS; ошибок ввода-вывода: {ioErrors}");
        }
        finally
        {
            raw?.Dispose();
        }
    }

    private readonly record struct RandomStats(double Iops, double AverageMs, double P99Ms);

    /// <summary>Базовая скорость статистики за время (общий таймер фазы).</summary>
    private static RandomStats Finish(List<double> latencies, long ops, double elapsedSeconds)
    {
        double elapsed = Math.Max(0.001, elapsedSeconds);
        latencies.Sort();
        return new RandomStats(
            ops / elapsed,
            latencies.Count > 0 ? latencies.Average() : 0,
            latencies.Count > 0 ? latencies[Math.Min(latencies.Count - 1, (int)(latencies.Count * 0.99))] : 0);
    }

    private static RandomStats RandomViaStream(Stream file, long area, byte[] data, int seconds, bool write,
        RunContext ctx, ref int ioErrors, CancellationToken ct, Action<double> progress)
    {
        var latencies = new List<double>(200_000);
        ulong state = 0x9E3779B97F4A7C15ul ^ (ulong)Environment.TickCount64;
        long slots = Math.Max(1, (area - data.Length) / data.Length + 1);
        long ops = 0;
        var sw = Stopwatch.StartNew();
        bool lastProgress = false;
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            ct.ThrowIfCancellationRequested();
            state ^= state << 13; state ^= state >> 7; state ^= state << 17;
            long position = (long)(state % (ulong)slots) * data.Length;
            double started = sw.Elapsed.TotalMilliseconds;
            try
            {
                file.Seek(position, SeekOrigin.Begin);
                if (write) file.Write(data, 0, data.Length);
                else if (StrategyHelpers.ReadExactly(file, data, data.Length) < data.Length)
                    throw new IoFlashException("неполное чтение тестового файла", 38);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                StrategyHelpers.ThrowIfGone(e);
                int code = IoErrors.Win32Code(e);
                if (!IoErrors.IsDiskFull(code))
                {
                    ioErrors++;
                    ctx.Error(new ErrorRegion { OffsetBytes = position, LengthBytes = data.Length, Kind = write ? IoErrors.WriteErrorKind(code) : IoErrors.ReadErrorKind(code), Win32Error = code, Message = IoErrors.Describe(code) });
                }
                break;
            }
            latencies.Add(sw.Elapsed.TotalMilliseconds - started);
            if (write) ctx.AddWrite(data.Length); else ctx.AddRead(data.Length);
            ops++;
            progress(sw.Elapsed.TotalSeconds / seconds);
            lastProgress = true;
        }
        if (lastProgress) progress(1);
        return Finish(latencies, ops, sw.Elapsed.TotalSeconds);
    }

    private static RandomStats RandomViaRaw(IRawDevice raw, byte[] data, int seconds,
        RunContext ctx, ref int ioErrors, CancellationToken ct, Action<double> progress)
    {
        var latencies = new List<double>(200_000);
        ulong state = 0xD1B54A32D192ED03ul ^ (ulong)Environment.TickCount64;
        long slots = Math.Max(1, (raw.CapacityBytes - data.Length) / data.Length + 1);
        long ops = 0;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            ct.ThrowIfCancellationRequested();
            state ^= state << 13; state ^= state >> 7; state ^= state << 17;
            long position = (long)(state % (ulong)slots) * data.Length;
            double started = sw.Elapsed.TotalMilliseconds;
            var r = raw.Read(position, data, data.Length);
            if (!r.Success)
            {
                if (IoErrors.IsDeviceGone(r.Win32Error)) throw new DeviceGoneException(r.Win32Error);
                ioErrors++;
                ctx.Error(new ErrorRegion { OffsetBytes = position, LengthBytes = data.Length, Kind = IoErrors.ReadErrorKind(r.Win32Error), Win32Error = r.Win32Error, Message = r.ErrorMessage ?? IoErrors.Describe(r.Win32Error) });
                break;
            }
            latencies.Add(sw.Elapsed.TotalMilliseconds - started);
            ctx.AddRead(data.Length);
            ops++;
            progress(sw.Elapsed.TotalSeconds / seconds);
        }
        progress(1);
        return Finish(latencies, ops, sw.Elapsed.TotalSeconds);
    }

    private static double SequentialRawRead(IRawDevice raw, int block, byte[] data, int seconds,
        RunContext ctx, ref int ioErrors, CancellationToken ct, Action<double> progress)
    {
        long capacity = raw.CapacityBytes;
        long offset = 0;
        long bytes = 0;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            ct.ThrowIfCancellationRequested();
            if (offset + block > capacity) offset = 0;
            var r = raw.Read(offset, data, block);
            if (!r.Success)
            {
                if (IoErrors.IsDeviceGone(r.Win32Error)) throw new DeviceGoneException(r.Win32Error);
                ioErrors++;
                ctx.Error(new ErrorRegion { OffsetBytes = offset, LengthBytes = block, Kind = IoErrors.ReadErrorKind(r.Win32Error), Win32Error = r.Win32Error, Message = r.ErrorMessage ?? IoErrors.Describe(r.Win32Error) });
                break;
            }
            offset += block;
            bytes += block;
            ctx.AddRead(block);
            progress(sw.Elapsed.TotalSeconds / seconds);
        }
        progress(1);
        return bytes / Math.Max(0.001, sw.Elapsed.TotalSeconds) / 1_000_000.0;
    }

    private static double SequentialFileRead(Stream file, long extent, int block, byte[] data, int seconds,
        RunContext ctx, ref int ioErrors, CancellationToken ct, Action<double> progress)
    {
        long offset = 0;
        long bytes = 0;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            ct.ThrowIfCancellationRequested();
            if (offset + block > extent)
            {
                file.Seek(0, SeekOrigin.Begin);
                offset = 0;
            }
            try
            {
                if (StrategyHelpers.ReadExactly(file, data, block) < block)
                    throw new IoFlashException("неполное чтение тестового файла", 38);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                StrategyHelpers.ThrowIfGone(e);
                ioErrors++;
                int code = IoErrors.Win32Code(e);
                ctx.Error(new ErrorRegion { OffsetBytes = offset, LengthBytes = block, Kind = IoErrors.ReadErrorKind(code), Win32Error = code, Message = IoErrors.Describe(code) });
                break;
            }
            offset += block;
            bytes += block;
            ctx.AddRead(block);
            progress(sw.Elapsed.TotalSeconds / seconds);
        }
        progress(1);
        return bytes / Math.Max(0.001, sw.Elapsed.TotalSeconds) / 1_000_000.0;
    }
}
