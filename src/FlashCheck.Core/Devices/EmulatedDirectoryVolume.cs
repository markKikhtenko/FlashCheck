using FlashCheck.Core.Engine;
using FlashCheck.Core.Models;

namespace FlashCheck.Core.Devices;

/// <summary>Имена собственных тестовых файлов приложения. Файлы с другими именами никогда не удаляются.</summary>
public static class TestFileNames
{
    public const string Prefix = "FlashCheck_";
    public const string Extension = ".fcbin";
    public const string SearchPattern = "FlashCheck_*.fcbin";

    /// <summary>Каталог для тестовых файлов на реальном томе.</summary>
    public const string TestDirectory = "FlashCheckTests";

    public const string MarkerFile = "FlashCheck.marker";
    public const string MarkerContent = "FlashCheck test data. Safe to delete. v1";

    public static string FileNameFor(long index) => $"{Prefix}{index}{Extension}";

    public static bool IsTestFile(string fileName)
    {
        if (!fileName.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ||
            !fileName.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
            return false;
        return long.TryParse(fileName.AsSpan(Prefix.Length, fileName.Length - Prefix.Length - Extension.Length), out _);
    }

    public static long? ParseIndex(string path)
    {
        var name = Path.GetFileName(path);
        return IsTestFile(name)
            ? long.Parse(name.AsSpan(Prefix.Length, name.Length - Prefix.Length - Extension.Length))
            : null;
    }

    private static int Hr(int code) => unchecked((int)0x80070000 | code);

    /// <summary>Исключение ввода-вывода с явным кодом Win32 для эмулируемых ошибок.</summary>
    public static Exception CreateException(int code, string message) => new Engine.IoFlashException(message, code);
}

/// <summary>
/// Эмуляция тома на основе реального каталога (во временной папке): проверяет работу
/// файловых режимов и очистку на настоящей файловой системе. Квота задаёт «свободное место».
/// Файлы, не созданные приложением, не затрагиваются.
/// </summary>
public sealed class EmulatedDirectoryVolume : ITestFileVolume
{
    private readonly long _capacityBytes;
    private readonly long _usedByOtherFiles;
    private readonly long? _writeErrorAfterBytes;
    private readonly HashSet<long> _corruptFileIndexes;
    private readonly bool _corruptAllFiles;
    private long _ownedBytes;

    public string VolumeName { get; }
    public string RootPath { get; }
    public string Directory { get; }
    public bool UsesUnbufferedIo => false;
    public int SectorSize => 4096;

    public long CapacityBytes => _capacityBytes;

    public long FreeBytes
    {
        get { lock (this) return Math.Max(0, _capacityBytes - _usedByOtherFiles - _ownedBytes); }
    }

    public EmulatedDirectoryVolume(
        long capacityBytes,
        long usedByOtherFiles = 0,
        string? directory = null,
        string volumeName = "Эмулятор тома (каталог)",
        long? writeErrorAfterBytes = null,
        IReadOnlyCollection<long>? corruptFileIndexes = null,
        bool corruptAllFiles = false)
    {
        _capacityBytes = capacityBytes;
        _usedByOtherFiles = usedByOtherFiles;
        _writeErrorAfterBytes = writeErrorAfterBytes;
        _corruptFileIndexes = corruptFileIndexes?.ToHashSet() ?? [];
        _corruptAllFiles = corruptAllFiles;
        VolumeName = volumeName;
        Directory = directory ?? Path.Combine(Path.GetTempPath(), "flashcheck-emu-" + Guid.NewGuid().ToString("N"));
        RootPath = Directory;
        System.IO.Directory.CreateDirectory(Directory);
    }

    private string PathOf(long index) => Path.Combine(Directory, TestFileNames.FileNameFor(index));

    public Stream CreateTestFile(long index)
    {
        var path = PathOf(index);
        lock (this)
        {
            if (File.Exists(path)) File.Delete(path);
            return new FaultStream(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None), this, index);
        }
    }

    public string GetTestFilePath(long index) => PathOf(index);

    public Stream OpenTestFile(string path, bool readWrite = false)
    {
        var index = TestFileNames.ParseIndex(path) ?? -1;
        return new FaultStream(new FileStream(path, FileMode.Open, readWrite ? FileAccess.ReadWrite : FileAccess.Read, FileShare.Read), this, index);
    }

    public IEnumerable<string> EnumerateTestFiles() =>
        System.IO.Directory.EnumerateFiles(Directory, TestFileNames.SearchPattern);

    public void DeleteTestFile(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    public void DeleteAllTestFiles()
    {
        foreach (var f in EnumerateTestFiles().ToList())
        {
            try { File.Delete(f); } catch (IOException) { }
        }
        lock (this) _ownedBytes = 0;
    }

    internal bool ShouldCorrupt(long index) => _corruptAllFiles || _corruptFileIndexes.Contains(index);

    internal void OnWritten(long bytes)
    {
        lock (this) _ownedBytes += bytes;
    }

    internal void CheckWriteFault()
    {
        if (_writeErrorAfterBytes is { } limit && _ownedBytes > limit)
            throw TestFileNames.CreateException(IoErrors.IoDevice, "эмуляция: ошибка устройства ввода-вывода при записи");
    }

    public void Dispose()
    {
        try
        {
            if (System.IO.Directory.Exists(Directory)) System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed class FaultStream(FileStream inner, EmulatedDirectoryVolume owner, long index) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = inner.Read(buffer, offset, count);
            if (owner.ShouldCorrupt(index))
            {
                for (int i = 0; i < n; i++) buffer[offset + i] = (byte)(buffer[offset + i] ^ 0x5A);
            }
            return n;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            owner.CheckWriteFault();
            inner.Write(buffer, offset, count);
            owner.OnWritten(count);
        }

        public override void Flush() => inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
