using System.Diagnostics;
using FlashCheck.Core.Devices;
using FlashCheck.Core.Engine;
using FlashCheck.Core.Models;
using FlashCheck.Core.TestData;

namespace FlashCheck.Core.Engine;

/// <summary>Вспомогательные операции стратегий.</summary>
public static class StrategyHelpers
{
    /// <summary>Размер тестового блока, выровненный вниз по размеру сектора (не меньше минимума).</summary>
    public static int BlockFor(DiagnosticOptions options, int sectorSize)
    {
        sectorSize = Math.Max(1, sectorSize);
        int block = Math.Max(TestBlockBuilder.MinBlockSize, options.BlockSizeBytes);
        return Math.Max(sectorSize, block / sectorSize * sectorSize);
    }

    public static int ReadExactly(Stream stream, byte[] buffer, int count)
    {
        int done = 0;
        while (done < count)
        {
            int n = stream.Read(buffer, done, count - done);
            if (n <= 0) break;
            done += n;
        }
        return done;
    }

    public static bool IsGone(Exception exception) =>
        exception is IOException or UnauthorizedAccessException &&
        IoErrors.IsDeviceGone(IoErrors.Win32Code(exception));

    /// <summary>Преобразует ошибку файлового ввода-вывода в DeviceGoneException, если устройство исчезло.</summary>
    public static void ThrowIfGone(Exception exception)
    {
        if (IsGone(exception)) throw new DeviceGoneException(IoErrors.Win32Code(exception));
    }
}

/// <summary>Read-only проверка файловой системы: ничего не исправляет и не изменяет.</summary>
public static class FileSystemProbe
{
    /// <summary>Результат обхода: отчёт плюс служебные сведения, которые не попадают в историю (пути файлов).</summary>
    public sealed record ScanOutcome(FileSystemReport Report, IReadOnlyList<string> Errors, IReadOnlyList<(string Path, long Length)> LargestFiles);

    private const int LargestFilesKept = 64;

    /// <summary>
    /// Обходит дерево каталогов, читая только метаданные. Повреждённые каталоги и ошибки чтения
    /// метаданных фиксируются как ошибки файловой системы. Обход ограничен по времени.
    /// </summary>
    public static ScanOutcome Scan(string? root, TimeSpan budget, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            return new ScanOutcome(new FileSystemReport { Accessible = false }, [], []);

        var errors = new List<string>();
        var largest = new List<(string Path, long Length)>();
        var pending = new Stack<string>();
        pending.Push(root);
        long entries = 0;
        int directories = 0, files = 0;
        bool timedOut = false;
        var sw = Stopwatch.StartNew();
        var enumeration = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            directories++;
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory, "*", enumeration))
                {
                    entries++;
                    try
                    {
                        var attributes = File.GetAttributes(entry);
                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            pending.Push(entry);
                        }
                        else
                        {
                            files++;
                            long length = new FileInfo(entry).Length;
                            if (largest.Count < LargestFilesKept || length > largest[^1].Length)
                            {
                                largest.Add((entry, length));
                                largest.Sort(static (a, b) => b.Length.CompareTo(a.Length));
                                if (largest.Count > LargestFilesKept) largest.RemoveAt(largest.Count - 1);
                            }
                        }
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        StrategyHelpers.ThrowIfGone(e);
                        if (e is IOException) errors.Add(IoErrors.Describe(e));
                    }
                    if (sw.Elapsed > budget)
                    {
                        timedOut = true;
                        break;
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                StrategyHelpers.ThrowIfGone(e);
                if (e is IOException) errors.Add(IoErrors.Describe(e) + " — каталог не читается");
            }
            if (timedOut) break;
        }

        var report = new FileSystemReport
        {
            Accessible = true,
            EntriesScanned = entries,
            DirectoriesScanned = directories,
            FilesFound = files,
            ScanTimedOut = timedOut,
        };
        return new ScanOutcome(report, errors, largest);
    }

    /// <summary>
    /// Проверяет загрузочный сектор: сигнатура 0x55AA и метка файловой системы.
    /// Возвращает null, если файловая система приложению неизвестна и сверять не с чем.
    /// </summary>
    public static bool? CheckBootSector(IRawDevice raw, string? fileSystem, out string detail)
    {
        int sector = Math.Min(4096, Math.Max(512, raw.SectorSize));
        var buffer = new byte[sector];
        var r = raw.Read(0, buffer, sector);
        if (!r.Success)
        {
            detail = "загрузочный сектор не читается: " + (r.ErrorMessage ?? IoErrors.Describe(r.Win32Error));
            return false;
        }
        if (buffer[510] != 0x55 || buffer[511] != 0xAA)
        {
            detail = "сигнатура загрузочного сектора отсутствует: файловая система повреждена";
            return false;
        }

        string fs = (fileSystem ?? string.Empty).ToUpperInvariant();
        string Tag(int offset) => System.Text.Encoding.ASCII.GetString(buffer, offset, 8);
        bool? valid = fs switch
        {
            "EXFAT" => Tag(3) == "EXFAT   ",
            "NTFS" => Tag(3) == "NTFS    ",
            "FAT32" => Tag(82) == "FAT32   ",
            "FAT" or "FAT16" => Tag(54) is "FAT16   " or "FAT     ",
            _ => null,
        };
        detail = valid == false
            ? $"загрузочный сектор не соответствует файловой системе {fs}: структура тома повреждена"
            : string.Empty;
        return valid;
    }
}
