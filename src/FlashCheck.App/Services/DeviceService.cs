using System.Collections.ObjectModel;
using System.IO;
using FlashCheck.Core.Devices;
using FlashCheck.Core.Engine;
using FlashCheck.Core.Models;
using FlashCheck.Windows.Access;
using FlashCheck.Windows.Discovery;

namespace FlashCheck.App.Services;

/// <summary>
/// Список подключённых накопителей: обновляется вручную и по событиям системы.
/// Включает демонстрационные эмуляторы, созданные пользователем.
/// </summary>
public sealed class DeviceService : IDisposable
{
    private readonly DeviceDiscoveryService _discovery = new();
    private readonly DeviceChangeWatcher _watcher;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private readonly List<EmulatedDeviceAccess> _demos = [];

    public ObservableCollection<DeviceInfo> Devices { get; } = [];

    /// <summary>Признак эмулятора: ключ доступа по IdentityKey.</summary>
    private readonly Dictionary<string, Func<IDeviceAccess>> _accessFactories = [];

    public event Action? DevicesChanged;

    public DeviceService()
    {
        _watcher = new DeviceChangeWatcher();
        _watcher.Changed += () => _ui?.Post(_ => Refresh(), null);
    }

    public void Start() => _watcher.Start();

    public IDeviceAccess CreateAccess(DeviceInfo device)
    {
        if (_accessFactories.TryGetValue(device.IdentityKey, out var factory)) return factory();
        return new WindowsDeviceAccess(device);
    }

    /// <summary>Переопрашивает подключённые устройства, сохраняя порядок и демо-записи.</summary>
    public void Refresh()
    {
        var fresh = _discovery.Refresh();
        var kept = Devices.Where(d => IsDemo(d)).ToList();
        var merged = kept.Concat(fresh.Where(f => kept.All(k => k.IdentityKey != f.IdentityKey))).ToList();

        Devices.Clear();
        foreach (var device in merged) Devices.Add(device);
        DevicesChanged?.Invoke();
    }

    private static bool IsDemo(DeviceInfo device) => device.IsEmulated;

    /// <summary>Добавляет демонстрационный накопитель с заданным сценарием.</summary>
    public DeviceInfo AddDemo(DemoScenario scenario)
    {
        var device = DemoFactory.Create(scenario, out var access);
        _demos.Add(access);
        _accessFactories[device.IdentityKey] = () => new DemoAccessProxy(access);
        Devices.Add(device);
        DevicesChanged?.Invoke();
        return device;
    }

    public void Dispose()
    {
        _watcher.Dispose();
        foreach (var demo in _demos) demo.Dispose();
        _demos.Clear();
    }

    /// <summary>Прокси: повторный доступ к тому же эмулятору.</summary>
    private sealed class DemoAccessProxy(EmulatedDeviceAccess inner) : IDeviceAccess
    {
        public DeviceInfo Info => inner.Info;

        public IRawDevice? TryOpenRaw(bool forWrite) => inner.TryOpenRaw(forWrite);

        public ITestFileVolume? TryOpenVolume() => inner.TryOpenVolume();

        public bool VerifyIdentityUnchanged(DeviceInfo snapshot) => inner.VerifyIdentityUnchanged(snapshot);

        public void CleanupTestFiles() => inner.CleanupTestFiles();

        public void Dispose() { }
    }
}

public enum DemoScenario
{
    Healthy,
    Fake,
    Corrupted,
    Slow,
}

/// <summary>Создание демонстрационных эмуляторов с типовыми сценариями.</summary>
public static class DemoFactory
{
    private const int MiB = 1024 * 1024;

    public static DeviceInfo Create(DemoScenario scenario, out EmulatedDeviceAccess access)
    {
        EmulatedBlockDevice device = scenario switch
        {
            DemoScenario.Fake => new EmulatedBlockDevice(
                64 * MiB, 16 * MiB,
                devicePath: @"\\.\DEMO-FAKE",
                performance: new EmulatedPerformance { WriteBytesPerSecond = 18_000_000, ReadBytesPerSecond = 30_000_000 }),
            DemoScenario.Corrupted => new EmulatedBlockDevice(
                32 * MiB,
                devicePath: @"\\.\DEMO-BAD",
                faults:
                [
                    new EmulatedFault(EmulatedFaultKind.CorruptAfterWrite, 10 * MiB, 14 * MiB),
                    new EmulatedFault(EmulatedFaultKind.ReadError, 22 * MiB, 23 * MiB, IoErrors.Crc),
                ],
                performance: new EmulatedPerformance { WriteBytesPerSecond = 14_000_000, ReadBytesPerSecond = 22_000_000 }),
            DemoScenario.Slow => new EmulatedBlockDevice(
                64 * MiB,
                devicePath: @"\\.\DEMO-SLOW",
                performance: new EmulatedPerformance
                {
                    WriteBytesPerSecond = 4_500_000,
                    ReadBytesPerSecond = 12_000_000,
                    FastWriteBudgetBytes = 16 * MiB,
                    SlowdownFactor = 4,
                }),
            _ => new EmulatedBlockDevice(
                64 * MiB,
                devicePath: @"\\.\DEMO-OK",
                performance: new EmulatedPerformance { WriteBytesPerSecond = 22_000_000, ReadBytesPerSecond = 40_000_000 }),
        };

        string product = scenario switch
        {
            DemoScenario.Fake => "Демо: MicroSD 64 ГБ (подделка)",
            DemoScenario.Corrupted => "Демо: USB-флешка 32 ГБ (изношенная)",
            DemoScenario.Slow => "Демо: SDHC 64 ГБ (класс 4)",
            _ => "Демо: MicroSDXC 64 ГБ",
        };
        string serial = scenario switch
        {
            DemoScenario.Fake => "DEMO-FAKE-001",
            DemoScenario.Corrupted => "DEMO-BAD-001",
            DemoScenario.Slow => "DEMO-SLOW-001",
            _ => "DEMO-OK-001",
        };

        var volume = new EmulatedBlockVolume(device);
        access = new EmulatedDeviceAccess(device, volume,
            EmulatedDeviceAccess.BuildInfo(device, volume, product: product, serial: serial, volumeSerial: scenario.ToString("X").PadRight(8, '0')));
        return access.Info;
    }
}
