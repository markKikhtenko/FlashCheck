namespace FlashCheck.Core.Engine;

/// <summary>Классификация ошибок ввода-вывода по кодам Win32 (значения сверены по net helpmsg).</summary>
public static class IoErrors
{
    public const int AccessDenied = 5;
    public const int WriteProtect = 19;
    public const int NotReady = 21;
    public const int Crc = 23;
    public const int SectorNotFound = 27;
    public const int HandleDiskFull = 39;
    public const int DiskFull = 112;
    public const int IoDevice = 1117;
    public const int NoMedia = 1112;
    public const int DeviceNotConnected = 1167;
    public const int DeviceRemoved = 1617;
    public const int FileCorrupt = 1392;

    /// <summary>Извлекает код Win32 из исключения .NET (HResult = 0x80070000 | код).</summary>
    public static int Win32Code(Exception exception)
    {
        // Исключения эмулятора несут код явно: конструктор IOException(message, hresult)
        // в современных версиях .NET не выставляет HResult.
        if (exception is IoFlashException flash) return flash.Win32Code;
        int hr = exception.HResult;
        return (hr & 0xFFFF0000) == unchecked((int)0x80070000) ? hr & 0xFFFF : hr;
    }

    /// <summary>Устройство исчезло или носитель недоступен.</summary>
    public static bool IsDeviceGone(int code) => code is 2 or 3 or 20 or 21 or 55 or 433 or NoMedia or 1166 or DeviceNotConnected or DeviceRemoved;

    public static bool IsWriteProtected(int code) => code == WriteProtect;

    public static bool IsDiskFull(int code) => code is DiskFull or HandleDiskFull;

    public static bool IsTimeout(int code) => code is 59 or 121 or 1460;

    public static bool IsMediaError(int code) => code is Crc or SectorNotFound or IoDevice;

    public static string Describe(int code) => code switch
    {
        0 => "неизвестная ошибка",
        AccessDenied => "отказано в доступе",
        WriteProtect => "носитель защищён от записи",
        20 => "устройство не найдено",
        NotReady => "устройство не готово",
        Crc => "ошибка CRC: данные повреждены",
        SectorNotFound => "сектор не найден",
        55 or DeviceNotConnected or DeviceRemoved => "устройство отключено",
        87 => "недопустимый параметр",
        FileCorrupt => "файл или каталог повреждены",
        NoMedia => "отсутствует носитель",
        IoDevice => "ошибка устройства ввода-вывода",
        DiskFull or HandleDiskFull => "нет свободного места",
        59 or 121 or 1460 => "превышено время ожидания устройства",
        _ => $"ошибка ввода-вывода (код {code})",
    };

    public static string Describe(Exception exception) => Describe(Win32Code(exception));

    /// <summary>Вид ошибки для области по коду операции записи.</summary>
    public static Models.ErrorKind WriteErrorKind(int code)
    {
        if (IsWriteProtected(code)) return Models.ErrorKind.WriteProtect;
        if (IsTimeout(code)) return Models.ErrorKind.Timeout;
        return Models.ErrorKind.WriteError;
    }

    public static Models.ErrorKind ReadErrorKind(int code)
    {
        if (IsTimeout(code)) return Models.ErrorKind.Timeout;
        return Models.ErrorKind.ReadError;
    }
}

/// <summary>
/// Ошибка ввода-вывода с явным кодом Win32. Ядро выбрасывает её в эмуляторе и
/// в файловых операциях, где нужно сохранить исходный код ошибки.
/// </summary>
public sealed class IoFlashException(string message, int win32Code) : IOException(message)
{
    public int Win32Code { get; } = win32Code;
}

/// <summary>Устройство было извлечено или отключено во время операции.</summary>
public sealed class DeviceGoneException : Exception
{
    public DeviceGoneException(int win32Code)
        : base("устройство отключено во время проверки (" + IoErrors.Describe(win32Code) + ")")
    {
        Win32Code = win32Code;
    }

    public int Win32Code { get; }
}
