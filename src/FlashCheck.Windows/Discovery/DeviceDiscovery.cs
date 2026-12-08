using System.Management;
using FlashCheck.Core.Models;

namespace FlashCheck.Windows.Discovery;

/// <summary>Обнаружение подключённых накопителей.</summary>
public sealed class DeviceDiscoveryService
{
    /// <summary>Актуальный список накопителей. Выполняется в фоновом потоке: обращается к WMI.</summary>
    public IReadOnlyList<DeviceInfo> Refresh()
    {
        try
        {
            return Identification.DeviceIdentifier.Discover();
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or InvalidOperationException or IOException)
        {
            return [];
        }
    }
}

/// <summary>
/// Уведомляет об изменении конфигурации накопителей. Основной источник — события WMI;
/// при их недоступности — периодический опрос. События «склеиваются» задержкой.
/// </summary>
public sealed class DeviceChangeWatcher : IDisposable
{
    private readonly object _gate = new();
    private ManagementEventWatcher? _watcher;
    private System.Threading.Timer? _pollTimer;
    private System.Threading.Timer? _debounceTimer;
    private bool _started;

    /// <summary>Вызывается в потоке пула; подписчик сам маршалит в поток интерфейса.</summary>
    public event Action? Changed;

    public void Start()
    {
        lock (_gate)
        {
            if (_started) return;
            _started = true;
            _debounceTimer = new System.Threading.Timer(_ => Raise(), null, Timeout.Infinite, Timeout.Infinite);
            try
            {
                _watcher = new ManagementEventWatcher(new WqlEventQuery(
                    "SELECT * FROM __InstanceOperationEvent WITHIN 2 WHERE TargetInstance ISA 'Win32_LogicalDisk' OR TargetInstance ISA 'Win32_DiskDrive'"));
                _watcher.EventArrived += (_, _) => Signal();
                _watcher.Start();
            }
            catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or InvalidOperationException)
            {
                _watcher?.Dispose();
                _watcher = null;
                // События WMI недоступны — периодический опрос.
                _pollTimer = new System.Threading.Timer(_ => Raise(), null, 3000, 3000);
            }
        }
    }

    /// <summary>Внешний сигнал (например, WM_DEVICECHANGE от окна).</summary>
    public void Signal()
    {
        // Серия событий при подключении одного устройства превращается в одно уведомление.
        lock (_gate) _debounceTimer?.Change(700, Timeout.Infinite);
    }

    private void Raise()
    {
        try { Changed?.Invoke(); }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _watcher?.Stop();
            _watcher?.Dispose();
            _watcher = null;
            _pollTimer?.Dispose();
            _pollTimer = null;
            _debounceTimer?.Dispose();
            _debounceTimer = null;
            _started = false;
        }
    }
}
