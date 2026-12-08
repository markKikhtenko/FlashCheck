using FlashCheck.Core.Devices;
using FlashCheck.Core.Models;
using FlashCheck.Core.Safety;
using FlashCheck.Windows.Identification;
using FlashCheck.Windows.Io;
using FlashCheck.Windows.Native;

namespace FlashCheck.Windows.Access;

/// <summary>
/// Доступ к реальному накопителю Windows: сырой ввод-вывод и файловый том.
/// Повторная проверка идентичности перед записью выполняется заново опрашивая систему.
/// </summary>
public sealed class WindowsDeviceAccess : IDeviceAccess
{
    public WindowsDeviceAccess(DeviceInfo info) => Info = info;

    public DeviceInfo Info { get; }

    /// <summary>Причина, по которой сырой доступ открыть не удалось (для сообщения пользователю).</summary>
    public string? LastRawError { get; private set; }

    public IRawDevice? TryOpenRaw(bool forWrite)
    {
        LastRawError = null;
        if (forWrite)
        {
            if (Info.PhysicalDriveNumber is not { } disk)
            {
                LastRawError = "неизвестен номер физического диска";
                return null;
            }
            var opened = RawBlockDevice.TryOpen($@"\\.\PhysicalDrive{disk}", forWrite: true);
            if (opened.Device is null) LastRawError = opened.Message;
            return opened.Device;
        }

        // Чтение: сначала том (его обычно разрешено открывать без прав администратора), затем весь диск.
        if (Info.DriveLetter is { Length: 1 } letter)
        {
            string root = letter + ":\\";
            long volumeSize = NativeMethods.GetDiskFreeSpaceEx(root, out _, out long total, out _) ? total : 0;
            if (volumeSize > 0)
            {
                var byVolume = RawBlockDevice.TryOpen($@"\\.\{letter}:", forWrite: false, capacityBytes: volumeSize);
                if (byVolume.Device is not null) return byVolume.Device;
                LastRawError = byVolume.Message;
            }
        }
        if (Info.PhysicalDriveNumber is { } number)
        {
            var byDisk = RawBlockDevice.TryOpen($@"\\.\PhysicalDrive{number}", forWrite: false);
            if (byDisk.Device is not null) return byDisk.Device;
            LastRawError = byDisk.Message;
        }
        return null;
    }

    public ITestFileVolume? TryOpenVolume()
    {
        if (Info.DriveLetter is not { Length: 1 } letter) return null;
        string root = letter + ":\\";
        if (!Directory.Exists(root)) return null;
        return new VolumeFileVolume(root);
    }

    public bool VerifyIdentityUnchanged(DeviceInfo snapshot)
    {
        try
        {
            var current = DeviceIdentifier.Reidentify(snapshot);
            if (current is null) return false;
            return SafetyRules.IsSameDevice(snapshot, current);
        }
        catch (Exception e) when (e is System.Management.ManagementException or UnauthorizedAccessException or IOException or InvalidOperationException)
        {
            return false; // не смогли убедиться, что это то же устройство, — запись запрещаем
        }
    }

    public void CleanupTestFiles()
    {
        if (Info.DriveLetter is { Length: 1 } letter)
        {
            string root = letter + ":\\";
            if (Directory.Exists(root)) VolumeFileVolume.CleanupStale(root);
        }
    }

    public void Dispose()
    {
    }
}
