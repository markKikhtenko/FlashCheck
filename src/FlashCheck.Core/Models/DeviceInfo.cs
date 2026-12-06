using System.Text.Json.Serialization;

namespace FlashCheck.Core.Models;

/// <summary>
/// Снимок идентификационных данных накопителя. Отсутствие серийного номера или SMART —
/// нормальная ситуация (многие устройства через кардридеры их не отдают) и не считается неисправностью.
/// </summary>
public sealed record DeviceInfo
{
    /// <summary>Ключ экземпляра устройства: используется для повторной проверки идентичности перед записью.</summary>
    public required string IdentityKey { get; init; }

    /// <summary>Путь устройства Windows: \\.\E: либо \\.\PhysicalDriveN.</summary>
    public string? DevicePath { get; init; }

    public int? PhysicalDriveNumber { get; init; }

    public string? DriveLetter { get; init; }

    public string? Vendor { get; init; }

    public string? Product { get; init; }

    public string? Revision { get; init; }

    /// <summary>Серийный номер, который сообщает устройство (может принадлежать кардридеру, а не карте).</summary>
    public string? SerialNumber { get; init; }

    /// <summary>Серийный номер тома (присваивается при форматировании; меняется вместе с содержимым карты).</summary>
    public string? VolumeSerial { get; init; }

    /// <summary>Ёмкость, о которой сообщает контроллер устройства.</summary>
    public required long ReportedCapacityBytes { get; init; }

    public long? FreeBytes { get; init; }

    public string? FileSystem { get; init; }

    public string? VolumeLabel { get; init; }

    public DeviceBusType BusType { get; init; } = DeviceBusType.Unknown;

    public DeviceKind Kind { get; init; } = DeviceKind.Unknown;

    public int BytesPerLogicalSector { get; init; } = 512;

    public int BytesPerPhysicalSector { get; init; } = 512;

    /// <summary>На диске есть системные, загрузочные или recovery-разделы либо файлы подкачки.</summary>
    public bool HasSystemPartitions { get; init; }

    /// <summary>Диск является системным или загрузочным.</summary>
    public bool IsSystemDisk { get; init; }

    public bool IsReadOnly { get; init; }

    /// <summary>SMART-показатели, если устройство их отдаёт; null — не поддерживаются.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<SmartAttribute>? Smart { get; init; }

    public string? PnpDeviceId { get; init; }

    /// <summary>Устройство создано встроенным эмулятором (демонстрационный режим), а не подключено физически.</summary>
    public bool IsEmulated { get; init; }

    [JsonIgnore]
    public long UsedBytes => ReportedCapacityBytes - (FreeBytes ?? ReportedCapacityBytes);

    [JsonIgnore]
    public string DisplayName
    {
        get
        {
            var name = string.Join(" ", new[] { Vendor, Product }.Where(p => !string.IsNullOrWhiteSpace(p))).Trim();
            if (name.Length == 0) name = VolumeLabel ?? "";
            if (name.Length == 0) name = DevicePath ?? "Устройство";
            return name;
        }
    }

    /// <summary>
    /// Ключ группировки в истории: повторные проверки одного накопителя собираются вместе.
    /// Сознательно включает серийный номер тома и ёмкость: разные карты в одном кардридере
    /// имеют разные серийные номера томов, поэтому не «склеиваются» по серийнику ридера.
    /// </summary>
    [JsonIgnore]
    public string HistoryKey => $"product={Product ?? Vendor ?? DevicePath ?? "?"};cap={ReportedCapacityBytes};serial={SerialNumber ?? "-"};vol={VolumeSerial ?? "-"}";

    /// <summary>Накопитель можно однозначно узнать при повторном подключении.</summary>
    [JsonIgnore]
    public bool IdentityIsUnique => !string.IsNullOrEmpty(VolumeSerial) || !string.IsNullOrEmpty(SerialNumber);
}

/// <summary>Один SMART-атрибут в нормализованном виде.</summary>
public sealed record SmartAttribute
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public int Value { get; init; }
    public int Worst { get; init; }
    public int Threshold { get; init; }
    public string Raw { get; init; } = string.Empty;
    /// <summary>Значение ниже порога либо атрибут относился к критичным.</summary>
    public bool IsWarning { get; init; }
    /// <summary>Атрибут является телеметрией износа, которую отдаёт само устройство.</summary>
    public bool IsWearTelemetry { get; init; }
}
