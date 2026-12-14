using FlashCheck.Core.Devices;
using FlashCheck.Core.Engine;
using FlashCheck.Core.Engine.Strategies;
using FlashCheck.Core.Health;
using FlashCheck.Core.Models;
using Xunit;

namespace FlashCheck.Core.Tests;

/// <summary>
/// Сценарий «исправный накопитель» и связанная с ним производительность на эмуляторе.
/// Общие проверки всех четырёх режимов на заведомо исправном устройстве.
/// </summary>
public class HealthyDeviceTests
{
    private static EmulatedBlockDevice NewHealthy(long capacity = 64 * TestFactory.MiB) => new(capacity);

    [Fact]
    public void DestructiveFull_CleanDevice_PassWithFullCoverage()
    {
        using var access = new EmulatedDeviceAccess(NewHealthy());
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.DestructiveFull));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.DestructiveFull), ctx, CancellationToken.None);

        Assert.Equal(Termination.Completed, result.Termination);
        Assert.Equal(VerdictStatus.Pass, result.Verdict);
        Assert.True(result.Capacity.FullCoverage);
        Assert.Equal(0, result.ErrorCount);
        Assert.Empty(result.Errors);
        Assert.Equal(64 * TestFactory.MiB, result.Capacity.ConfirmedCapacityBytes);
        Assert.True(result.CoveragePercent >= 99.9);
        Assert.True(result.IdentityReVerified);
        Assert.True(result.Performance.SeqWriteMbps > 0);
        Assert.True(result.Performance.SeqReadMbps > 0);
        Assert.Contains(result.Log, l => l.Message.Contains("подтверждённая ёмкость", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SafeFull_CleanVolume_PassAndFilesRemoved()
    {
        const long capacity = 64 * TestFactory.MiB;
        using var device = NewHealthy(capacity);
        using var volume = new EmulatedBlockVolume(device, usedByOtherBytes: 16 * TestFactory.MiB);
        using var access = new EmulatedDeviceAccess(device, volume);
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.SafeFull));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.SafeFull), ctx, CancellationToken.None);

        Assert.Equal(VerdictStatus.Pass, result.Verdict);
        Assert.Equal(0, result.ErrorCount);
        // Записано всё свободное место (48 МиБ) и проверено.
        Assert.True(result.VerifiedBytes >= 46 * TestFactory.MiB);
        Assert.True(result.CoveragePercent > 70);
        Assert.True(result.Capacity.LimitedByFreeSpace);
        Assert.Empty(volume.EnumerateTestFiles());
    }

    [Fact]
    public void Quick_CleanVolume_PassWithLimitedCoverage()
    {
        const long capacity = 64 * TestFactory.MiB;
        using var device = NewHealthy(capacity);
        using var volume = new EmulatedBlockVolume(device, usedByOtherBytes: 16 * TestFactory.MiB);
        using var access = new EmulatedDeviceAccess(device, volume);
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.Quick));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.Quick), ctx, CancellationToken.None);

        Assert.Equal(VerdictStatus.Pass, result.Verdict);
        Assert.Equal(0, result.ErrorCount);
        Assert.True(result.Performance.HasAnyMeasurement);
        Assert.True(result.CoveragePercent < 50);
        Assert.Empty(volume.EnumerateTestFiles());
        Assert.Contains(result.VerdictReasons, r => r.Contains("полная проверка"));
    }

    [Fact]
    public void Benchmark_CleanDevice_AllMetricsPresent()
    {
        const long capacity = 96 * TestFactory.MiB;
        using var device = NewHealthy(capacity);
        using var volume = new EmulatedBlockVolume(device);
        using var access = new EmulatedDeviceAccess(device, volume);
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.Benchmark));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.Benchmark), ctx, CancellationToken.None);

        Assert.Equal(VerdictStatus.Pass, result.Verdict);
        var perf = result.Performance;
        Assert.True(perf.SeqWriteMbps > 0);
        Assert.True(perf.SeqReadMbps > 0);
        Assert.True(perf.SustainedWriteMbps > 0);
        Assert.True(perf.RandomReadIops > 0);
        Assert.True(perf.RandomWriteIops > 0);
        Assert.Equal(0, perf.WriteSpeedDrops);
        Assert.Equal(0, perf.IoErrorCount);
        Assert.True(perf.CacheBypassed);
        Assert.True(perf.ReadLatencyP99Ms >= perf.ReadLatencyAvgMs);
        Assert.Empty(volume.EnumerateTestFiles());
    }

    [Fact]
    public void UserFiles_AreNeverModified()
    {
        const long capacity = 64 * TestFactory.MiB;
        const long userArea = 16 * TestFactory.MiB;
        var userPattern = new byte[userArea];
        TestData.Xoshiro256.Fill(userPattern, 0x11C0FFEEul);

        using var device = new EmulatedBlockDevice(capacity);
        device.WritePhysical(EmulatedBlockVolume.MetadataBytes, userPattern, (int)userArea); // «пользовательские файлы»

        using var volume = new EmulatedBlockVolume(device, usedByOtherBytes: userArea);
        using var access = new EmulatedDeviceAccess(device, volume);
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.SafeFull));
        engine.Run(TestFactory.Request(access, DiagnosticMode.SafeFull), ctx, CancellationToken.None);

        var after = new byte[userArea];
        device.ReadPhysical(EmulatedBlockVolume.MetadataBytes, after, (int)userArea);
        Assert.Equal(userPattern, after); // данные пользователя не изменены
    }
}

/// <summary>Сценарий «накопитель с повреждёнными логическими блоками».</summary>
public class CorruptedBlocksTests
{
    [Fact]
    public void DestructiveFull_CorruptRegion_FailWithMap()
    {
        var faults = new[]
        {
            new EmulatedFault(EmulatedFaultKind.CorruptAfterWrite, 8 * TestFactory.MiB, 10 * TestFactory.MiB),
            new EmulatedFault(EmulatedFaultKind.ReadError, 20 * TestFactory.MiB, 20 * TestFactory.MiB + 512 * 1024, IoErrors.Crc),
        };
        using var device = new EmulatedBlockDevice(64 * TestFactory.MiB, faults: faults);
        using var access = new EmulatedDeviceAccess(device);
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.DestructiveFull));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.DestructiveFull), ctx, CancellationToken.None);

        Assert.Equal(VerdictStatus.Fail, result.Verdict);
        Assert.True(result.Capacity.CorruptedBytes >= 2 * TestFactory.MiB);
        Assert.True(result.Capacity.ReadErrorBytes >= 512 * 1024);
        Assert.True(result.Capacity.OkBytes > 40 * TestFactory.MiB);
        Assert.True(result.Capacity.FirstErrorOffsetBytes >= 8 * TestFactory.MiB);
        Assert.False(result.Capacity.WrapDetected);
        Assert.Contains(result.Errors, e => e.Win32Error == IoErrors.Crc);
        Assert.Contains(result.Errors, e => e.Kind == ErrorKind.DataCorrupted);
    }

    [Fact]
    public void SafeFull_CorruptRegion_Fail()
    {
        var faults = new[] { new EmulatedFault(EmulatedFaultKind.CorruptAfterWrite, 24 * TestFactory.MiB, 30 * TestFactory.MiB) };
        using var device = new EmulatedBlockDevice(64 * TestFactory.MiB, faults: faults);
        using var volume = new EmulatedBlockVolume(device);
        using var access = new EmulatedDeviceAccess(device, volume);
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.SafeFull));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.SafeFull), ctx, CancellationToken.None);

        Assert.Equal(VerdictStatus.Fail, result.Verdict);
        Assert.True(result.Capacity.CorruptedBytes > 0);
        Assert.Contains(result.VerdictReasons, r => r.Contains("повреждёнными данными"));
    }

    [Fact]
    public void Quick_SpotReadsCatchReadErrors()
    {
        // Плохая область внутри середины ёмкости: выборочные чтения обязаны попасть в неё.
        var faults = new[] { new EmulatedFault(EmulatedFaultKind.ReadError, 30 * TestFactory.MiB, 34 * TestFactory.MiB, IoErrors.Crc) };
        using var device = new EmulatedBlockDevice(64 * TestFactory.MiB, faults: faults);
        using var volume = new EmulatedBlockVolume(device);
        using var access = new EmulatedDeviceAccess(device, volume);
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.Quick));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.Quick), ctx, CancellationToken.None);

        Assert.Equal(VerdictStatus.Fail, result.Verdict);
        Assert.Contains(result.Errors, e => e.Kind == ErrorKind.ReadError);
        Assert.True(result.CoveragePercent > 0);
    }

    [Fact]
    public void SlowDevice_LowSpeed_WarningNotFail()
    {
        // Карта класса C4: 4 МБ/с запись. Порог LowWriteSpeedMbps = 10.
        using var device = new EmulatedBlockDevice(64 * TestFactory.MiB,
            performance: new EmulatedPerformance { WriteBytesPerSecond = 4_000_000, ReadBytesPerSecond = 12_000_000 });
        using var volume = new EmulatedBlockVolume(device);
        using var access = new EmulatedDeviceAccess(device, volume);
        var options = TestFactory.FastOptions() with { SeqWriteSeconds = 2, LowWriteSpeedMbps = 10 };
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.Benchmark, options: options));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.Benchmark, options: options), ctx, CancellationToken.None);

        Assert.Equal(VerdictStatus.Warning, result.Verdict);
        Assert.True(result.Performance.SeqWriteMbps is > 2 and < 7);
        Assert.Contains(result.VerdictReasons, r => r.Contains("ниже порога"));
        Assert.Contains(result.VerdictReasons, r => r.Contains("характеристика производительности"));
    }

    [Fact]
    public void SustainedWriteDrop_DetectedAsInstability()
    {
        // 48 МиБ быстрых записей, затем резкое падение — обе фазы должны попасть в замеры
        // даже на медленном или сильно загруженном CI-runner.
        using var device = new EmulatedBlockDevice(256 * TestFactory.MiB,
            performance: new EmulatedPerformance
            {
                WriteBytesPerSecond = 40_000_000,
                FastWriteBudgetBytes = 48 * TestFactory.MiB,
                SlowdownFactor = 8,
            });
        using var volume = new EmulatedBlockVolume(device);
        using var access = new EmulatedDeviceAccess(device, volume);
        var options = TestFactory.FastOptions() with
        {
            SeqWriteSeconds = 2,
            StabilitySeconds = 8,
            BenchmarkAreaBytes = 96 * TestFactory.MiB,
            StabilityDropRatio = 0.75,
        };
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.Benchmark, options: options));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.Benchmark, options: options), ctx, CancellationToken.None);

        Assert.Equal(VerdictStatus.Warning, result.Verdict);
        Assert.True(result.Performance.WriteSpeedDrops >= 1);
        Assert.True(result.Performance.SustainedWriteMbps < result.Performance.SeqWriteMbps);
        Assert.True(result.Performance.MinWriteMbps > 0);
    }
}
