using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FlashCheck.Windows.Native;

/// <summary>Win32-объявления, которые нужны приложению. Только чтение документированных структур.</summary>
internal static class NativeMethods
{
    public const uint GenericRead = 0x80000000;
    public const uint GenericWrite = 0x40000000;
    public const uint FileShareRead = 0x1;
    public const uint FileShareWrite = 0x2;
    public const uint FileShareDelete = 0x4;

    public const uint CreateNew = 1;
    public const uint OpenExisting = 3;

    public const uint FileFlagWriteThrough = 0x80000000;
    public const uint FileFlagNoBuffering = 0x20000000;

    public const uint FileBegin = 0;

    public const uint FileDeviceDisk = 0x00000007;
    public const uint FileDeviceMassStorage = 0x0000002D;
    public const uint FileDeviceFileSystem = 0x00000009;
    public const uint IoctlVolumeBase = 0x00000056;
    public const uint MethodBuffered = 0;
    public const uint FileAnyAccess = 0;
    public const uint FileReadAccess = 0x0001;

    public const uint DriveRemovable = 2;
    public const uint DriveFixed = 3;
    public const uint DriveRemote = 4;
    public const uint DriveCdRom = 5;
    public const uint DriveRamDisk = 6;

    public const uint FileReadOnlyVolume = 0x00080000;

    public static uint CtlCode(uint deviceType, uint function, uint method, uint access) =>
        (deviceType << 16) | (access << 14) | (function << 2) | method;

    // CTL_CODE(IOCTL_DISK_BASE, 0x0028, METHOD_BUFFERED, FILE_ANY_ACCESS)
    public static readonly uint IoctlDiskGetDriveGeometryEx = CtlCode(FileDeviceDisk, 0x0028, MethodBuffered, FileAnyAccess);
    // CTL_CODE(IOCTL_DISK_BASE, 0x0017, METHOD_BUFFERED, FILE_READ_ACCESS)
    public static readonly uint IoctlDiskGetLengthInfo = CtlCode(FileDeviceDisk, 0x0017, MethodBuffered, FileReadAccess);
    // CTL_CODE(IOCTL_VOLUME_BASE, 0, METHOD_BUFFERED, FILE_ANY_ACCESS)
    public static readonly uint IoctlVolumeGetVolumeDiskExtents = CtlCode(IoctlVolumeBase, 0x0000, MethodBuffered, FileAnyAccess);
    // CTL_CODE(IOCTL_STORAGE_BASE, 0x0420, METHOD_BUFFERED, FILE_ANY_ACCESS)
    public static readonly uint IoctlStorageGetDeviceNumber = CtlCode(FileDeviceMassStorage, 0x0420, MethodBuffered, FileAnyAccess);
    // CTL_CODE(IOCTL_STORAGE_BASE, 0x0500, METHOD_BUFFERED, FILE_ANY_ACCESS)
    public static readonly uint IoctlStorageQueryProperty = CtlCode(FileDeviceMassStorage, 0x0500, MethodBuffered, FileAnyAccess);
    // CTL_CODE(IOCTL_DISK_BASE, 0x0050, METHOD_BUFFERED, FILE_ANY_ACCESS)
    public static readonly uint IoctlDiskUpdateProperties = CtlCode(FileDeviceDisk, 0x0050, MethodBuffered, FileAnyAccess);
    // CTL_CODE(FILE_DEVICE_FILE_SYSTEM, 6 / 8, METHOD_BUFFERED, FILE_ANY_ACCESS)
    public static readonly uint FsctlLockVolume = CtlCode(FileDeviceFileSystem, 6, MethodBuffered, FileAnyAccess);
    public static readonly uint FsctlDismountVolume = CtlCode(FileDeviceFileSystem, 8, MethodBuffered, FileAnyAccess);
    // CTL_CODE(IOCTL_DISK_BASE, 0x0020 / 0x0022, METHOD_BUFFERED, FILE_READ_ACCESS[/WRITE])
    public static readonly uint SmartGetVersion = CtlCode(FileDeviceDisk, 0x0020, MethodBuffered, FileReadAccess);
    public static readonly uint SmartRcvDriveData = CtlCode(FileDeviceDisk, 0x0022, MethodBuffered, FileReadAccess | 0x0002);
    // CTL_CODE(FILE_DEVICE_FILE_SYSTEM, 49, METHOD_BUFFERED, FILE_ANY_ACCESS)
    public static readonly uint FsctlSetSparse = CtlCode(FileDeviceFileSystem, 49, MethodBuffered, FileAnyAccess);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    public static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ReadFile(SafeFileHandle file, IntPtr buffer, int numberOfBytesToRead, out int numberOfBytesRead, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WriteFile(SafeFileHandle file, IntPtr buffer, int numberOfBytesToWrite, out int numberOfBytesWritten, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetFilePointerEx(SafeFileHandle file, long distanceToMove, IntPtr newFilePointer, uint moveMethod);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetEndOfFile(SafeFileHandle file);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, byte[]? inBuffer, int inBufferSize,
        [Out] byte[]? outBuffer, int outBufferSize, out int bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool FlushFileBuffers(SafeFileHandle file);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetFileSizeEx(SafeFileHandle file, out long fileSize);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetVolumeInformation(string rootPathName, StringBuilder? volumeNameBuffer, int volumeNameSize,
        out uint volumeSerialNumber, out uint maximumComponentLength, out uint fileSystemFlags,
        StringBuilder? fileSystemNameBuffer, int fileSystemNameSize);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetDiskFreeSpaceEx(string directoryName, out long freeBytesAvailable,
        out long totalNumberOfBytes, out long totalNumberOfFreeBytes);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetDiskFreeSpace(string rootPathName, out uint sectorsPerCluster, out uint bytesPerSector,
        out uint numberOfFreeClusters, out uint totalNumberOfClusters);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern uint GetDriveType(string rootPathName);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint GetLogicalDrives();

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetVolumeMountPoint(string volumeMountPoint, string volumeName);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr FindFirstVolume(StringBuilder volumeName, int bufferLength);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool FindNextVolume(IntPtr findHandle, StringBuilder volumeName, int bufferLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool FindVolumeClose(IntPtr findHandle);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetVolumePathNamesForVolumeName(string volumeName, [Out] char[] volumePathNames,
        int bufferLength, out int returnLength);

    /// <summary>DeviceIoControl с буферами-массивами; возвращает false и код ошибки при неудаче.</summary>
    public static bool Ioctl(SafeFileHandle device, uint code, byte[]? input, int outputSize, out byte[] output, out int win32Error)
    {
        output = new byte[Math.Max(1, outputSize)];
        bool ok = DeviceIoControl(device, code, input, input?.Length ?? 0, output, output.Length, out int returned, IntPtr.Zero);
        win32Error = ok ? 0 : Marshal.GetLastWin32Error();
        if (ok && returned < output.Length) Array.Resize(ref output, returned);
        return ok;
    }

    /// <summary>Номера физических дисков, на которых лежит том (IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS).</summary>
    public static List<int> GetDiskNumbersOfVolume(char letter)
    {
        var result = new List<int>();
        using var handle = CreateFile($@"\\.\{letter}:", 0, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid) return result;
        if (!Ioctl(handle, IoctlVolumeGetVolumeDiskExtents, null, 512, out var extents, out _) || extents.Length < 8) return result;
        int count = BitConverter.ToInt32(extents, 0);
        // VOLUME_DISK_EXTENTS: NumberOfDiskExtents(4) + Padding(4) + DISK_EXTENT[DiskNumber(4), Pad(4), StartingOffset(8), ExtentLength(8)]
        for (int i = 0; i < count; i++)
        {
            int at = 8 + i * 24;
            if (at + 4 <= extents.Length) result.Add(BitConverter.ToInt32(extents, at));
        }
        return result;
    }

    /// <summary>Список букв смонтированных томов («C», «D», …).</summary>
    public static List<char> GetDriveLetters()
    {
        var letters = new List<char>();
        uint mask = GetLogicalDrives();
        for (int i = 0; i < 26; i++)
        {
            if ((mask & (1u << i)) != 0) letters.Add((char)('A' + i));
        }
        return letters;
    }
}
