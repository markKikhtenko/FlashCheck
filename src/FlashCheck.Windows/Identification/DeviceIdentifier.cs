using FlashCheck.Core.Models;
using FlashCheck.Core.Safety;
using FlashCheck.Windows.Native;

namespace FlashCheck.Windows.Identification;

/// <summary>
/// Сбор идентификационных сведений о накопителях: WMI/CIM (диски и разделы), Win32 (тома),
/// IOCTL (сопоставление тома физическому диску). Отсутствие серийного номера или SMART —
/// нормальная ситуация для устройств через кардридеры и не считается неисправностью.
/// </summary>
public static class DeviceIdentifier
{
    private static readonly Guid GptEfiSystem = new("c12a7328-f81f-11d2-ba4b-00a0c93ec93b");
    private static readonly Guid GptRecovery = new("de94bba4-06d1-4d40-a16a-bfd50179d6ac");

    /// <summary>Все накопители: по одной записи на смонтированный том плюс съёмные диски без тома.</summary>
    public static List<DeviceInfo> Discover()
    {
        var disks = StorageInventory.QueryDisks();
        var partitions = StorageInventory.QueryPartitions();
        char systemDrive = char.ToUpperInvariant(Path.GetPathRoot(Environment.SystemDirectory) is { Length: > 0 } r ? r[0] : 'C');
        var systemDiskNumbers = NativeMethods.GetDiskNumbersOfVolume(systemDrive);
        var pageFileLetters = PageFileDetector.GetLetters();

        var devices = new List<DeviceInfo>();
        var disksWithLetters = new HashSet<int>();
        foreach (char letter in NativeMethods.GetDriveLetters())
        {
            string root = letter + ":\\";
            uint driveType = NativeMethods.GetDriveType(root);
            if (driveType is NativeMethods.DriveRemote or NativeMethods.DriveCdRom or NativeMethods.DriveRamDisk or 1) continue;
            var device = IdentifyLetter(letter, disks, partitions, systemDiskNumbers, pageFileLetters);
            if (device is null) continue;
            if (device.PhysicalDriveNumber is { } n) disksWithLetters.Add(n);
            devices.Add(device);
        }

        // Съёмные диски без смонтированного тома: не отформатированы, RAW или с нечитаемой файловой системой.
        foreach (var disk in disks.Values)
        {
            if (disksWithLetters.Contains(disk.Number)) continue;
            if (disk.BusType is not { } bus || !SafetyRules.IsRemovableBus((DeviceBusType)bus)) continue;
            devices.Add(Build(null, 0, disk, disk.Number, partitions, systemDiskNumbers, pageFileLetters, null));
        }
        return devices;
    }

    /// <summary>Сведения о томе с указанной буквой; null — том не существует.</summary>
    public static DeviceInfo? IdentifyLetter(char letter) =>
        IdentifyLetter(letter, StorageInventory.QueryDisks(), StorageInventory.QueryPartitions(),
            NativeMethods.GetDiskNumbersOfVolume(char.ToUpperInvariant(Path.GetPathRoot(Environment.SystemDirectory) is { Length: > 0 } r ? r[0] : 'C')),
            PageFileDetector.GetLetters());

    private static DeviceInfo? IdentifyLetter(char letter, Dictionary<int, DiskFacts> disks, List<PartitionFacts> partitions,
        List<int> systemDiskNumbers, HashSet<char> pageFileLetters)
    {
        letter = char.ToUpperInvariant(letter);
        string root = letter + ":\\";
        uint driveType = NativeMethods.GetDriveType(root);
        if (driveType is NativeMethods.DriveRemote or NativeMethods.DriveCdRom or NativeMethods.DriveRamDisk or 1) return null;

        var diskNumbers = NativeMethods.GetDiskNumbersOfVolume(letter);
        DiskFacts? disk = null;
        foreach (int number in diskNumbers)
        {
            if (disks.TryGetValue(number, out var facts)) { disk = facts; break; }
        }
        if (disk is null && disks.Count > 0 && diskNumbers.Count > 0)
        {
            // Диска нет в WMI (например, том на виртуальном устройстве): минимальные сведения.
            disk = new DiskFacts { Number = diskNumbers[0] };
        }
        var volume = VolumeFacts.Query(root);
        return Build(letter, driveType, disk, diskNumbers.Count > 0 ? diskNumbers[0] : null, partitions, systemDiskNumbers, pageFileLetters, volume);
    }

    /// <summary>Повторная идентификация выбранного устройства непосредственно перед работой с ним.</summary>
    public static DeviceInfo? Reidentify(DeviceInfo selected)
    {
        if (selected.DriveLetter is { Length: 1 } letter)
        {
            var current = IdentifyLetter(letter[0]);
            if (current is not null) return current;
        }
        if (selected.PhysicalDriveNumber is { } number)
        {
            return Discover().FirstOrDefault(d => d.PhysicalDriveNumber == number);
        }
        return null;
    }

    private static DeviceInfo Build(char? letter, uint driveType, DiskFacts? disk, int? diskNumber,
        List<PartitionFacts> partitions, List<int> systemDiskNumbers, HashSet<char> pageFileLetters, VolumeFacts? volume)
    {
        int busValue = disk?.BusType ?? (driveType == NativeMethods.DriveRemovable ? (int)DeviceBusType.Usb : -1);
        var bus = Enum.IsDefined(typeof(DeviceBusType), busValue) && busValue >= 0 ? (DeviceBusType)busValue : DeviceBusType.Unknown;
        bool removableBus = SafetyRules.IsRemovableBus(bus);

        bool isSystemDisk = (disk?.IsBoot ?? false) || (disk?.IsSystem ?? false)
            || (diskNumber is { } sn && systemDiskNumbers.Contains(sn));

        bool hasSystemPartitions = false;
        if (diskNumber is { } dn)
        {
            foreach (var partition in partitions)
            {
                if (partition.DiskNumber != dn) continue;
                if (partition.IsBoot || partition.IsSystem || partition.GptType == GptEfiSystem
                    || partition.GptType == GptRecovery || partition.MbrType == 0x27)
                {
                    hasSystemPartitions = true;
                }
            }
        }
        if (letter is { } pl && pageFileLetters.Contains(pl)) hasSystemPartitions = true;

        bool removableMedia = driveType == NativeMethods.DriveRemovable
            || (disk?.MediaType?.Contains("Removable", StringComparison.OrdinalIgnoreCase) ?? false);
        DeviceKind kind = bus switch
        {
            DeviceBusType.Sd or DeviceBusType.Mmc => DeviceKind.SdCard,
            DeviceBusType.Usb or DeviceBusType.Ieee1394 => removableMedia ? DeviceKind.UsbFlashDrive : DeviceKind.ExternalDisk,
            _ => DeviceKind.InternalDisk,
        };

        long capacity = disk is { Size: > 0 } ? disk.Size : volume?.Total ?? 0;
        int logicalSector = disk is { LogicalSector: > 0 } ? disk.LogicalSector
            : volume is { BytesPerSector: > 0 } ? volume.BytesPerSector : 512;
        int physicalSector = disk is { PhysicalSector: > 0 } ? disk.PhysicalSector : logicalSector;

        string? product = disk?.Model ?? disk?.FriendlyName;
        if (string.IsNullOrWhiteSpace(product)) product = volume?.Label;

        string devicePath = diskNumber is { } n ? $@"\\.\PhysicalDrive{n}" : letter is { } l ? $@"\\.\{l}:" : string.Empty;
        string identityKey = $"pd={diskNumber?.ToString() ?? "-"};pnp={disk?.PnpDeviceId ?? "-"};letter={letter?.ToString() ?? "-"}";

        return new DeviceInfo
        {
            IdentityKey = identityKey,
            DevicePath = devicePath,
            PhysicalDriveNumber = diskNumber,
            DriveLetter = letter?.ToString(),
            Vendor = null,
            Product = product,
            Revision = disk?.Firmware,
            SerialNumber = disk?.Serial,
            VolumeSerial = volume?.Serial,
            ReportedCapacityBytes = capacity,
            FreeBytes = volume?.Free,
            FileSystem = string.IsNullOrEmpty(volume?.FileSystem) ? null : volume!.FileSystem,
            VolumeLabel = volume?.Label,
            BusType = bus,
            Kind = kind,
            BytesPerLogicalSector = logicalSector,
            BytesPerPhysicalSector = physicalSector,
            HasSystemPartitions = hasSystemPartitions,
            IsSystemDisk = isSystemDisk,
            IsReadOnly = (disk?.IsReadOnly ?? false) || (volume?.ReadOnly ?? false),
            Smart = null,
            PnpDeviceId = disk?.PnpDeviceId,
        };
    }

    /// <summary>SMART заполняется отдельно: чтение атрибутов требует прав на чтение диска.</summary>
    public static DeviceInfo WithSmart(DeviceInfo info, IReadOnlyList<SmartAttribute>? smart) => info with { Smart = smart };
}
