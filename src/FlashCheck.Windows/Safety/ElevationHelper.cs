using System.Diagnostics;
using System.Security.Principal;

namespace FlashCheck.Windows.Safety;

/// <summary>
/// Права администратора запрашиваются только там, где без них не обойтись:
/// разрушительная проверка всего накопителя, его подготовка и форматирование.
/// Все безопасные режимы работают без повышения прав.
/// </summary>
public static class ElevationHelper
{
    public static bool IsElevated()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>
    /// Запускает новую копию приложения с запросом прав администратора (UAC).
    /// Возвращает false, если пользователь отказался или запуск невозможен.
    /// </summary>
    public static bool RelaunchElevated(params string[] arguments)
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return false;
            var startInfo = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppContext.BaseDirectory,
            };
            foreach (string argument in arguments) startInfo.ArgumentList.Add(argument);
            using var process = Process.Start(startInfo);
            return process is not null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return false; // пользователь отменил запрос UAC
        }
    }
}
