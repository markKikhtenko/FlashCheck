using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;

namespace FlashCheck.Windows.Identification;

/// <summary>Минимальная обёртка над WMI: запрос возвращает строки как словари; ошибки не пробрасываются.</summary>
internal static class Wmi
{
    public static List<Dictionary<string, object?>> Query(string scope, string query)
    {
        var rows = new List<Dictionary<string, object?>>();
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, query);
            searcher.Options.Timeout = TimeSpan.FromSeconds(20);
            using var results = searcher.Get();
            foreach (ManagementObject item in results)
            {
                using (item)
                {
                    var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    foreach (PropertyData property in item.Properties) row[property.Name] = property.Value;
                    rows.Add(row);
                }
            }
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or COMException or InvalidOperationException)
        {
            // WMI недоступен — вызывающий код использует резервные источники.
        }
        return rows;
    }

    public static long ToLong(IReadOnlyDictionary<string, object?> row, string name)
    {
        if (!row.TryGetValue(name, out var value) || value is null) return 0;
        try { return Convert.ToInt64(value, CultureInfo.InvariantCulture); }
        catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) { return 0; }
    }

    public static int ToInt(IReadOnlyDictionary<string, object?> row, string name, int fallback = -1)
    {
        if (!row.TryGetValue(name, out var value) || value is null) return fallback;
        try { return Convert.ToInt32(value, CultureInfo.InvariantCulture); }
        catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) { return fallback; }
    }

    public static bool ToBool(IReadOnlyDictionary<string, object?> row, string name) =>
        row.TryGetValue(name, out var value) && value is not null && (value is bool b ? b : ToLong(row, name) != 0);

    public static string? Str(IReadOnlyDictionary<string, object?> row, string name)
    {
        if (!row.TryGetValue(name, out var value) || value is null) return null;
        string text = value.ToString()!.Trim();
        return text.Length == 0 ? null : text;
    }
}

/// <summary>Сведения о физическом диске.</summary>
internal sealed record DiskFacts
{
    public int Number { get; init; }
    public string? FriendlyName { get; init; }
    public string? Serial { get; init; }
    public int? BusType { get; init; }
    public long Size { get; init; }
    public int LogicalSector { get; init; }
    public int PhysicalSector { get; init; }
    public bool IsBoot { get; init; }
    public bool IsSystem { get; init; }
    public bool IsReadOnly { get; init; }
    public bool IsOffline { get; init; }
    public string? PnpDeviceId { get; init; }
    public string? Model { get; init; }
    public string? Firmware { get; init; }
    public string? InterfaceType { get; init; }
    public string? MediaType { get; init; }
}

/// <summary>Сведения о разделе диска.</summary>
internal sealed record PartitionFacts
{
    public int DiskNumber { get; init; }
    public int PartitionNumber { get; init; }
    public char? DriveLetter { get; init; }
    public Guid? GptType { get; init; }
    public int? MbrType { get; init; }
    public bool IsBoot { get; init; }
    public bool IsSystem { get; init; }
    public long Size { get; init; }
}

/// <summary>Сведения о смонтированном томе из Win32 (без WMI).</summary>
internal sealed record VolumeFacts(string FileSystem, string? Label, string? Serial, long Total, long Free, int BytesPerSector, bool ReadOnly)
{
    public static VolumeFacts Query(string root)
    {
        string fs = string.Empty;
        string? label = null;
        string? serial = null;
        bool readOnly = false;
        var labelBuffer = new System.Text.StringBuilder(261);
        var fsBuffer = new System.Text.StringBuilder(64);
        if (Native.NativeMethods.GetVolumeInformation(root, labelBuffer, labelBuffer.Capacity, out uint serialNumber, out _, out uint flags, fsBuffer, fsBuffer.Capacity))
        {
            fs = fsBuffer.ToString();
            label = labelBuffer.ToString();
            if (label.Length == 0) label = null;
            serial = serialNumber.ToString("X8");
            readOnly = (flags & Native.NativeMethods.FileReadOnlyVolume) != 0;
        }
        Native.NativeMethods.GetDiskFreeSpaceEx(root, out _, out long total, out long free);
        int bytesPerSector = 0;
        if (Native.NativeMethods.GetDiskFreeSpace(root, out _, out uint sector, out _, out _) && sector is >= 512 and <= 65536)
            bytesPerSector = (int)sector;
        return new VolumeFacts(fs, label, serial, total, free, bytesPerSector, readOnly);
    }
}

/// <summary>Снимок конфигурации накопителей через WMI/CIM (доступен без прав администратора).</summary>
internal static class StorageInventory
{
    public static Dictionary<int, DiskFacts> QueryDisks()
    {
        var disks = new Dictionary<int, DiskFacts>();
        foreach (var row in Wmi.Query(@"root\Microsoft\Windows\Storage",
            "SELECT Number, FriendlyName, SerialNumber, BusType, Size, LogicalSectorSize, PhysicalSectorSize, IsBoot, IsSystem, IsReadOnly, IsOffline FROM MSFT_Disk"))
        {
            int number = Wmi.ToInt(row, "Number");
            if (number < 0) continue;
            disks[number] = new DiskFacts
            {
                Number = number,
                FriendlyName = Wmi.Str(row, "FriendlyName"),
                Serial = NormalizeSerial(Wmi.Str(row, "SerialNumber")),
                BusType = Wmi.ToInt(row, "BusType"),
                Size = Wmi.ToLong(row, "Size"),
                LogicalSector = Wmi.ToInt(row, "LogicalSectorSize", 0),
                PhysicalSector = Wmi.ToInt(row, "PhysicalSectorSize", 0),
                IsBoot = Wmi.ToBool(row, "IsBoot"),
                IsSystem = Wmi.ToBool(row, "IsSystem"),
                IsReadOnly = Wmi.ToBool(row, "IsReadOnly"),
                IsOffline = Wmi.ToBool(row, "IsOffline"),
            };
        }

        // Классический WMI дополняет сведения (PNP-идентификатор, тип носителя) и служит резервом.
        foreach (var row in Wmi.Query(@"root\cimv2",
            "SELECT Index, Model, PNPDeviceID, FirmwareRevision, InterfaceType, MediaType, SerialNumber, Size, BytesPerSector FROM Win32_DiskDrive"))
        {
            int number = Wmi.ToInt(row, "Index");
            if (number < 0) continue;
            disks.TryGetValue(number, out var existing);
            existing ??= new DiskFacts { Number = number };
            string? serial = existing.Serial ?? NormalizeSerial(Wmi.Str(row, "SerialNumber"));
            disks[number] = existing with
            {
                Serial = serial,
                Size = existing.Size > 0 ? existing.Size : Wmi.ToLong(row, "Size"),
                LogicalSector = existing.LogicalSector > 0 ? existing.LogicalSector : Wmi.ToInt(row, "BytesPerSector", 0),
                BusType = existing.BusType ?? InterfaceToBus(Wmi.Str(row, "InterfaceType")),
                PnpDeviceId = Wmi.Str(row, "PNPDeviceID"),
                Model = Wmi.Str(row, "Model"),
                Firmware = Wmi.Str(row, "FirmwareRevision"),
                InterfaceType = Wmi.Str(row, "InterfaceType"),
                MediaType = Wmi.Str(row, "MediaType"),
            };
        }
        return disks;
    }

    public static List<PartitionFacts> QueryPartitions()
    {
        var partitions = new List<PartitionFacts>();
        foreach (var row in Wmi.Query(@"root\Microsoft\Windows\Storage",
            "SELECT DiskNumber, PartitionNumber, DriveLetter, GptType, MbrType, IsBoot, IsSystem, Size FROM MSFT_Partition"))
        {
            char letter = (char)Wmi.ToInt(row, "DriveLetter", 0);
            Guid? gpt = Guid.TryParse(Wmi.Str(row, "GptType")?.Trim('{', '}'), out var g) ? g : null;
            int mbr = Wmi.ToInt(row, "MbrType", 0);
            partitions.Add(new PartitionFacts
            {
                DiskNumber = Wmi.ToInt(row, "DiskNumber"),
                PartitionNumber = Wmi.ToInt(row, "PartitionNumber", 0),
                DriveLetter = letter == '\0' ? null : char.ToUpperInvariant(letter),
                GptType = gpt,
                MbrType = mbr > 0 ? mbr : null,
                IsBoot = Wmi.ToBool(row, "IsBoot"),
                IsSystem = Wmi.ToBool(row, "IsSystem"),
                Size = Wmi.ToLong(row, "Size"),
            });
        }
        return partitions;
    }

    private static int? InterfaceToBus(string? interfaceType) => interfaceType?.ToUpperInvariant() switch
    {
        "USB" => (int)Core.Models.DeviceBusType.Usb,
        "IDE" => (int)Core.Models.DeviceBusType.Ata,
        "SCSI" => (int)Core.Models.DeviceBusType.Scsi,
        "1394" => (int)Core.Models.DeviceBusType.Ieee1394,
        _ => null,
    };

    /// <summary>Пустые и состоящие из нулей серийные номера считаются отсутствующими.</summary>
    internal static string? NormalizeSerial(string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial)) return null;
        string trimmed = serial.Trim();
        foreach (char c in trimmed)
        {
            if (c is not ('0' or '.' or ' ' or '\0' or '_' or '-')) return trimmed;
        }
        return null;
    }
}

/// <summary>Тома с файлами подкачки — писать на них нельзя.</summary>
internal static class PageFileDetector
{
    public static HashSet<char> GetLetters()
    {
        var letters = new HashSet<char>();
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\cimv2", "SELECT Name FROM Win32_PageFileUsage");
            searcher.Options.Timeout = TimeSpan.FromSeconds(10);
            using var results = searcher.Get();
            foreach (ManagementObject item in results)
            {
                using (item)
                {
                    string? name = item["Name"]?.ToString();
                    if (!string.IsNullOrEmpty(name) && name.Length >= 2 && name[1] == ':')
                        letters.Add(char.ToUpperInvariant(name[0]));
                }
            }
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or COMException or InvalidOperationException)
        {
            // Запасной путь — реестр.
        }

        if (letters.Count == 0) AddFromRegistry(letters);
        return letters;
    }

    private static void AddFromRegistry(HashSet<char> letters)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management");
            if (key?.GetValue("PagingFiles") is string[] entries)
            {
                foreach (string entry in entries)
                {
                    if (entry.Length < 2 || entry[1] != ':') continue;
                    if (entry[0] == '?')
                    {
                        // «?:\pagefile.sys» — система управляет файлом сама: он на системном томе.
                        string? systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
                        if (!string.IsNullOrEmpty(systemRoot)) letters.Add(char.ToUpperInvariant(systemRoot[0]));
                    }
                    else
                    {
                        letters.Add(char.ToUpperInvariant(entry[0]));
                    }
                }
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }
    }
}
