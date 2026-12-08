using System.Runtime.InteropServices;
using FlashCheck.Core.Engine;
using FlashCheck.Windows.Io;
using FlashCheck.Windows.Native;

namespace FlashCheck.Windows.Format;

/// <summary>
/// Подготовка накопителя после разрушительной проверки: запись таблицы разделов MBR с одним
/// разделом, ожидание появления тома и его форматирование. Размер раздела можно ограничить
/// подтверждённой ёмкостью, чтобы поддельный накопитель оставался пригодным к использованию.
/// </summary>
public static class DiskPreparer
{
    public const long PartitionAlignmentBytes = 1024 * 1024; // 1 МиБ, LBA 2048

    public sealed record PrepareResult(bool Success, string Message, char? DriveLetter);

    /// <summary>
    /// Собирает загрузочный сектор MBR: один несистемный раздел типа 0x07 (NTFS/exFAT/FAT32),
    /// выровненный по 1 МиБ. Чистая функция — покрыта тестами.
    /// </summary>
    public static byte[] BuildMbr(long diskBytes, long partitionBytes, uint diskSignature)
    {
        if (diskBytes < 4L * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(diskBytes), "диск слишком мал");
        long maxSize = Math.Min(diskBytes, 2L * 1024 * 1024 * 1024 * 1024); // предел MBR — 2 ТиБ
        long size = Math.Clamp(partitionBytes, 1024 * 1024, maxSize);
        size -= size % PartitionAlignmentBytes;
        if (size < PartitionAlignmentBytes) size = PartitionAlignmentBytes;

        long totalSectors = size / 512;
        long partitionSectors = Math.Min(totalSectors - 2048, 0xFFFFFFFFL);

        var mbr = new byte[512];
        BitConverter.GetBytes(diskSignature).CopyTo(mbr, 440);
        const int entry = 446;
        mbr[entry + 0] = 0x00;                                   // не загрузочный
        mbr[entry + 1] = 0x20; mbr[entry + 2] = 0x21; mbr[entry + 3] = 0x00; // CHS начала: цилиндр 0, головка 32, сектор 33
        mbr[entry + 4] = 0x07;                                   // тип: NTFS/exFAT/FAT32
        mbr[entry + 5] = 0xFE; mbr[entry + 6] = 0xFF; mbr[entry + 7] = 0xFF; // CHS конца (максимум)
        BitConverter.GetBytes(2048u).CopyTo(mbr, entry + 8);
        BitConverter.GetBytes((uint)partitionSectors).CopyTo(mbr, entry + 12);
        mbr[510] = 0x55;
        mbr[511] = 0xAA;
        return mbr;
    }

    /// <summary>
    /// Создаёт на диске один раздел и форматирует его. Требует прав администратора.
    /// partitionBytes — размер раздела; для поддельного накопителя передаётся подтверждённая ёмкость.
    /// </summary>
    public static PrepareResult CreatePartitionAndFormat(int diskNumber, long diskBytes, long partitionBytes,
        string fileSystem, string label, Action<string>? progress, CancellationToken ct)
    {
        if (!Safety.ElevationHelper.IsElevated())
            return new PrepareResult(false, "для подготовки накопителя нужны права администратора", null);

        string path = $@"\\.\PhysicalDrive{diskNumber}";
        var lettersBefore = NativeMethods.GetDriveLetters().ToHashSet();

        progress?.Invoke("Запись таблицы разделов…");
        var io = AlignedFileIo.TryOpen(path, write: true, unbuffered: true, NativeMethods.OpenExisting, stagingSize: 64 * 1024);
        if (io is null)
            return new PrepareResult(false, "не удалось открыть диск для записи: " + IoErrors.Describe(AlignedFileIo.LastOpenError), null);
        try
        {
            uint signature = (uint)Random.Shared.Next(1, int.MaxValue);
            byte[] mbr;
            try
            {
                mbr = BuildMbr(diskBytes, partitionBytes, signature);
            }
            catch (ArgumentOutOfRangeException e)
            {
                return new PrepareResult(false, e.Message, null);
            }
            if (io.WriteAt(0, mbr, 0, mbr.Length) != mbr.Length)
                return new PrepareResult(false, "не удалось записать таблицу разделов: " + IoErrors.Describe(io.LastError), null);
            io.Flush();
            NativeMethods.Ioctl(io.Handle, NativeMethods.IoctlDiskUpdateProperties, null, 16, out _, out _);
        }
        finally
        {
            io.Dispose();
        }

        // Windows обнаруживает новый том асинхронно: ждём букву диска, при необходимости назначаем сами.
        progress?.Invoke("Ожидание тома…");
        char? letter = WaitForDriveLetter(diskNumber, lettersBefore, TimeSpan.FromSeconds(20), ct);
        if (letter is null)
            return new PrepareResult(false, "раздел создан, но Windows не назначила ему букву диска. Переподключите накопитель и отформатируйте его средствами Windows", null);

        progress?.Invoke($"Форматирование {letter}: ({fileSystem})…");
        var formatted = VolumeFormatter.Format(letter.Value.ToString(), fileSystem, label, quick: true,
            p => progress?.Invoke($"Форматирование {letter}: ({fileSystem})… {p} %"));
        return new PrepareResult(formatted.Success, formatted.Message, letter);
    }

    private static char? WaitForDriveLetter(int diskNumber, HashSet<char> knownLetters, TimeSpan timeout, CancellationToken ct)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        DateTime assignManuallyAt = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        bool triedAssign = false;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            foreach (char letter in NativeMethods.GetDriveLetters())
            {
                if (knownLetters.Contains(letter)) continue;
                if (NativeMethods.GetDiskNumbersOfVolume(letter).Contains(diskNumber)) return letter;
            }
            // Windows не назначила букву автоматически — назначаем первую свободную сами.
            if (!triedAssign && DateTime.UtcNow >= assignManuallyAt)
            {
                triedAssign = true;
                var taken = NativeMethods.GetDriveLetters();
                char free = Enumerable.Range('D', 'Z' - 'D' + 1).Select(c => (char)c).FirstOrDefault(c => !taken.Contains(c));
                if (free != default && TryAssignLetter(diskNumber, free)) return free;
            }
            Thread.Sleep(300);
        }
        return null;
    }

    private static bool TryAssignLetter(int diskNumber, char letter)
    {
        try
        {
            var name = new System.Text.StringBuilder(64);
            IntPtr find = NativeMethods.FindFirstVolume(name, name.Capacity);
            if (find == new IntPtr(-1) || find == IntPtr.Zero) return false;
            try
            {
                do
                {
                    string volume = name.ToString();
                    if (VolumeIsOnDisk(volume, diskNumber))
                    {
                        if (!IsMounted(volume) && NativeMethods.SetVolumeMountPoint(letter + ":\\", volume)) return true;
                    }
                }
                while (NativeMethods.FindNextVolume(find, name, name.Capacity));
            }
            finally
            {
                NativeMethods.FindVolumeClose(find);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DllNotFoundException)
        {
        }
        return false;
    }

    private static bool IsMounted(string volumeGuidPath)
    {
        var paths = new char[1024];
        if (!NativeMethods.GetVolumePathNamesForVolumeName(volumeGuidPath, paths, paths.Length, out int length)) return false;
        return length > 1; // кроме завершающего нуля есть хотя бы одна точка монтирования
    }

    private static bool VolumeIsOnDisk(string volumeGuidPath, int diskNumber)
    {
        string path = volumeGuidPath.TrimEnd('\\');
        using var handle = AlignedFileIo.OpenHandle(path, 0, 0, NativeMethods.OpenExisting);
        if (handle.IsInvalid) return false;
        if (!NativeMethods.Ioctl(handle, NativeMethods.IoctlVolumeGetVolumeDiskExtents, null, 512, out var extents, out _) || extents.Length < 8)
            return false;
        int count = BitConverter.ToInt32(extents, 0);
        for (int i = 0; i < count; i++)
        {
            int at = 8 + i * 24;
            if (at + 4 <= extents.Length && BitConverter.ToInt32(extents, at) == diskNumber) return true;
        }
        return false;
    }
}
