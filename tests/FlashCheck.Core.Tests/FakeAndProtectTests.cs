using FlashCheck.Core.Devices;
using FlashCheck.Core.Engine;
using FlashCheck.Core.Models;
using Xunit;

namespace FlashCheck.Core.Tests;

/// <summary>Сценарий «поддельная ёмкость» во всех режимах.</summary>
public class FakeCapacityTests
{
    private const long Declared = 64 * TestFactory.MiB;
    private const long Real = 16 * TestFactory.MiB;

    private static EmulatedBlockDevice NewFake() => new(Declared, Real);

    [Fact]
    public void Emulator_WrapsAddresses()
    {
        using var device = NewFake();
        var block = new byte[512];
        TestData.Xoshiro256.Fill(block, 0x4C49564Dul);
        // Запись на логическое смещение 32 МиБ физически попадает в 0-й кластер.
        Assert.True(device.Write(32 * TestFactory.MiB, block, 512).Success);
        var read = new byte[512];
        Assert.True(device.Read(0, read, 512).Success);
        Assert.Equal(block, read);
    }

    [Fact]
    public void DestructiveFull_FakeCapacity_FakeVerdictWithConfirmation()
    {
        using var access = new EmulatedDeviceAccess(NewFake());
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.DestructiveFull));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.DestructiveFull), ctx, CancellationToken.None);

        Assert.Equal(VerdictStatus.Fake, result.Verdict);
        Assert.True(result.Capacity.WrapDetected);
        Assert.True(result.Capacity.WrapConfirmed);
        Assert.Equal(Real, result.Capacity.ConfirmedCapacityBytes);
        Assert.Equal(Declared, result.Capacity.ReportedBytes);
        Assert.True(result.Capacity.OverwrittenBytes > 0);
        Assert.Contains(result.VerdictReasons, r => r.Contains("подтвердил"));
        Assert.Contains(result.VerdictReasons, r => r.Contains("приводит к перезаписи и потере данных"));
    }

    [Fact]
    public void SafeFull_FakeCapacity_DetectsWrapWithinFreeSpace()
    {
        // Свободного места (48 МиБ) больше реальной ёмкости (16 МиБ): перезапись обязана проявиться.
        using var device = NewFake();
        using var volume = new EmulatedBlockVolume(device, usedByOtherBytes: 16 * TestFactory.MiB);
        using var access = new EmulatedDeviceAccess(device, volume);
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.SafeFull));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.SafeFull), ctx, CancellationToken.None);

        Assert.Equal(VerdictStatus.Fake, result.Verdict);
        Assert.True(result.Capacity.WrapDetected);
        Assert.True(result.Capacity.ConfirmedCapacityBytes <= Real + TestFactory.MiB);
    }

    [Fact]
    public void Quick_SmallTest_MissesFake_CoverageHonest()
    {
        // Быстрая проверка пишет 8 МиБ < 16 МиБ реальной ёмкости: подделку она обнаружить не может.
        // Важно, что процент покрытия честен и вердикт не утверждаёт, что ёмкость подтверждена.
        using var device = NewFake();
        using var volume = new EmulatedBlockVolume(device);
        using var access = new EmulatedDeviceAccess(device, volume);
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.Quick));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.Quick), ctx, CancellationToken.None);

        Assert.NotEqual(VerdictStatus.Fake, result.Verdict);
        Assert.True(result.CoveragePercent < 55);
        Assert.False(result.Capacity.FullCoverage);
    }

    [Fact]
    public void ConfirmedCapacity_NeverExceedsReal()
    {
        using var access = new EmulatedDeviceAccess(NewFake());
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.DestructiveFull));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.DestructiveFull), ctx, CancellationToken.None);
        Assert.True(result.Capacity.ConfirmedCapacityBytes <= Real);
    }
}

/// <summary>Сценарий «накопитель с защитой от записи».</summary>
public class WriteProtectTests
{
    [Fact]
    public void Emulator_ReturnsError19()
    {
        using var device = new EmulatedBlockDevice(8 * TestFactory.MiB, writeProtected: true);
        var buffer = new byte[512];
        var r = device.Write(0, buffer, 512);
        Assert.False(r.Success);
        Assert.Equal(IoErrors.WriteProtect, r.Win32Error);
    }

    [Fact]
    public void Quick_WriteProtected_InconclusiveWithClearReason()
    {
        using var device = new EmulatedBlockDevice(64 * TestFactory.MiB, writeProtected: true);
        using var volume = new EmulatedBlockVolume(device);
        using var access = new EmulatedDeviceAccess(device, volume);
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.Quick));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.Quick), ctx, CancellationToken.None);

        Assert.Equal(VerdictStatus.Inconclusive, result.Verdict);
        Assert.Contains(result.Errors, e => e.Kind == ErrorKind.WriteProtect);
        Assert.Contains(result.VerdictReasons, r => r.Contains("защищено от записи"));
    }

    [Fact]
    public void SafeFull_WriteProtected_BlockedEarly()
    {
        using var device = new EmulatedBlockDevice(32 * TestFactory.MiB, writeProtected: true);
        using var volume = new EmulatedBlockVolume(device);
        using var access = new EmulatedDeviceAccess(device, volume);
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.SafeFull));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.SafeFull), ctx, CancellationToken.None);

        Assert.Equal(VerdictStatus.Inconclusive, result.Verdict);
        Assert.Equal(0, result.VerifiedBytes);
    }

    [Fact]
    public void SafetyRules_ReadOnlyAttribute_DeniesWriteModes()
    {
        var info = new DeviceInfo
        {
            IdentityKey = "ro",
            ReportedCapacityBytes = 16_000_000_000,
            BusType = DeviceBusType.Usb,
            Kind = DeviceKind.UsbFlashDrive,
            IsReadOnly = true,
        };
        var access = FlashCheck.Core.Safety.SafetyRules.Evaluate(info, DiagnosticMode.SafeFull);
        Assert.False(access.Allowed);
    }
}

/// <summary>Сценарий «полностью заполненный накопитель».</summary>
public class FullDiskTests
{
    [Fact]
    public void SafeFull_FullVolume_InconclusiveWithExplanation()
    {
        const long capacity = 64 * TestFactory.MiB;
        using var device = new EmulatedBlockDevice(capacity);
        // Вся ёмкость занята «файлами пользователя».
        using var volume = new EmulatedBlockVolume(device, usedByOtherBytes: capacity);
        using var access = new EmulatedDeviceAccess(device, volume);
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.SafeFull));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.SafeFull), ctx, CancellationToken.None);

        Assert.Equal(VerdictStatus.Inconclusive, result.Verdict);
        Assert.Equal(0, result.VerifiedBytes);
        Assert.Contains(result.VerdictReasons, r => r.Contains("недостаточно") || r.Contains("освободите место"));
        Assert.Empty(volume.EnumerateTestFiles());
    }

    [Fact]
    public void SafeFull_SmallFreeSpace_LowCoverageIsInconclusive()
    {
        const long capacity = 64 * TestFactory.MiB;
        using var device = new EmulatedBlockDevice(capacity);
        using var volume = new EmulatedBlockVolume(device, usedByOtherBytes: 63 * TestFactory.MiB);
        using var access = new EmulatedDeviceAccess(device, volume);
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.SafeFull));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.SafeFull), ctx, CancellationToken.None);

        // 1 МиБ свободного места — охват 1.6 % < MinCoverageForVerdict.
        Assert.Equal(VerdictStatus.Inconclusive, result.Verdict);
        Assert.True(result.CoveragePercent < 5);
    }

    [Fact]
    public void Quick_FullVolume_NoWriteTest_StillScansFileSystem()
    {
        const long capacity = 64 * TestFactory.MiB;
        using var device = new EmulatedBlockDevice(capacity);
        using var volume = new EmulatedBlockVolume(device, usedByOtherBytes: capacity);
        using var access = new EmulatedDeviceAccess(device, volume);
        var engine = new DiagnosticEngine();
        using var ctx = new RunContext(TestFactory.Request(access, DiagnosticMode.Quick));
        var result = engine.Run(TestFactory.Request(access, DiagnosticMode.Quick), ctx, CancellationToken.None);

        Assert.Equal(VerdictStatus.Inconclusive, result.Verdict);
        Assert.Contains(result.Errors, e => e.Kind == ErrorKind.DiskFull);
        Assert.NotNull(result.FileSystem);
    }
}
