using FlashCheck.Core.Devices;
using FlashCheck.Core.Engine;
using FlashCheck.Core.Models;
using FlashCheck.Core.Safety;
using FlashCheck.Core.TestData;
using Xunit;

namespace FlashCheck.Core.Tests;

/// <summary>Отключение устройства, прерывание диагностики, подмена устройства.</summary>
public class DisruptionTests
{
    [Fact]
    public void DeviceRemoved_DuringDestructive_Inconclusive()
    {
        using var device = new EmulatedBlockDevice(64 * TestFactory.MiB);
        device.GoneAfterOperations = 12; // исчезает после 12 операций ввода-вывода
        using var access = new EmulatedDeviceAccess(device);
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.DestructiveFull));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.DestructiveFull), ctx, CancellationToken.None);

        Assert.Equal(Termination.DeviceRemoved, result.Termination);
        Assert.Equal(VerdictStatus.Inconclusive, result.Verdict);
        Assert.Contains(result.VerdictReasons, r => r.Contains("отключено"));
    }

    [Fact]
    public void DeviceRemoved_DuringSafeFull_Inconclusive()
    {
        using var device = new EmulatedBlockDevice(64 * TestFactory.MiB);
        device.GoneAfterOperations = 20;
        using var volume = new EmulatedBlockVolume(device);
        using var access = new EmulatedDeviceAccess(device, volume);
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.SafeFull));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.SafeFull), ctx, CancellationToken.None);
        Assert.Equal(Termination.DeviceRemoved, result.Termination);
        Assert.Equal(VerdictStatus.Inconclusive, result.Verdict);
    }

    [Fact]
    public void Cancellation_DuringDestructive_Inconclusive()
    {
        using var device = new EmulatedBlockDevice(512 * TestFactory.MiB,
            performance: new EmulatedPerformance { WriteBytesPerSecond = 8_000_000, ReadBytesPerSecond = 20_000_000 });
        using var access = new EmulatedDeviceAccess(device);
        var engine = new DiagnosticEngine();
        var request = TestFactory.Request(access, DiagnosticMode.DestructiveFull);
        using var ctx = new RunContext(request);
        using var collector = new SnapshotCollector(ctx).Start();
        using var cts = new CancellationTokenSource();

        // Движок работает в фоне; отменяем, как только прогресс превысит 10 %.
        var runTask = Task.Run(() => engine.Run(request, ctx, cts.Token));
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (ctx.Snapshot().OverallPercent < 10 && DateTime.UtcNow < deadline)
            Thread.Sleep(20);
        cts.Cancel();
        var result = runTask.GetAwaiter().GetResult();
        collector.Dispose();

        Assert.Equal(Termination.Cancelled, result.Termination);
        Assert.Equal(VerdictStatus.Inconclusive, result.Verdict);
        Assert.Contains("остановлена пользователем", result.AbortReason);
        Assert.True(collector.Snapshots.Count > 3);
        // Прогресс интерфейса монотонно растёт.
        double last = 0;
        foreach (var snapshot in collector.Snapshots)
        {
            Assert.True(snapshot.OverallPercent >= last - 0.001);
            last = snapshot.OverallPercent;
        }
    }

    [Fact]
    public void IdentitySwap_BlocksRun()
    {
        using var access = new EmulatedDeviceAccess(new EmulatedBlockDevice(64 * TestFactory.MiB));
        access.IdentityOk = false;
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.SafeFull));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.SafeFull), ctx, CancellationToken.None);

        Assert.Equal(Termination.Blocked, result.Termination);
        Assert.Equal(VerdictStatus.Inconclusive, result.Verdict);
        Assert.False(result.IdentityReVerified);
        Assert.Contains("изменилось", result.AbortReason);
    }

    [Fact]
    public void MissingAdminRights_Destructive_NeedsElevation()
    {
        using var access = new EmulatedDeviceAccess(new EmulatedBlockDevice(64 * TestFactory.MiB));
        access.RawWriteAvailable = false; // сырая запись недоступна без прав администратора
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.DestructiveFull));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.DestructiveFull), ctx, CancellationToken.None);

        Assert.Equal(Termination.NeedsElevation, result.Termination);
        Assert.Equal(VerdictStatus.Inconclusive, result.Verdict);
    }

    [Fact]
    public void MissingAdminRights_Quick_FallsBackToFileSystemChecks()
    {
        using var device = new EmulatedBlockDevice(64 * TestFactory.MiB);
        using var volume = new EmulatedBlockVolume(device);
        using var access = new EmulatedDeviceAccess(device, volume);
        access.RawReadAvailable = false;
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.Quick));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.Quick), ctx, CancellationToken.None);
        Assert.Equal(VerdictStatus.Pass, result.Verdict);
        Assert.Null(result.FileSystem!.BootSectorValid); // загрузочный сектор не проверялся
        Assert.True(result.Performance.HasAnyMeasurement);
    }

    [Fact]
    public void MultipleDevices_IndependentResults()
    {
        var engine = new DiagnosticEngine();
        using var access1 = new EmulatedDeviceAccess(new EmulatedBlockDevice(32 * TestFactory.MiB, devicePath: @"\\.\EMU1"),
            info: EmulatedDeviceAccess.BuildInfo(new EmulatedBlockDevice(32 * TestFactory.MiB, devicePath: @"\\.\EMU1"), null, product: "Карта A", serial: "S1"));
        using var device2 = new EmulatedBlockDevice(32 * TestFactory.MiB, devicePath: @"\\.\EMU2",
            faults: [new EmulatedFault(EmulatedFaultKind.CorruptAfterWrite, 0, 4 * TestFactory.MiB)]);
        using var access2 = new EmulatedDeviceAccess(device2,
            info: EmulatedDeviceAccess.BuildInfo(device2, null, product: "Карта B", serial: "S2"));

        using (var ctx1 = new RunContext(TestFactory.Request(access1, DiagnosticMode.DestructiveFull)))
        {
            var r1 = engine.Run(TestFactory.Request(access1, DiagnosticMode.DestructiveFull), ctx1, CancellationToken.None);
            Assert.Equal(VerdictStatus.Pass, r1.Verdict);
        }
        using (var ctx2 = new RunContext(TestFactory.Request(access2, DiagnosticMode.DestructiveFull)))
        {
            var r2 = engine.Run(TestFactory.Request(access2, DiagnosticMode.DestructiveFull), ctx2, CancellationToken.None);
            Assert.Equal(VerdictStatus.Fail, r2.Verdict);
        }
    }

    [Fact]
    public void SystemDisk_BlockedForAllWriteModes()
    {
        var engine = new DiagnosticEngine();
        using var access = new EmulatedDeviceAccess(new EmulatedBlockDevice(64 * TestFactory.MiB));
        var systemInfo = new DeviceInfo
        {
            IdentityKey = "system",
            DevicePath = @"\\.\PhysicalDrive0",
            Product = "Системный SSD",
            ReportedCapacityBytes = 64 * TestFactory.MiB,
            BusType = DeviceBusType.Nvme,
            Kind = DeviceKind.InternalDisk,
            IsSystemDisk = true,
            HasSystemPartitions = true,
        };

        foreach (var mode in new[] { DiagnosticMode.Quick, DiagnosticMode.SafeFull, DiagnosticMode.DestructiveFull, DiagnosticMode.Benchmark })
        {
            using var ctx = new RunContext(TestFactory.Request(access, mode, systemInfo));
            var result = engine.Run(TestFactory.Request(access, mode, systemInfo), ctx, CancellationToken.None);
            Assert.Equal(Termination.Blocked, result.Termination);
            Assert.Equal(VerdictStatus.Inconclusive, result.Verdict);
            Assert.Contains("запрещена", result.AbortReason);
        }
    }

    [Fact]
    public void DifferentCards_SameReader_DoNotMerge()
    {
        // Две разные карты через один кардридер: серийник ридера одинаков, серийники томов разные.
        var card1 = new DeviceInfo
        {
            IdentityKey = "pd=2;cap=16000000000;prod=Generic Reader;serial=READER;vol=AAAA1111",
            Product = "Generic Reader",
            SerialNumber = "READER",
            VolumeSerial = "AAAA1111",
            ReportedCapacityBytes = 16_000_000_000,
            BusType = DeviceBusType.Usb,
            Kind = DeviceKind.SdCard,
        };
        var card2 = new DeviceInfo
        {
            IdentityKey = "pd=2;cap=32000000000;prod=Generic Reader;serial=READER;vol=BBBB2222",
            Product = "Generic Reader",
            SerialNumber = "READER",
            VolumeSerial = "BBBB2222",
            ReportedCapacityBytes = 32_000_000_000,
            BusType = DeviceBusType.Usb,
            Kind = DeviceKind.SdCard,
        };
        Assert.NotEqual(card1.HistoryKey, card2.HistoryKey);

        // Одна и та же карта после повторного подключения (та же буква или другая) — ключ тот же.
        var card1Again = card1 with { DevicePath = @"\\.\F:", DriveLetter = "F" };
        Assert.Equal(card1.HistoryKey, card1Again.HistoryKey);
    }

    [Fact]
    public void RelabeledVolume_IsNotMistakenForTheSameCard()
    {
        // Карта переформатирована: серийный номер тома изменился — это другая «запись» в истории.
        var before = new DeviceInfo
        {
            IdentityKey = "x1",
            Product = "Card",
            ReportedCapacityBytes = 16_000_000_000,
            VolumeSerial = "AAAA1111",
            BusType = DeviceBusType.Usb,
        };
        var after = before with { VolumeSerial = "CCCC3333" };
        Assert.NotEqual(before.HistoryKey, after.HistoryKey);
    }
}
