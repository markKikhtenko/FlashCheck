using FlashCheck.Core.Models;

namespace FlashCheck.Core.Safety;

/// <summary>Решение по запуску режима.</summary>
public sealed record SafetyDecision(bool Allowed, bool RequiresConfirmation, bool RequiresElevation, IReadOnlyList<string> Reasons, IReadOnlyList<string> Warnings)
{
    public static SafetyDecision Allow(bool requiresConfirmation = false, bool requiresElevation = false, params string[] warnings) =>
        new(true, requiresConfirmation, requiresElevation, [], warnings);

    public static SafetyDecision Deny(params string[] reasons) => new(false, false, false, reasons, []);

    public static SafetyDecision Deny(IReadOnlyList<string> reasons) => new(false, false, false, reasons, []);
}

/// <summary>Операция запрещена правилами безопасности.</summary>
public sealed class SafetyViolationException : Exception
{
    public IReadOnlyList<string> Reasons { get; }

    public SafetyViolationException(IReadOnlyList<string> reasons)
        : base(string.Join("; ", reasons))
        => Reasons = reasons;
}

/// <summary>
/// Портативные правила безопасности (без Win32): все режимы что-либо пишут, поэтому проверка
/// разрешена только для съёмных накопителей, не являющихся системными и не содержащих
/// системных, загрузочных или recovery-разделов и файлов подкачки. Факты о разделах
/// собираются слоем обнаружения устройств и передаются здесь через DeviceInfo.
/// </summary>
public static class SafetyRules
{
    public static bool IsDestructive(DiagnosticMode mode) => mode == DiagnosticMode.DestructiveFull;

    /// <summary>Шины, к которым подключаются съёмные носители: USB (флешки, кардридеры, внешние диски) и SD/MMC.</summary>
    public static bool IsRemovableBus(DeviceBusType bus) =>
        bus is DeviceBusType.Usb or DeviceBusType.Sd or DeviceBusType.Mmc or DeviceBusType.Ieee1394;

    public static SafetyDecision Evaluate(DeviceInfo info, DiagnosticMode mode)
    {
        var reasons = new List<string>();

        if (info.IsSystemDisk)
            reasons.Add("выбран системный или загрузочный диск — его проверка запрещена");
        if (info.HasSystemPartitions)
            reasons.Add("на диске есть системные, загрузочные или recovery-разделы либо файлы подкачки");
        if (info.Kind == DeviceKind.InternalDisk)
            reasons.Add("внутренний диск: защита от случайного выбора запрещает запись");
        if (!IsRemovableBus(info.BusType))
            reasons.Add($"шина «{info.BusType}» не относится к съёмным накопителям (разрешены USB, SD и MMC)");
        if (info.ReportedCapacityBytes <= 0)
            reasons.Add("не удалось определить ёмкость устройства");
        if (info.IsReadOnly)
            reasons.Add("устройство защищено от записи: записывающие режимы недоступны");
        if (reasons.Count > 0)
            return SafetyDecision.Deny(reasons);

        if (IsDestructive(mode))
            return SafetyDecision.Allow(requiresConfirmation: true, requiresElevation: true,
                "все данные на накопителе будут уничтожены");

        if (info.Kind == DeviceKind.ExternalDisk)
            return SafetyDecision.Allow(requiresConfirmation: true,
                warnings: ["внешний диск: тестовые файлы создаются только в свободном месте, существующие файлы не изменяются"]);

        return SafetyDecision.Allow();
    }

    /// <summary>
    /// Сравнение снимков устройства при повторной проверке идентичности перед записью.
    /// Любое расхождение — причина заблокировать операцию.
    /// </summary>
    public static bool IsSameDevice(DeviceInfo selected, DeviceInfo current)
    {
        if (selected.IdentityKey != current.IdentityKey) return false;
        if (selected.ReportedCapacityBytes != current.ReportedCapacityBytes) return false;
        if (!string.Equals(selected.SerialNumber, current.SerialNumber, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(selected.DevicePath, current.DevicePath, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
}
