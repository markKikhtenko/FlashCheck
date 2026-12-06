using FlashCheck.Core.Models;

namespace FlashCheck.Core.Devices;

/// <summary>Результат одной блочной операции.</summary>
public readonly record struct BlockIoResult(bool Success, int Win32Error, int TransferredBytes, string? ErrorMessage = null)
{
    public static BlockIoResult Ok(long bytes) => new(true, 0, (int)Math.Min(int.MaxValue, bytes));
    public static BlockIoResult Fail(int win32Error, string? message = null) => new(false, win32Error, 0, message);
}

/// <summary>
/// Блочный доступ к накопителю по смещениям. Реализации: эмулятор (тесты и демонстрация),
/// Windows-слой (сырой небуферизованный доступ к тому или физическому диску).
/// </summary>
public interface IRawDevice : IDisposable
{
    /// <summary>Адресуемый объём, который сообщает устройство.</summary>
    long CapacityBytes { get; }

    int SectorSize { get; }

    string DevicePath { get; }

    bool CanWrite { get; }

    /// <summary>Читает count байт (кратно сектору) по смещению (кратно сектору).</summary>
    BlockIoResult Read(long byteOffset, byte[] buffer, int count);

    BlockIoResult Write(long byteOffset, byte[] buffer, int count);

    void Flush();
}

/// <summary>
/// Файловый том для безопасных режимов: приложение создаёт только собственные тестовые файлы
/// с распознаваемым именем и никогда не изменяет существующие данные пользователя.
/// </summary>
public interface ITestFileVolume : IDisposable
{
    string VolumeName { get; }

    /// <summary>Корневой каталог тома (для read-only проверки файловой системы); null — недоступен.</summary>
    string? RootPath { get; }

    long CapacityBytes { get; }

    long FreeBytes { get; }

    int SectorSize { get; }

    /// <summary>Файловый ввод-вывод идёт в обход кэша ОС (небуферизованный).</summary>
    bool UsesUnbufferedIo { get; }

    /// <summary>Создаёт новый тестовый файл с последовательным номером index (поток для записи).</summary>
    Stream CreateTestFile(long index);

    string GetTestFilePath(long index);

    /// <summary>Открывает существующий тестовый файл для чтения (и записи при readWrite).</summary>
    Stream OpenTestFile(string path, bool readWrite = false);

    IEnumerable<string> EnumerateTestFiles();

    void DeleteTestFile(string path);

    /// <summary>Удаляет все собственные тестовые файлы по шаблону имени.</summary>
    void DeleteAllTestFiles();
}

/// <summary>
/// Физическое хранилище эмулятора. Адрес здесь — физический (после подмены адресов
/// при «поддельной» ёмкости), поэтому алиасинг воспроизводится честно.
/// </summary>
public interface IBackingStore
{
    long Length { get; }

    /// <summary>Начальное заполнение: читается как «мусор», оставшийся от прошлых записей.</summary>
    void Read(long offset, Span<byte> destination);

    void Write(long offset, ReadOnlySpan<byte> source);
}

public sealed class MemoryBackingStore : IBackingStore
{
    private readonly byte[] _data;

    public MemoryBackingStore(long length)
    {
        Length = length;
        _data = GC.AllocateUninitializedArray<byte>(checked((int)length));
        // Заполняем псевдослучайным «мусором», чтобы непрочитанные области не выглядели нулями.
        TestData.Xoshiro256.Fill(_data, 0xDEADBEEFul);
    }

    public long Length { get; }

    public void Read(long offset, Span<byte> destination) =>
        _data.AsSpan((int)offset, destination.Length).CopyTo(destination);

    public void Write(long offset, ReadOnlySpan<byte> source) =>
        source.CopyTo(_data.AsSpan((int)offset, source.Length));
}
