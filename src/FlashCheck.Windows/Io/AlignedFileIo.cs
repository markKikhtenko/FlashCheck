using System.Runtime.InteropServices;
using FlashCheck.Windows.Native;
using Microsoft.Win32.SafeHandles;

namespace FlashCheck.Windows.Io;

/// <summary>
/// Файл или устройство, открытое через CreateFile, с чтением и записью по явному смещению.
/// Перед каждой операцией позиция устанавливается SetFilePointerEx; данные проходят через
/// выровненный промежуточный буфер — это обязательное требование FILE_FLAG_NO_BUFFERING.
/// </summary>
internal sealed class AlignedFileIo : IDisposable
{
    [ThreadStatic] private static int t_lastOpenError;

    private readonly SafeFileHandle _handle;
    private readonly unsafe void* _staging;
    private readonly int _stagingSize;
    private bool _disposed;

    private unsafe AlignedFileIo(SafeFileHandle handle, bool canWrite, int stagingSize)
    {
        _handle = handle;
        CanWrite = canWrite;
        _stagingSize = stagingSize;
        _staging = System.Runtime.InteropServices.NativeMemory.AlignedAlloc((nuint)stagingSize, 4096);
    }

    public bool CanWrite { get; }

    public SafeFileHandle Handle => _handle;

    /// <summary>Код Win32 последней неудавшейся операции.</summary>
    public int LastError { get; private set; }

    /// <summary>Код Win32 последней неудавшейся попытки открытия.</summary>
    public static int LastOpenError => t_lastOpenError;

    public static SafeFileHandle OpenHandle(string path, uint access, uint flags, uint creationDisposition)
    {
        var handle = NativeMethods.CreateFile(path, access,
            NativeMethods.FileShareRead | NativeMethods.FileShareWrite | NativeMethods.FileShareDelete,
            IntPtr.Zero, creationDisposition, flags, IntPtr.Zero);
        t_lastOpenError = handle.IsInvalid ? Marshal.GetLastWin32Error() : 0;
        return handle;
    }

    /// <summary>Открывает для чтения (и записи при write). null — открыть не удалось (см. LastOpenError).</summary>
    public static AlignedFileIo? TryOpen(string path, bool write, bool unbuffered, uint creationDisposition, int stagingSize = 4 << 20)
    {
        uint access = NativeMethods.GenericRead | (write ? NativeMethods.GenericWrite : 0);
        uint flags = 0;
        if (unbuffered) flags |= NativeMethods.FileFlagNoBuffering;
        if (write) flags |= NativeMethods.FileFlagWriteThrough;
        var handle = OpenHandle(path, access, flags, creationDisposition);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }
        return new AlignedFileIo(handle, write, stagingSize);
    }

    /// <summary>Читает до count байт по смещению. Возвращает число байт или −1 при ошибке.</summary>
    public unsafe int ReadAt(long offset, byte[] buffer, int offsetInBuffer, int count)
    {
        if (_disposed) { LastError = 6; return -1; }
        if (!NativeMethods.SetFilePointerEx(_handle, offset, IntPtr.Zero, NativeMethods.FileBegin))
        {
            LastError = Marshal.GetLastWin32Error();
            return -1;
        }
        int done = 0;
        while (done < count)
        {
            int chunk = Math.Min(count - done, _stagingSize);
            if (!NativeMethods.ReadFile(_handle, (IntPtr)_staging, chunk, out int read, IntPtr.Zero))
            {
                LastError = Marshal.GetLastWin32Error();
                return done > 0 ? done : -1;
            }
            if (read <= 0) break;
            Marshal.Copy((IntPtr)_staging, buffer, offsetInBuffer + done, read);
            done += read;
            if (read < chunk) break; // конец файла
        }
        return done;
    }

    /// <summary>Записывает count байт по смещению. Возвращает число байт или −1 при ошибке.</summary>
    public unsafe int WriteAt(long offset, byte[] buffer, int offsetInBuffer, int count)
    {
        if (_disposed) { LastError = 6; return -1; }
        if (!CanWrite) { LastError = 5; return -1; }
        if (!NativeMethods.SetFilePointerEx(_handle, offset, IntPtr.Zero, NativeMethods.FileBegin))
        {
            LastError = Marshal.GetLastWin32Error();
            return -1;
        }
        int done = 0;
        while (done < count)
        {
            int chunk = Math.Min(count - done, _stagingSize);
            Marshal.Copy(buffer, offsetInBuffer + done, (IntPtr)_staging, chunk);
            if (!NativeMethods.WriteFile(_handle, (IntPtr)_staging, chunk, out int written, IntPtr.Zero))
            {
                LastError = Marshal.GetLastWin32Error();
                return done > 0 ? done : -1;
            }
            done += written;
            if (written < chunk) break;
        }
        return done;
    }

    /// <summary>Записывает данные, не выровненные по сектору, через временный выровненный буфер.</summary>
    public bool WriteUnaligned(long offset, ReadOnlySpan<byte> data)
    {
        var temp = new byte[data.Length];
        data.CopyTo(temp);
        return WriteAt(offset, temp, 0, temp.Length) == temp.Length;
    }

    public void Flush()
    {
        if (!_disposed) NativeMethods.FlushFileBuffers(_handle);
    }

    /// <summary>Размер файла; −1, если определить не удалось (устройство).</summary>
    public long Length
    {
        get
        {
            if (_disposed) return -1;
            return NativeMethods.GetFileSizeEx(_handle, out long size) ? size : -1;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        unsafe
        {
            _handle.Dispose();
            System.Runtime.InteropServices.NativeMemory.AlignedFree(_staging);
        }
    }
}
