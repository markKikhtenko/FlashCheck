using System.Text;
using FlashCheck.Core.Devices;
using FlashCheck.Core.Engine;
using FlashCheck.Windows.Native;

namespace FlashCheck.Windows.Io;

/// <summary>
/// Файловый том Windows для безопасных режимов. Приложение создаёт тестовые файлы только
/// в собственном каталоге FlashCheckTests с маркером и никогда не трогает остальные данные.
/// Тестовые файлы открываются без кэширования, чтобы запись и чтение шли напрямую на носитель.
/// </summary>
public sealed class VolumeFileVolume : ITestFileVolume
{
    private readonly string _root;
    private readonly string _testDirectory;
    private readonly string _fileSystem;

    public string VolumeName { get; }
    public string? RootPath => _root;
    public long CapacityBytes { get; }
    public int SectorSize { get; }
    public bool UsesUnbufferedIo { get; }

    public VolumeFileVolume(string driveRoot, string? labelOverride = null)
    {
        _root = driveRoot.EndsWith('\\') ? driveRoot : driveRoot + "\\";
        _testDirectory = Path.Combine(_root, TestFileNames.TestDirectory);

        string label = labelOverride ?? string.Empty;
        var labelBuffer = new StringBuilder(261);
        var fsBuffer = new StringBuilder(64);
        uint flags = 0;
        if (NativeMethods.GetVolumeInformation(_root, labelBuffer, labelBuffer.Capacity, out _, out _, out flags, fsBuffer, fsBuffer.Capacity))
        {
            if (labelOverride is null) label = labelBuffer.ToString();
        }
        _fileSystem = fsBuffer.ToString();

        NativeMethods.GetDiskFreeSpaceEx(_root, out _, out long total, out _);
        CapacityBytes = total;

        int sector = 512;
        if (NativeMethods.GetDiskFreeSpace(_root, out _, out uint bytesPerSector, out _, out _) && bytesPerSector is >= 512 and <= 65536)
            sector = (int)bytesPerSector;
        SectorSize = sector;
        UsesUnbufferedIo = true;
        VolumeName = string.IsNullOrWhiteSpace(label) ? $"{_root.TrimEnd('\\')} ({_fileSystem})" : $"{label} ({_root.TrimEnd('\\')}, {_fileSystem})";

        Directory.CreateDirectory(_testDirectory);
        string marker = Path.Combine(_testDirectory, TestFileNames.MarkerFile);
        if (!File.Exists(marker)) File.WriteAllText(marker, TestFileNames.MarkerContent);
    }

    public long FreeBytes
    {
        get
        {
            return NativeMethods.GetDiskFreeSpaceEx(_root, out _, out _, out long free) ? free : 0;
        }
    }

    private string PathOf(long index) => Path.Combine(_testDirectory, TestFileNames.FileNameFor(index));

    public Stream CreateTestFile(long index)
    {
        string path = PathOf(index);
        if (File.Exists(path)) File.Delete(path);
        var stream = UnbufferedFileStream.TryCreateNew(path, SectorSize, unbuffered: true);
        if (stream is not null) return stream;
        int error = AlignedFileIo.LastOpenError;
        if (error is 1 or 50 or 87)
        {
            // Файловая система не поддерживает небуферизованный доступ — работаем через кэш.
            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.WriteThrough);
        }
        throw TestFileNames.CreateException(error, IoErrors.Describe(error));
    }

    public string GetTestFilePath(long index) => PathOf(index);

    public Stream OpenTestFile(string path, bool readWrite = false)
    {
        var stream = UnbufferedFileStream.TryOpen(path, SectorSize, readWrite, unbuffered: true);
        if (stream is not null) return stream;
        int error = AlignedFileIo.LastOpenError;
        if (error is 1 or 50 or 87)
            return new FileStream(path, FileMode.Open, readWrite ? FileAccess.ReadWrite : FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.WriteThrough);
        throw TestFileNames.CreateException(error, IoErrors.Describe(error));
    }

    public IEnumerable<string> EnumerateTestFiles()
    {
        if (!Directory.Exists(_testDirectory)) return [];
        try
        {
            return Directory.EnumerateFiles(_testDirectory, TestFileNames.SearchPattern).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public void DeleteTestFile(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    public void DeleteAllTestFiles()
    {
        foreach (var file in EnumerateTestFiles())
        {
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        RemoveDirectoryIfOurs(_testDirectory);
    }

    /// <summary>
    /// Удаляет оставшийся после сбоя каталог тестов. Удаляются только файлы по шаблону имени
    /// и только при наличии маркера приложения — чужие данные не затрагиваются.
    /// </summary>
    public static void CleanupStale(string driveRoot)
    {
        string root = driveRoot.EndsWith('\\') ? driveRoot : driveRoot + "\\";
        string directory = Path.Combine(root, TestFileNames.TestDirectory);
        if (!Directory.Exists(directory)) return;
        string marker = Path.Combine(directory, TestFileNames.MarkerFile);
        if (!File.Exists(marker)) return;
        foreach (var file in Directory.EnumerateFiles(directory))
        {
            string name = Path.GetFileName(file);
            if (TestFileNames.IsTestFile(name) || name.Equals(TestFileNames.MarkerFile, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        RemoveDirectoryIfOurs(directory);
    }

    private static void RemoveDirectoryIfOurs(string directory)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                string name = Path.GetFileName(entry);
                if (!TestFileNames.IsTestFile(name) && !name.Equals(TestFileNames.MarkerFile, StringComparison.OrdinalIgnoreCase))
                    return; // внутри что-то чужое — каталог не трогаем
            }
            string marker = Path.Combine(directory, TestFileNames.MarkerFile);
            if (File.Exists(marker)) File.Delete(marker);
            if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Каталог останется до следующей очистки — это не влияет на результат проверки.
        }
    }

    public void Dispose() => DeleteAllTestFiles();
}
