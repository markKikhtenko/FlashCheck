using FlashCheck.Core.Models;
using FlashCheck.Windows.Io;
using FlashCheck.Windows.Native;

namespace FlashCheck.Windows.Smart;

/// <summary>
/// Чтение SMART-атрибутов ATA-устройств (SMART_GET_VERSION / SMART_RCV_DRIVE_DATA).
/// USB-кардридеры и мосты, как правило, не транслируют эти команды — тогда возвращается null,
/// что является нормальной ситуацией и не считается неисправностью накопителя.
/// </summary>
public static class SmartReader
{
    private const uint CapabilitySmartCommand = 0x0004;
    private const byte SmartCommand = 0xB0;
    private const byte ReadAttributes = 0xD0;
    private const int AttributesOffset = 16 + 2; // SENDCMDOUTPARAMS (16) + номер версии структуры (2)

    public static IReadOnlyList<SmartAttribute>? TryRead(int diskNumber)
    {
        try
        {
            using var handle = AlignedFileIo.OpenHandle($@"\\.\PhysicalDrive{diskNumber}", NativeMethods.GenericRead, 0, NativeMethods.OpenExisting);
            if (handle.IsInvalid) return null;
            if (!NativeMethods.Ioctl(handle, NativeMethods.SmartGetVersion, null, 24, out var version, out _) || version.Length < 8)
                return null;
            if ((BitConverter.ToUInt32(version, 4) & CapabilitySmartCommand) == 0) return null;
            byte deviceMap = version[3];

            for (int drive = 0; drive < 8; drive++)
            {
                if (deviceMap != 0 && (deviceMap & (1 << drive)) == 0) continue;
                var attributes = ReadAttributeData(handle, drive);
                if (attributes is { Count: > 0 }) return attributes;
                if (deviceMap == 0) break;
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    private static List<SmartAttribute>? ReadAttributeData(Microsoft.Win32.SafeHandles.SafeFileHandle handle, int drive)
    {
        // SENDCMDINPARAMS: cBufferSize(4) IDEREGS(8) bDriveNumber(1) bReserved(3) dwReserved(16) bBuffer(1)
        var input = new byte[36 + 512];
        BitConverter.GetBytes(512u).CopyTo(input, 0);   // cBufferSize
        input[4] = ReadAttributes;                      // bFeaturesReg
        input[5] = 1;                                   // bSectorCountReg
        input[6] = 1;                                   // bSectorNumberReg
        input[7] = 0x4F;                                // bCylLowReg
        input[8] = 0xC2;                                // bCylHighReg
        input[9] = (byte)(0xA0 | drive);                // bDriveHeadReg
        input[10] = SmartCommand;                       // bCommandReg
        input[12] = (byte)drive;                        // bDriveNumber
        if (!NativeMethods.Ioctl(handle, NativeMethods.SmartRcvDriveData, input, 16 + 512, out var output, out _) || output.Length < AttributesOffset + 12)
            return null;
        if (output[4] != 0) return null;                // DRIVERSTATUS.bDriverError

        var result = new List<SmartAttribute>();
        for (int i = 0; i < 30; i++)
        {
            int at = AttributesOffset + i * 12;
            if (at + 12 > output.Length) break;
            byte id = output[at];
            if (id == 0) continue;
            int value = output[at + 3];
            int worst = output[at + 4];
            long raw = 0;
            for (int b = 5; b >= 0; b--) raw = (raw << 8) | output[at + b];
            result.Add(new SmartAttribute
            {
                Id = id,
                Name = AttributeName(id),
                Value = value,
                Worst = worst,
                Raw = raw.ToString(),
                IsWarning = id is 5 or 196 or 197 or 198 or 10 && raw > 0,
                IsWearTelemetry = id is 169 or 173 or 177 or 202 or 231 or 233,
            });
        }
        return result.Count > 0 ? result : null;
    }

    private static string AttributeName(int id) => id switch
    {
        1 => "Ошибки чтения",
        5 => "Переназначенные секторы",
        9 => "Наработка, часы",
        10 => "Повторы раскрутки",
        12 => "Циклы включения",
        169 => "Остаточный ресурс",
        173 => "Износ (стирания)",
        177 => "Износ (диапазон)",
        187 => "Невосстановимые ошибки",
        194 => "Температура",
        196 => "События переназначения",
        197 => "Нестабильные секторы",
        198 => "Невосстановимые секторы",
        199 => "Ошибки CRC интерфейса",
        202 => "Израсходованный ресурс",
        231 => "Остаточный ресурс SSD",
        233 => "Износ флеш-памяти",
        241 => "Записано всего",
        242 => "Прочитано всего",
        _ => $"Атрибут {id}",
    };
}
