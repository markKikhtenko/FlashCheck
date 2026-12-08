using System.Runtime.InteropServices;
using FlashCheck.Core.Engine;
using FlashCheck.Windows.Native;

namespace FlashCheck.Windows.Io;

/// <summary>
/// Файловый поток без кэша операционной системы (FILE_FLAG_NO_BUFFERING): чтение и запись
/// идут напрямую на носитель, поэтому замеры отражают скорость устройства, а не оперативной памяти.
/// Смещение и длина каждой операции должны быть кратны размеру сектора тома.
/// </summary>
public sealed class UnbufferedFileStream : Stream
{
    private readonly AlignedFileIo _io;
    private readonly string _path;
    private long _position;
    private long _length;

    private UnbufferedFileStream(AlignedFileIo io, string path, bool writable, int sectorSize)
    {
        _io = io;
        _path = path;
        CanWrite = writable;
        SectorSize = sectorSize;
        _length = Math.Max(0, io.Length);
    }

    public int SectorSize { get; }
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite { get; }
    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => _position = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>Создаёт новый файл. null — открыть не удалось (код ошибки в AlignedFileIo.LastOpenError).</summary>
    public static UnbufferedFileStream? TryCreateNew(string path, int sectorSize, bool unbuffered)
    {
        var io = AlignedFileIo.TryOpen(path, write: true, unbuffered, NativeMethods.CreateNew, stagingSize: 1 << 20);
        return io is null ? null : new UnbufferedFileStream(io, path, writable: true, sectorSize);
    }

    public static UnbufferedFileStream? TryOpen(string path, int sectorSize, bool writable, bool unbuffered)
    {
        var io = AlignedFileIo.TryOpen(path, writable, unbuffered, NativeMethods.OpenExisting, stagingSize: 1 << 20);
        return io is null ? null : new UnbufferedFileStream(io, path, writable, sectorSize);
    }

    private void Validate(long position, int count)
    {
        if (count % SectorSize != 0 || position % SectorSize != 0)
            throw new ArgumentException($"небуферизованный ввод-вывод требует кратности {SectorSize} Б: смещение {position}, длина {count}");
    }

    private static Exception Io(string operation, int code) => new IoFlashException($"{operation}: {IoErrors.Describe(code)}", code);

    public override int Read(byte[] buffer, int offset, int count)
    {
        Validate(_position, count);
        int n = _io.ReadAt(_position, buffer, offset, count);
        if (n < 0) throw Io("чтение", _io.LastError);
        _position += n;
        return n;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        if (!CanWrite) throw new NotSupportedException("файл открыт только для чтения");
        Validate(_position, count);
        int n = _io.WriteAt(_position, buffer, offset, count);
        if (n < 0) throw Io("запись", _io.LastError);
        _position += n;
        _length = Math.Max(_length, _position);
        if (n < count) throw Io("запись", 29); // ERROR_WRITE_FAULT: носитель не принял все данные
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (target < 0) throw new IOException("попытка позиционирования до начала файла");
        _position = target;
        return _position;
    }

    public override void SetLength(long value)
    {
        if (value % SectorSize != 0) throw new ArgumentException("длина должна быть кратна размеру сектора");
        // Через небуферизованный дескриптор: позиционирование и SetEndOfFile.
        if (!NativeMethods.SetFilePointerEx(_io.Handle, value, IntPtr.Zero, NativeMethods.FileBegin))
            throw Io("изменение длины", Marshal.GetLastWin32Error());
        if (!NativeMethods.SetEndOfFile(_io.Handle)) throw Io("изменение длины", Marshal.GetLastWin32Error());
        _length = value;
        _position = Math.Min(_position, value);
    }

    public override void Flush() => _io.Flush();

    protected override void Dispose(bool disposing)
    {
        if (disposing) _io.Dispose();
        base.Dispose(disposing);
    }
}
