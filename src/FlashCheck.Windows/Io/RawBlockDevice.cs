using System.Text;
using FlashCheck.Core.Devices;
using FlashCheck.Core.Engine;
using FlashCheck.Windows.Native;
using Microsoft.Win32.SafeHandles;

namespace FlashCheck.Windows.Io;

/// <summary>Результат попытки открыть устройство для сырого доступа.</summary>
public sealed record RawOpenResult(RawBlockDevice? Device, int Win32Error, string? Message)
{
    public bool Success => Device is not null;
}

/// <summary>
/// Небуферизованный блочный доступ к тому (\\.\E:) или физическому диску (\\.\PhysicalDriveN).
/// Для записи на физический диске все его тома блокируются и отмонтируются — иначе Windows
/// запрещает запись в области смонтированных томов, и тест показал бы ложную границу ёмкости.
/// </summary>
public sealed class RawBlockDevice : IRawDevice
{
    private readonly AlignedFileIo _io;
    private readonly List<SafeFileHandle> _lockedVolumes = [];

    public string DevicePath { get; }
    public long CapacityBytes { get; }
    public int SectorSize { get; }
    public bool CanWrite { get; }

    private RawBlockDevice(AlignedFileIo io, string devicePath, long capacityBytes, int sectorSize, bool canWrite)
    {
        _io = io;
        DevicePath = devicePath;
        CapacityBytes = capacityBytes;
        SectorSize = sectorSize;
        CanWrite = canWrite;
    }

    public static bool IsPhysicalDrivePath(string path) =>
        path.StartsWith(@"\\.\PhysicalDrive", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Открывает устройство. capacityBytes обязателен для томов (размер тома); для физических
    /// дисков берётся из геометрии. Блокировка томов выполняется только при записи на физический диск.
    /// </summary>
    public static RawOpenResult TryOpen(string devicePath, bool forWrite, long? capacityBytes = null)
    {
        var io = AlignedFileIo.TryOpen(devicePath, forWrite, unbuffered: true, NativeMethods.OpenExisting);
        if (io is null)
        {
            int openError = AlignedFileIo.LastOpenError;
            return new RawOpenResult(null, openError, IoErrors.Describe(openError));
        }

        var geometry = QueryGeometry(io.Handle);
        int sectorSize = geometry?.BytesPerSector is > 0 ? geometry.Value.BytesPerSector : 512;
        long capacity = capacityBytes ?? geometry?.DiskSize ?? QueryLength(io.Handle);
        if (capacity <= 0)
        {
            io.Dispose();
            return new RawOpenResult(null, 1, "не удалось определить размер устройства");
        }

        var device = new RawBlockDevice(io, devicePath, capacity, sectorSize, forWrite);
        if (forWrite && IsPhysicalDrivePath(devicePath))
        {
            string? lockFailure = device.LockVolumesOnDisk(QueryDiskNumber(io.Handle));
            if (lockFailure is not null)
            {
                device.Dispose();
                return new RawOpenResult(null, 5, lockFailure);
            }
        }
        return new RawOpenResult(device, 0, null);
    }

    private readonly record struct Geometry(long DiskSize, int BytesPerSector);

    /// <summary>DISK_GEOMETRY_EX: Cylinders(8) MediaType(4) TracksPerCylinder(4) SectorsPerTrack(4) BytesPerSector(4) DiskSize(8).</summary>
    private static Geometry? QueryGeometry(SafeFileHandle handle)
    {
        if (!NativeMethods.Ioctl(handle, NativeMethods.IoctlDiskGetDriveGeometryEx, null, 64, out var buffer, out _) || buffer.Length < 32)
            return null;
        long diskSize = BitConverter.ToInt64(buffer, 24);
        int bytesPerSector = (int)BitConverter.ToUInt32(buffer, 20);
        if (diskSize <= 0)
        {
            long cylinders = BitConverter.ToInt64(buffer, 0);
            long tracks = BitConverter.ToUInt32(buffer, 12);
            long sectors = BitConverter.ToUInt32(buffer, 16);
            diskSize = cylinders * tracks * sectors * bytesPerSector;
        }
        return new Geometry(diskSize, bytesPerSector);
    }

    private static long QueryLength(SafeFileHandle handle)
    {
        if (!NativeMethods.Ioctl(handle, NativeMethods.IoctlDiskGetLengthInfo, null, 8, out var buffer, out _) || buffer.Length < 8)
            return 0;
        return BitConverter.ToInt64(buffer, 0);
    }

    /// <summary>STORAGE_DEVICE_NUMBER: DeviceType(4) DeviceNumber(4) PartitionNumber(4).</summary>
    public static int QueryDiskNumber(SafeFileHandle handle)
    {
        if (!NativeMethods.Ioctl(handle, NativeMethods.IoctlStorageGetDeviceNumber, null, 12, out var buffer, out _) || buffer.Length < 8)
            return -1;
        return BitConverter.ToInt32(buffer, 4);
    }

    /// <summary>Возвращает текст ошибки, если какой-либо том на диске заблокировать не удалось.</summary>
    private string? LockVolumesOnDisk(int diskNumber)
    {
        if (diskNumber < 0) return "не удалось определить номер физического диска";
        foreach (char letter in NativeMethods.GetDriveLetters())
        {
            if (!NativeMethods.GetDiskNumbersOfVolume(letter).Contains(diskNumber)) continue;
            var handle = AlignedFileIo.OpenHandle($@"\\.\{letter}:", NativeMethods.GenericRead | NativeMethods.GenericWrite, 0, NativeMethods.OpenExisting);
            if (handle.IsInvalid)
            {
                int error = AlignedFileIo.LastOpenError;
                handle.Dispose();
                return $"не удалось открыть том {letter}: для блокировки ({IoErrors.Describe(error)})";
            }
            if (!NativeMethods.Ioctl(handle, NativeMethods.FsctlLockVolume, null, 16, out _, out int lockError))
            {
                handle.Dispose();
                return $"том {letter}: занят другим процессом — закройте программы и окна проводника, использующие этот накопитель ({IoErrors.Describe(lockError)})";
            }
            NativeMethods.Ioctl(handle, NativeMethods.FsctlDismountVolume, null, 16, out _, out _);
            _lockedVolumes.Add(handle);
        }
        return null;
    }

    public BlockIoResult Read(long byteOffset, byte[] buffer, int count)
    {
        if (count <= 0) return BlockIoResult.Ok(0);
        if (count > buffer.Length) return BlockIoResult.Fail(87, "буфер меньше запрошенного размера");
        if (byteOffset % SectorSize != 0 || count % SectorSize != 0)
            return BlockIoResult.Fail(87, "смещение и длина должны быть кратны размеру сектора");
        if (byteOffset < 0 || byteOffset + count > CapacityBytes)
            return BlockIoResult.Fail(87, "чтение за пределами устройства");
        int n = _io.ReadAt(byteOffset, buffer, 0, count);
        return n < 0 ? BlockIoResult.Fail(_io.LastError, IoErrors.Describe(_io.LastError)) : BlockIoResult.Ok(n);
    }

    public BlockIoResult Write(long byteOffset, byte[] buffer, int count)
    {
        if (count <= 0) return BlockIoResult.Ok(0);
        if (!CanWrite) return BlockIoResult.Fail(IoErrors.AccessDenied, "устройство открыто только для чтения");
        if (count > buffer.Length) return BlockIoResult.Fail(87, "буфер меньше запрошенного размера");
        if (byteOffset % SectorSize != 0 || count % SectorSize != 0)
            return BlockIoResult.Fail(87, "смещение и длина должны быть кратны размеру сектора");
        if (byteOffset < 0 || byteOffset + count > CapacityBytes)
            return BlockIoResult.Fail(87, "запись за пределами устройства");
        int n = _io.WriteAt(byteOffset, buffer, 0, count);
        return n < 0 ? BlockIoResult.Fail(_io.LastError, IoErrors.Describe(_io.LastError)) : BlockIoResult.Ok(n);
    }

    public void Flush() => _io.Flush();

    public void Dispose()
    {
        foreach (var handle in _lockedVolumes)
        {
            try { handle.Dispose(); } catch (ObjectDisposedException) { }
        }
        _lockedVolumes.Clear();
        _io.Dispose();
    }
}
