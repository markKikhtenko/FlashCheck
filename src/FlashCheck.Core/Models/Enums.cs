namespace FlashCheck.Core.Models;

/// <summary>Тип шины устройства. Числовые значения совпадают с STORAGE_BUS_TYPE (winioctl.h).</summary>
public enum DeviceBusType
{
    Unknown = 0,
    Scsi = 1,
    Atapi = 2,
    Ata = 3,
    Ieee1394 = 4,
    Ssa = 5,
    Fibre = 6,
    Usb = 7,
    Raid = 8,
    iScsi = 9,
    Sas = 10,
    Sata = 11,
    Sd = 12,
    Mmc = 13,
    Virtual = 14,
    FileBackedVirtual = 15,
    Spaces = 16,
    Nvme = 17,
    Scm = 18,
    Ufs = 19,
}

/// <summary>Категория накопителя с точки зрения пользователя.</summary>
public enum DeviceKind
{
    Unknown = 0,
    SdCard,
    UsbFlashDrive,
    ExternalDisk,
    InternalDisk,
}

/// <summary>Режим диагностики.</summary>
public enum DiagnosticMode
{
    Quick = 0,
    SafeFull = 1,
    DestructiveFull = 2,
    Benchmark = 3,
}

/// <summary>Итоговый вердикт сеанса диагностики.</summary>
public enum VerdictStatus
{
    Inconclusive = 0,
    Pass = 1,
    Warning = 2,
    Fail = 3,
    Fake = 4,
}

/// <summary>Класс зафиксированной проблемы.</summary>
public enum ErrorKind
{
    Unknown = 0,
    ReadError,
    WriteError,
    /// <summary>Данные прочитаны, но не совпадают с записанными.</summary>
    DataCorrupted,
    /// <summary>На месте блока прочитался другой блок того же сеанса — циклическая перезапись адресов.</summary>
    Overwritten,
    WriteProtect,
    /// <summary>Свободное место закончилось раньше, чем тест успел записать минимальный объём.</summary>
    DiskFull,
    Timeout,
    /// <summary>Ошибка файловой системы (повреждённые каталоги, загрузочный сектор).</summary>
    FileSystem,
    Cancelled,
}

/// <summary>Состояние области на карте накопителя.</summary>
public enum RegionState : byte
{
    Unchecked = 0,
    /// <summary>Записано и прочитано без расхождений.</summary>
    Ok,
    /// <summary>Записано, ожидает проверки.</summary>
    Written,
    Corrupted,
    Overwritten,
    ReadError,
    WriteError,
    WriteProtected,
}

public enum LogLevel
{
    Debug = 0,
    Info,
    Warning,
    Error,
}

/// <summary>Этап сеанса диагностики.</summary>
public enum StageKind
{
    Idle = 0,
    Preflight,
    IdentityCheck,
    FileSystemCheck,
    Reading,
    Writing,
    Verifying,
    Confirming,
    Benchmark,
    Cleanup,
    Finished,
}

/// <summary>Чем завершился сеанс.</summary>
public enum Termination
{
    Completed = 0,
    Cancelled,
    DeviceRemoved,
    /// <summary>Заблокировано правилами безопасности.</summary>
    Blocked,
    /// <summary>Внутренняя ошибка приложения.</summary>
    Error,
    /// <summary>Для режима нужны права администратора, проверка не начиналась.</summary>
    NeedsElevation,
}
