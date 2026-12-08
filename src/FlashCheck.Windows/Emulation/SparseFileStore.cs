using System.Runtime.InteropServices;
using FlashCheck.Core.Devices;
using Microsoft.Win32.SafeHandles;

namespace FlashCheck.Windows.Emulation;

/// <summary>
/// Хранилище демонстрационного эмулятора в разреженном временном файле: заявленная ёмкость
/// устройства не занимает память и место на диске, пока в неё не записаны данные.
/// Файл удаляется при закрытии.
/// </summary>
public sealed class SparseFileStore : IBackingStore, IDisposable
{
    private const uint FsctlSetSparse = 0x000900C4; // CTL_CODE(FILE_DEVICE_FILE_SYSTEM, 49, METHOD_BUFFERED, FILE_ANY_ACCESS)

    private readonly FileStream _file;
    private readonly object _gate = new();

    public SparseFileStore(string path, long length)
    {
        Length = length;
        _file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose | FileOptions.RandomAccess);
        TryMarkSparse(_file.SafeFileHandle);
        _file.SetLength(length);
    }

    public long Length { get; }

    /// <summary>Разреженный файл: незаписанные области не занимают место на диске.</summary>
    private static void TryMarkSparse(SafeFileHandle handle)
    {
        try
        {
            [DllImport("kernel32.dll", SetLastError = true)]
            static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr inBuffer, int inSize,
                IntPtr outBuffer, int outSize, out int returned, IntPtr overlapped);
            DeviceIoControl(handle, FsctlSetSparse, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    public void Read(long offset, Span<byte> destination)
    {
        lock (_gate)
        {
            _file.Seek(offset, SeekOrigin.Begin);
            while (destination.Length > 0)
            {
                int n = _file.Read(destination);
                if (n <= 0)
                {
                    destination.Clear(); // за пределами записанного файл читается нулями
                    return;
                }
                destination = destination[n..];
            }
        }
    }

    public void Write(long offset, ReadOnlySpan<byte> source)
    {
        lock (_gate)
        {
            _file.Seek(offset, SeekOrigin.Begin);
            _file.Write(source);
        }
    }

    public void Dispose()
    {
        lock (_gate) _file.Dispose();
    }
}
