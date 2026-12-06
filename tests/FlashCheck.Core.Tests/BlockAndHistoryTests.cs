using FlashCheck.Core.Devices;
using FlashCheck.Core.Engine;
using FlashCheck.Core.Health;
using FlashCheck.Core.History;
using FlashCheck.Core.Models;
using FlashCheck.Core.Reports;
using FlashCheck.Core.Safety;
using FlashCheck.Core.TestData;
using Xunit;

namespace FlashCheck.Core.Tests;

public class BlockBuilderTests
{
    [Fact]
    public void FillVerify_Roundtrip()
    {
        const int length = 1024 * 1024;
        var buffer = new byte[length];
        var scratch = new byte[length];
        ulong salt = TestBlockBuilder.NewSalt();
        TestBlockBuilder.Fill(buffer, length, salt, 42);
        var verdict = TestBlockBuilder.Verify(buffer, length, salt, 42, scratch);
        Assert.Equal(BlockVerifyState.Ok, verdict.State);
        Assert.Null(verdict.ReadBackBlockIndex);
    }

    [Fact]
    public void DifferentSaltOrIndex_GivesDifferentData()
    {
        const int length = 64 * 1024;
        var a = new byte[length];
        var b = new byte[length];
        TestBlockBuilder.Fill(a, length, 1, 5);
        TestBlockBuilder.Fill(b, length, 2, 5);
        Assert.NotEqual(a.AsSpan(0, length).ToArray(), b.AsSpan(0, length).ToArray());
        TestBlockBuilder.Fill(b, length, 1, 6);
        Assert.NotEqual(a.AsSpan(0, length).ToArray(), b.AsSpan(0, length).ToArray());
    }

    [Fact]
    public void CorruptedBody_Detected()
    {
        const int length = 64 * 1024;
        var buffer = new byte[length];
        var scratch = new byte[length];
        ulong salt = 7;
        TestBlockBuilder.Fill(buffer, length, salt, 3);
        buffer[length / 2] ^= 0xFF;
        var verdict = TestBlockBuilder.Verify(buffer, length, salt, 3, scratch);
        Assert.Equal(BlockVerifyState.Corrupted, verdict.State);
        Assert.Null(verdict.ReadBackBlockIndex);
    }

    [Fact]
    public void OverwrittenByLaterBlock_DetectedWithIndex()
    {
        const int length = 64 * 1024;
        var buffer = new byte[length];
        var scratch = new byte[length];
        ulong salt = 9;
        TestBlockBuilder.Fill(buffer, length, salt, 100);
        var verdict = TestBlockBuilder.Verify(buffer, length, salt, 3, scratch);
        Assert.Equal(BlockVerifyState.Overwritten, verdict.State);
        Assert.Equal(100, verdict.ReadBackBlockIndex);
    }

    [Fact]
    public void ZeroedBlock_ReportedAsLostData()
    {
        const int length = 64 * 1024;
        var scratch = new byte[length];
        var verdict = TestBlockBuilder.Verify(new byte[length], length, 5, 1, scratch);
        Assert.Equal(BlockVerifyState.Corrupted, verdict.State);
        Assert.Contains("не сохранились", verdict.Detail);
    }

    [Fact]
    public void SaltIsRandom()
    {
        Assert.NotEqual(TestBlockBuilder.NewSalt(), TestBlockBuilder.NewSalt());
    }

    [Fact]
    public void VerifyRejectsShortReads()
    {
        const int length = 1024 * 1024;
        var buffer = new byte[length];
        var scratch = new byte[length];
        TestBlockBuilder.Fill(buffer, length, 1, 0);
        var verdict = TestBlockBuilder.Verify(buffer, length, 1, 0, scratch);
        Assert.Equal(BlockVerifyState.Ok, verdict.State);
        var shortRead = new byte[length - 1];
        Array.Copy(buffer, shortRead, shortRead.Length);
        var truncated = TestBlockBuilder.Verify(shortRead, length, 1, 0, scratch);
        Assert.Equal(BlockVerifyState.Unreadable, truncated.State);
    }
}

public class FileSystemProbeTests
{
    [Fact]
    public void Scan_TempDirectory_CountsEntries()
    {
        var root = Path.Combine(Path.GetTempPath(), "flashcheck-scan-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "sub"));
            using (File.Create(Path.Combine(root, "a.bin"))) { }
            using (File.Create(Path.Combine(root, "sub", "b.bin"))) { }
            var outcome = FileSystemProbe.Scan(root, TimeSpan.FromSeconds(10), CancellationToken.None);
            Assert.True(outcome.Report.Accessible);
            Assert.Equal(2, outcome.Report.FilesFound);
            Assert.Equal(2, outcome.Report.DirectoriesScanned);
            Assert.False(outcome.Report.ScanTimedOut);
            Assert.Empty(outcome.Errors);
            Assert.Equal(2, outcome.LargestFiles.Count);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void BootSector_Fat32SignatureCheck()
    {
        using var device = new EmulatedBlockDevice(4 * TestFactory.MiB);
        // Записываем корректный FAT32 BPB.
        var sector = new byte[512];
        System.Text.Encoding.ASCII.GetBytes("FAT32   ").CopyTo(sector, 82);
        sector[510] = 0x55;
        sector[511] = 0xAA;
        device.WritePhysical(0, sector, 512);
        Assert.True(FileSystemProbe.CheckBootSector(device, "FAT32", out _));

        // Стираем сигнатуру — детект должен указать на повреждение.
        sector[510] = 0;
        device.WritePhysical(0, sector, 512);
        Assert.False(FileSystemProbe.CheckBootSector(device, "FAT32", out string detail));
        Assert.Contains("сигнатура", detail);

        // Несовпадающая метка — тоже повреждение.
        sector[510] = 0x55;
        device.WritePhysical(0, sector, 512);
        Assert.False(FileSystemProbe.CheckBootSector(device, "exFAT", out _));
    }
}

public class HistoryDatabaseTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "flashcheck-hist-" + Guid.NewGuid().ToString("N") + ".db");

    private static SessionResult MakeResult(VerdictStatus verdict, string product, string serial, double writeMbps,
        string volumeSerial = "AAAA1111", DiagnosticMode mode = DiagnosticMode.DestructiveFull)
    {
        var result = new SessionResult
        {
            Mode = mode,
            Device = new DeviceInfo
            {
                IdentityKey = $"pd=2;cap=16000000000;prod={product};serial={serial};vol={volumeSerial}",
                Product = product,
                SerialNumber = serial,
                VolumeSerial = volumeSerial,
                ReportedCapacityBytes = 16_000_000_000,
                BusType = DeviceBusType.Usb,
                Kind = DeviceKind.UsbFlashDrive,
            },
            FinishedUtc = DateTime.UtcNow.AddMinutes(2),
        };
        result.Verdict = verdict;
        result.VerdictSummary = VerdictNames.Title(verdict);
        result.VerdictReasons.Add("тестовое заключение");
        result.CoveragePercent = 100;
        result.VerifiedBytes = 16_000_000_000;
        result.Capacity = new CapacityReport
        {
            ReportedBytes = 16_000_000_000,
            ConfirmedCapacityBytes = 16_000_000_000,
            VerifiedBytes = 16_000_000_000,
            OkBytes = 16_000_000_000,
            FullCoverage = true,
        };
        result.Performance = new PerformanceReport { SeqWriteMbps = writeMbps, SeqReadMbps = writeMbps * 2, RandomReadIops = 1234, RandomWriteIops = 321 };
        result.SpeedSamples.Add(new SpeedSample(1, writeMbps, writeMbps * 2));
        result.SpeedSamples.Add(new SpeedSample(2, writeMbps * 0.9, writeMbps * 1.8));
        result.Errors.Add(new ErrorRegion { OffsetBytes = 4096, LengthBytes = 4096, Kind = ErrorKind.DataCorrupted, Message = "тестовая ошибка" });
        result.ErrorCount = 1;
        result.SerialOrdinal = 1;
        result.UserLabel = "SD-01";
        result.Comment = "Карта из видеорегистратора";
        return result;
    }

    [Fact]
    public void AddRun_ReadBack_Full()
    {
        using var db = new HistoryDatabase(_path);
        long id = db.AddRun(MakeResult(VerdictStatus.Pass, "Kingston", "SN123", 22.5));

        var runs = db.GetRuns();
        Assert.Single(runs);
        var record = runs[0];
        Assert.Equal(VerdictStatus.Pass, record.Verdict);
        Assert.Equal("Kingston", record.DeviceProduct);
        Assert.Equal("SN123", record.DeviceSerial);
        Assert.Equal(22.5, record.SeqWriteMbps, 0.1);
        Assert.Equal("SD-01", record.UserLabel);
        Assert.Equal("Карта из видеорегистратора", record.Comment);
        Assert.Equal(1, record.ErrorCount);
        Assert.False(record.IsEmulated);

        var full = db.GetFullResult(id);
        Assert.NotNull(full);
        Assert.Equal(DiagnosticMode.DestructiveFull, full!.Mode);
        Assert.Equal(4096, full.Errors[0].OffsetBytes);
        Assert.Equal(2, full.SpeedSamples.Count);

        var errors = db.GetErrors(id);
        Assert.Single(errors);
        Assert.Equal("DataCorrupted", errors[0].Kind);

        var samples = db.GetSpeedSamples(id);
        Assert.Equal(2, samples.Count);
    }

    [Fact]
    public void Statistics_AggregatesAllVerdicts()
    {
        using var db = new HistoryDatabase(_path);
        db.AddRun(MakeResult(VerdictStatus.Pass, "A", "1", 10));
        db.AddRun(MakeResult(VerdictStatus.Warning, "B", "2", 10));
        db.AddRun(MakeResult(VerdictStatus.Fail, "C", "3", 10));
        db.AddRun(MakeResult(VerdictStatus.Fake, "D", "4", 10));
        db.AddRun(MakeResult(VerdictStatus.Inconclusive, "E", "5", 10));
        var stats = db.GetStatistics();
        Assert.Equal(5, stats.Total);
        Assert.Equal(1, stats.Pass);
        Assert.Equal(1, stats.Warning);
        Assert.Equal(1, stats.Fail);
        Assert.Equal(1, stats.Fake);
        Assert.Equal(1, stats.Inconclusive);
    }

    [Fact]
    public void SerialBatch_OrdinalProgression()
    {
        using var db = new HistoryDatabase(_path);
        var batch = new SerialBatch(Guid.NewGuid(), DateTime.UtcNow, "SD", DiagnosticMode.Quick);
        db.SaveBatch(batch);
        db.SaveBatch(batch); // повторное сохранение не создаёт дубль

        var restored = db.GetLatestBatch();
        Assert.NotNull(restored);
        Assert.Equal("SD", restored!.LabelPrefix);

        int first = restored.ReserveOrdinal();
        int second = restored.ReserveOrdinal();
        Assert.Equal(1, first);
        Assert.Equal(2, second);
        Assert.Equal("SD-01", restored.LabelFor(first));
        Assert.Equal("SD-02", restored.LabelFor(second));
        db.SaveBatch(restored);

        var again = db.GetLatestBatch();
        Assert.Equal(3, again!.NextOrdinal);

        // Партия с естественным ключом не склеивает разные карты.
        var record1 = MakeResult(VerdictStatus.Pass, "Kingston", "READER", 10, volumeSerial: "AAAA1111");
        var record2 = MakeResult(VerdictStatus.Fail, "Kingston", "READER", 11, volumeSerial: "BBBB2222");
        Assert.NotEqual(record1.Device.HistoryKey, record2.Device.HistoryKey);
        db.AddRun(record1);
        db.AddRun(record2);
        Assert.Single(db.GetRuns(historyKey: record1.Device.HistoryKey));
        Assert.Single(db.GetRuns(historyKey: record2.Device.HistoryKey));
        Assert.Equal(2, db.GetRuns().Count);
    }

    [Fact]
    public void AnnotationsAndDeletion()
    {
        using var db = new HistoryDatabase(_path);
        long id = db.AddRun(MakeResult(VerdictStatus.Pass, "A", "1", 10));
        db.UpdateAnnotation(id, "SD-42", "перепроверена после форматирования");
        var record = db.GetRuns().Single();
        Assert.Equal("SD-42", record.UserLabel);
        Assert.Equal("перепроверена после форматирования", record.Comment);
        Assert.Equal("SD-42", record.DisplayTitle);

        db.DeleteRun(id);
        Assert.Equal(0, db.CountRuns());
        Assert.Null(db.GetFullResult(id));
    }

    public void Dispose()
    {
        try { File.Delete(_path); } catch { }
    }
}

public class ReportTests
{
    private static SessionResult MakeResult(VerdictStatus verdict, double writeMbps)
    {
        var result = new SessionResult
        {
            Mode = DiagnosticMode.DestructiveFull,
            Device = new DeviceInfo
            {
                IdentityKey = "x",
                Vendor = "Kingston",
                Product = "DataTraveler 64GB",
                SerialNumber = "SN999",
                VolumeSerial = "AAAA1111",
                DriveLetter = "E",
                ReportedCapacityBytes = 64_000_000_000,
                FileSystem = "exFAT",
                BusType = DeviceBusType.Usb,
                Kind = DeviceKind.UsbFlashDrive,
            },
            FinishedUtc = DateTime.UtcNow.AddMinutes(5),
        };
        result.Verdict = verdict;
        result.VerdictSummary = VerdictNames.Title(verdict);
        result.VerdictReasons.Add("тестовое заключение");
        result.CoveragePercent = 100;
        result.VerifiedBytes = 64_000_000_000;
        result.Capacity = new CapacityReport
        {
            ReportedBytes = 64_000_000_000,
            ConfirmedCapacityBytes = 16_000_000_000,
            VerifiedBytes = 64_000_000_000,
            OkBytes = 16_000_000_000,
            OverwrittenBytes = 48_000_000_000,
            WrapDetected = true,
            WrapConfirmed = true,
            WrapStepBytes = 16_000_000_000,
        };
        result.Performance = new PerformanceReport { SeqWriteMbps = 12.5, SeqReadMbps = 30, RandomReadIops = 800, RandomWriteIops = 12 };
        result.SpeedSamples.Add(new SpeedSample(1, 12.5, 30));
        result.SpeedSamples.Add(new SpeedSample(2, 11.8, 29));
        result.Errors.Add(new ErrorRegion { OffsetBytes = 16_000_000_000, LengthBytes = 1_048_576, Kind = ErrorKind.Overwritten, ReadBackBlockIndex = 0, Message = "на месте блока прочитан блок 0" });
        result.UserLabel = "SD-01";
        result.Comment = "Карта из видеорегистратора";
        return result;
    }

    [Fact]
    public void Html_IncludesAllSections()
    {
        var html = ReportGenerator.ExportHtml(MakeResult(VerdictStatus.Fake, 12.5));
        Assert.Contains("FAKE", html);
        Assert.Contains(Formatting.Bytes(64_000_000_000), html);
        Assert.Contains("подтверждена контрольным проходом", html);
        Assert.Contains("Карта из видеорегистратора", html);
        Assert.Contains("<svg", html);
        Assert.Contains("Kingston DataTraveler 64GB", html);
        Assert.Contains("SD", html);
        Assert.Contains("циклическая перезапись", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Csv_EscapesQuotesAndSemicolons()
    {
        using var db = new HistoryDatabase(Path.Combine(Path.GetTempPath(), "fc-csv-" + Guid.NewGuid().ToString("N") + ".db"));
        try
        {
            var result = MakeResult(VerdictStatus.Pass, 10);
            result.Comment = "комментарий; с \"кавычками\"";
            db.AddRun(result);
            var csv = ReportGenerator.ExportCsv(db.GetRuns());
            Assert.Contains("\"комментарий; с \"\"кавычками\"\"\"", csv);
            Assert.Contains("PASS", csv);
            Assert.Contains("Kingston", csv);
        }
        finally
        {
            db.Dispose();
        }
    }

    [Fact]
    public void Json_RoundTripsSession()
    {
        var result = MakeResult(VerdictStatus.Fail, 12);
        var json = ReportGenerator.ExportJson(result);
        var restored = System.Text.Json.JsonSerializer.Deserialize<SessionResult>(json);
        Assert.NotNull(restored);
        Assert.Equal(VerdictStatus.Fail, restored!.Verdict);
        Assert.Equal(64_000_000_000, restored.Capacity.ReportedBytes);
        Assert.True(restored.Capacity.WrapConfirmed);
        Assert.Equal("Карта из видеорегистратора", restored.Comment);
    }

    [Fact]
    public void HistoryHtml_ListWithStatistics()
    {
        using var db = new HistoryDatabase(Path.Combine(Path.GetTempPath(), "fc-html-" + Guid.NewGuid().ToString("N") + ".db"));
        try
        {
            db.AddRun(MakeResult(VerdictStatus.Pass, 10));
            db.AddRun(MakeResult(VerdictStatus.Fake, 11));
            var html = ReportGenerator.ExportHtml(db.GetRuns(), "Партия SD-карт", db.GetStatistics());
            Assert.Contains("Партия SD-карт", html);
            Assert.Contains("FAKE", html);
            Assert.Contains("Всего проверок", html);
        }
        finally
        {
            db.Dispose();
        }
    }

    [Fact]
    public void CompareRecords_ShowsDeltaAndVerdictChange()
    {
        var older = new HistoryRecord { StartedUtc = DateTime.UtcNow.AddHours(-1), FinishedUtc = DateTime.UtcNow.AddMinutes(-58), Verdict = VerdictStatus.Pass, SeqWriteMbps = 30, SeqReadMbps = 60, ErrorCount = 0 };
        var newer = new HistoryRecord { StartedUtc = DateTime.UtcNow, FinishedUtc = DateTime.UtcNow.AddMinutes(2), Verdict = VerdictStatus.Warning, SeqWriteMbps = 25, SeqReadMbps = 60, ErrorCount = 0 };
        var comparison = ReportGenerator.CompareRecords(older, newer);
        Assert.Contains("-5", comparison);
        Assert.Contains("0 МБ/с", comparison);
        Assert.Contains("PASS → WARNING", comparison);
    }
}

public class HealthAssessorTests
{
    private static SessionResult Result(DiagnosticMode mode = DiagnosticMode.DestructiveFull)
    {
        var result = new SessionResult
        {
            Mode = mode,
            Device = new DeviceInfo { IdentityKey = "x", Product = "T", ReportedCapacityBytes = 64_000_000_000 },
            FinishedUtc = DateTime.UtcNow.AddMinutes(1),
        };
        return result;
    }

    [Fact]
    public void CleanFull_Pass()
    {
        var result = Result();
        result.Capacity = new CapacityReport { ReportedBytes = 64_000_000_000, VerifiedBytes = 64_000_000_000, OkBytes = 64_000_000_000, ConfirmedCapacityBytes = 64_000_000_000, FullCoverage = true };
        result.CoveragePercent = 100;
        HealthAssessor.Apply(result, new DiagnosticOptions());
        Assert.Equal(VerdictStatus.Pass, result.Verdict);
        Assert.Equal("PASS", VerdictNames.Short(result.Verdict));
    }

    [Fact]
    public void WrapConfirmed_Fake()
    {
        var result = Result();
        result.Capacity = new CapacityReport { ReportedBytes = 64_000_000_000, VerifiedBytes = 64_000_000_000, OkBytes = 16_000_000_000, OverwrittenBytes = 48_000_000_000, WrapDetected = true, WrapConfirmed = true, WrapStepBytes = 16_000_000_000, ConfirmedCapacityBytes = 16_000_000_000, FullCoverage = true };
        result.Errors.Add(new ErrorRegion { OffsetBytes = 16_000_000_000, LengthBytes = 1, Kind = ErrorKind.Overwritten });
        HealthAssessor.Apply(result, new DiagnosticOptions());
        Assert.Equal(VerdictStatus.Fake, result.Verdict);
        Assert.Contains(result.VerdictReasons, r => r.Contains("подтвердил"));
    }

    [Fact]
    public void WrapDetectedWithoutConfirmation_StillFake()
    {
        var result = Result();
        result.Capacity = new CapacityReport { ReportedBytes = 64_000_000_000, VerifiedBytes = 20_000_000_000, OkBytes = 10_000_000_000, OverwrittenBytes = 10_000_000_000, WrapDetected = true, WrapConfirmed = false, WrapStepBytes = 10_000_000_000, ConfirmedCapacityBytes = 10_000_000_000 };
        HealthAssessor.Apply(result, new DiagnosticOptions());
        Assert.Equal(VerdictStatus.Fake, result.Verdict);
    }

    [Fact]
    public void ReadErrors_Fail()
    {
        var result = Result();
        result.Errors.Add(new ErrorRegion { OffsetBytes = 1, LengthBytes = 2, Kind = ErrorKind.ReadError, Win32Error = IoErrors.Crc });
        result.Capacity = new CapacityReport { ReportedBytes = 10, ReadErrorBytes = 2 };
        HealthAssessor.Apply(result, new DiagnosticOptions());
        Assert.Equal(VerdictStatus.Fail, result.Verdict);
        Assert.Contains(result.VerdictReasons, r => r.Contains("ошибками чтения"));
    }

    [Fact]
    public void WriteProtect_Inconclusive()
    {
        var result = Result(DiagnosticMode.Quick);
        result.Errors.Add(new ErrorRegion { OffsetBytes = 0, LengthBytes = 0, Kind = ErrorKind.WriteProtect });
        HealthAssessor.Apply(result, new DiagnosticOptions());
        Assert.Equal(VerdictStatus.Inconclusive, result.Verdict);
        Assert.Contains(result.VerdictReasons, r => r.Contains("защищено от записи"));
    }

    [Fact]
    public void Cancelled_Inconclusive()
    {
        var result = Result();
        result.Termination = Termination.Cancelled;
        result.VerifiedBytes = 1_000_000;
        result.CoveragePercent = 1.5;
        HealthAssessor.Apply(result, new DiagnosticOptions());
        Assert.Equal(VerdictStatus.Inconclusive, result.Verdict);
    }

    [Fact]
    public void PartialDestructive_WithErrors_FailNotInconclusive()
    {
        var result = Result();
        result.CoveragePercent = 2;
        result.VerifiedBytes = 1_000_000;
        result.Errors.Add(new ErrorRegion { OffsetBytes = 1, LengthBytes = 2, Kind = ErrorKind.DataCorrupted });
        HealthAssessor.Apply(result, new DiagnosticOptions());
        Assert.Equal(VerdictStatus.Fail, result.Verdict);
    }

    [Fact]
    public void LowSpeed_WarningWithPerformanceWording()
    {
        var result = Result(DiagnosticMode.Benchmark);
        result.Performance = new PerformanceReport { SeqWriteMbps = 1.5, SeqReadMbps = 20 };
        var options = new DiagnosticOptions { LowWriteSpeedMbps = 4 };
        HealthAssessor.Apply(result, options);
        Assert.Equal(VerdictStatus.Warning, result.Verdict);
        Assert.Contains(result.VerdictReasons, r => r.Contains("ниже порога"));
        Assert.Contains(result.VerdictReasons, r => r.Contains("характеристика производительности"));
        Assert.DoesNotContain(result.VerdictReasons, r => r.Contains("износ"));
    }

    [Fact]
    public void UnstableWrite_Warning()
    {
        var result = Result(DiagnosticMode.Benchmark);
        result.Performance = new PerformanceReport { SeqWriteMbps = 40, SeqReadMbps = 90, SustainedWriteMbps = 8, MinWriteMbps = 5, MaxWriteMbps = 60, WriteSpeedDrops = 3 };
        HealthAssessor.Apply(result, new DiagnosticOptions());
        Assert.Equal(VerdictStatus.Warning, result.Verdict);
        Assert.Contains(result.VerdictReasons, r => r.Contains("нестабильная скорость записи"));
    }

    [Fact]
    public void SmallCoverageSafeFull_Inconclusive()
    {
        var result = Result(DiagnosticMode.SafeFull);
        result.CoveragePercent = 1.6;
        result.VerifiedBytes = 1_000_000;
        result.Capacity = new CapacityReport { ReportedBytes = 64_000_000_000, VerifiedBytes = 1_000_000, OkBytes = 1_000_000, LimitedByFreeSpace = true };
        HealthAssessor.Apply(result, new DiagnosticOptions());
        Assert.Equal(VerdictStatus.Inconclusive, result.Verdict);
    }
}

public class StabilityAnalyzerTests
{
    [Fact]
    public void NoDrops_WhenStable()
    {
        var analysis = StabilityAnalyzer.Analyze([90, 89, 91, 90, 88, 92], 0.5);
        Assert.Equal(0, analysis.Drops);
        Assert.Equal(92, analysis.MaxMbps);
    }

    [Fact]
    public void DropCounted_OncePerSustainedFall()
    {
        var analysis = StabilityAnalyzer.Analyze([90, 90, 89, 20, 19, 21, 19, 20], 0.5);
        Assert.Equal(1, analysis.Drops);
        Assert.Equal(19, analysis.MinMbps);
    }

    [Fact]
    public void RecoveringSpeed_NoExtraDrop()
    {
        var analysis = StabilityAnalyzer.Analyze([90, 90, 20, 20, 90, 90], 0.5);
        Assert.Equal(1, analysis.Drops);
    }

    [Fact]
    public void EmptySeries_IsSafe()
    {
        var analysis = StabilityAnalyzer.Analyze([], 0.5);
        Assert.Equal(0, analysis.Drops);
        Assert.Equal(0, analysis.BaselineMbps);
    }
}
