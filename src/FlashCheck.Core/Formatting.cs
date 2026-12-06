using System.Diagnostics;
using System.Globalization;
using FlashCheck.Core.Models;

namespace FlashCheck.Core;

/// <summary>Форматирование величин для интерфейса и отчётов.</summary>
public static class Formatting
{
    /// <summary>Ёмкость: используется двоичная единица (1 КиБ = 1024 Б), как в проводнике Windows.</summary>
    public static string Bytes(long bytes, int decimals = 1)
    {
        double v = Math.Abs(bytes);
        string unit = "Б";
        if (v >= 1024) { v /= 1024; unit = "КБ"; }
        if (v >= 1024) { v /= 1024; unit = "МБ"; }
        if (v >= 1024) { v /= 1024; unit = "ГБ"; }
        if (v >= 1024) { v /= 1024; unit = "ТБ"; }
        string number = v.ToString("F" + decimals, CultureInfo.CurrentCulture);
        return (bytes < 0 ? "-" : string.Empty) + number + " " + unit;
    }

    public static string BytesCompact(long bytes)
    {
        double v = bytes;
        string unit = "Б";
        if (v >= 1024) { v /= 1024; unit = "КБ"; }
        if (v >= 1024) { v /= 1024; unit = "МБ"; }
        if (v >= 1024) { v /= 1024; unit = "ГБ"; }
        if (v >= 1024) { v /= 1024; unit = "ТБ"; }
        return $"{v:0.#} {unit}";
    }

    public static string Mbps(double mbps) => mbps <= 0 ? "—" : mbps.ToString(mbps >= 100 ? "F0" : "F1", CultureInfo.CurrentCulture) + " МБ/с";

    public static string Latency(double ms) => ms <= 0 ? "—" : (ms < 1 ? ms.ToString("F3", CultureInfo.CurrentCulture) : ms.ToString("F2", CultureInfo.CurrentCulture)) + " мс";

    public static string Duration(TimeSpan t)
    {
        var total = TimeSpan.FromSeconds(Math.Max(0, Math.Round(t.TotalSeconds)));
        if (total.TotalHours >= 1) return $"{(int)total.TotalHours}:{total.Minutes:D2}:{total.Seconds:D2}";
        return $"{(int)total.TotalMinutes:D2}:{total.Seconds:D2}";
    }

    public static string Percent(double value, int decimals = 1) =>
        Math.Clamp(value, 0, 100).ToString("F" + decimals, CultureInfo.CurrentCulture) + " %";

    public static string DateTimeLocal(DateTime utc) => utc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");

    public static string SizeWithSeparator(long bytes) => bytes.ToString("N0", CultureInfo.CurrentCulture) + " Б";
}
