using System.Runtime.InteropServices;
using FlashCheck.Windows.Io;
using FlashCheck.Windows.Native;

namespace FlashCheck.Windows.Format;

public sealed record FormatResult(bool Success, string Message);

/// <summary>
/// Форматирование тома через fmifs.dll (FormatEx) — тот же механизм, который использует
/// format.com и проводник Windows. Вызывается только после явного подтверждения пользователем.
/// </summary>
public static class VolumeFormatter
{
    private const int CommandProgress = 0;
    private const int CommandInsufficientRights = 6;
    private const int CommandFsNotSupported = 7;
    private const int CommandVolumeInUse = 8;
    private const int CommandDone = 11;
    private const int CommandClusterSizeTooSmall = 16;

    // FMIFS_MEDIA_FLAG (fmifs.h): FMIFS_REMOVABLE = 11, FMIFS_HARDDISK = 12.
    private const uint MediaRemovable = 11;
    private const uint MediaHardDisk = 12;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool FmifsCallback(int command, uint subAction, IntPtr actionInfo);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void FormatExProc(
        [MarshalAs(UnmanagedType.LPWStr)] string driveRoot,
        uint mediaFlag,
        [MarshalAs(UnmanagedType.LPWStr)] string format,
        [MarshalAs(UnmanagedType.LPWStr)] string label,
        int quickFormat,
        uint clusterSize,
        FmifsCallback callback,
        IntPtr unknown);

    /// <summary>Файловые системы, доступные для тома заданного размера.</summary>
    public static IReadOnlyList<string> AvailableFileSystems(long volumeBytes)
    {
        var list = new List<string>();
        if (volumeBytes <= 32L * 1024 * 1024 * 1024) list.Add("FAT32");
        list.Add("exFAT");
        list.Add("NTFS");
        return list;
    }

    /// <summary>Рекомендуемая файловая система: FAT32 до 32 ГиБ (стандарт SDHC), exFAT для больших.</summary>
    public static string RecommendedFileSystem(long volumeBytes) =>
        volumeBytes <= 32L * 1024 * 1024 * 1024 ? "FAT32" : "exFAT";

    /// <summary>Форматирует том (быстрое форматирование). Блокирует вызывающий поток до завершения.</summary>
    public static FormatResult Format(string driveLetter, string fileSystem, string label, bool quick, Action<int>? progress)
    {
        if (string.IsNullOrEmpty(driveLetter)) return new FormatResult(false, "не указана буква тома");
        string root = char.ToUpperInvariant(driveLetter.TrimEnd(':', '\\')[0]) + ":\\";

        IntPtr module;
        IntPtr proc;
        try
        {
            module = NativeLibrary.Load("fmifs.dll");
            proc = NativeLibrary.GetExport(module, "FormatEx");
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return new FormatResult(false, "механизм форматирования Windows недоступен: " + e.Message);
        }

        try
        {
            var formatEx = Marshal.GetDelegateForFunctionPointer<FormatExProc>(proc);
            bool reported = false;
            bool reportedSuccess = false;
            string failure = string.Empty;

            FmifsCallback callback = (command, subAction, info) =>
            {
                switch (command)
                {
                    case CommandProgress when info != IntPtr.Zero:
                        progress?.Invoke(Math.Clamp(Marshal.ReadInt32(info), 0, 100));
                        break;
                    case CommandDone:
                        reported = true;
                        reportedSuccess = subAction != 0;
                        break;
                    case CommandInsufficientRights:
                        failure = "недостаточно прав для форматирования (требуются права администратора)";
                        break;
                    case CommandVolumeInUse:
                        failure = "том занят другим процессом: закройте программы, использующие этот накопитель";
                        break;
                    case CommandFsNotSupported:
                        failure = $"файловая система {fileSystem} не поддерживается для этого тома";
                        break;
                    case CommandClusterSizeTooSmall:
                        failure = "недопустимый размер кластера для этого тома";
                        break;
                }
                return true;
            };

            uint media = NativeMethods.GetDriveType(root) == NativeMethods.DriveRemovable ? MediaRemovable : MediaHardDisk;
            formatEx(root, media, fileSystem, label ?? string.Empty, quick ? 1 : 0, 0, callback, IntPtr.Zero);
            GC.KeepAlive(callback);

            // Проверяем результат по факту: том должен читаться с запрошенной файловой системой.
            var labelBuffer = new System.Text.StringBuilder(261);
            var fsBuffer = new System.Text.StringBuilder(64);
            bool readable = NativeMethods.GetVolumeInformation(root, labelBuffer, labelBuffer.Capacity, out _, out _, out _, fsBuffer, fsBuffer.Capacity);
            bool matches = readable && string.Equals(fsBuffer.ToString(), fileSystem, StringComparison.OrdinalIgnoreCase);

            if (matches) return new FormatResult(true, $"том отформатирован: {fileSystem}");
            if (failure.Length > 0) return new FormatResult(false, failure);
            if (reported && !reportedSuccess) return new FormatResult(false, "Windows не смогла отформатировать том");
            if (readable) return new FormatResult(false, $"после форматирования файловая система: {fsBuffer} (ожидалась {fileSystem})");
            return new FormatResult(false, "форматирование не завершено: том не читается");
        }
        finally
        {
            NativeLibrary.Free(module);
        }
    }
}
