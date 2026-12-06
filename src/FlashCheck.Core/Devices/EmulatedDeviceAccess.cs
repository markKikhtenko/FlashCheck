using FlashCheck.Core.Engine;
using FlashCheck.Core.Models;

namespace FlashCheck.Core.Devices;

/// <summary>
/// Доступ к эмулируемому устройству. Используется автоматическими тестами и
/// демонстрационным режимом приложения; для реальных накопителей служит Windows-слой.
/// </summary>
public sealed class EmulatedDeviceAccess : IDeviceAccess
{
    public EmulatedDeviceAccess(EmulatedBlockDevice device, ITestFileVolume? volume = null, DeviceInfo? info = null)
    {
        Device = device;
        Volume = volume;
        Info = info ?? BuildInfo(device, volume);
    }

    public EmulatedBlockDevice Device { get; }
    public ITestFileVolume? Volume { get; }
    public DeviceInfo Info { get; }

    /// <summary>Имитация подмены устройства между выбором и запуском.</summary>
    public bool IdentityOk { get; set; } = true;

    /// <summary>Имитация отсутствия прав администратора: сырой доступ закрыт.</summary>
    public bool RawWriteAvailable { get; set; } = true;
    public bool RawReadAvailable { get; set; } = true;

    public Devices.IRawDevice? TryOpenRaw(bool forWrite) => forWrite
        ? (RawWriteAvailable && Device.CanWrite ? Device : null)
        : (RawReadAvailable ? Device : null);

    public ITestFileVolume? TryOpenVolume() => Volume;

    public bool VerifyIdentityUnchanged(DeviceInfo snapshot) => IdentityOk;

    public void CleanupTestFiles() => Volume?.DeleteAllTestFiles();

    public void Dispose()
    {
        Volume?.Dispose();
        Device.Dispose();
    }

    public static DeviceInfo BuildInfo(EmulatedBlockDevice device, ITestFileVolume? volume, string? product = null,
        string? serial = null, string? volumeSerial = null)
    {
        long free = volume?.FreeBytes ?? 0;
        return new DeviceInfo
        {
            IdentityKey = $"emulated:{device.DevicePath}:{device.CapacityBytes}:{serial ?? "-"}",
            DevicePath = device.DevicePath,
            DriveLetter = volume is null ? null : "E",
            Vendor = "FlashCheck",
            Product = product ?? $"Эмулятор {Formatting.Bytes(device.CapacityBytes, 1)}",
            SerialNumber = serial,
            VolumeSerial = volumeSerial,
            ReportedCapacityBytes = device.CapacityBytes,
            FreeBytes = volume is null ? null : free,
            FileSystem = volume is null ? null : "exFAT",
            VolumeLabel = "EMULATOR",
            BusType = DeviceBusType.Usb,
            Kind = DeviceKind.UsbFlashDrive,
            BytesPerLogicalSector = device.SectorSize,
            BytesPerPhysicalSector = device.SectorSize,
            IsEmulated = true,
        };
    }
}
