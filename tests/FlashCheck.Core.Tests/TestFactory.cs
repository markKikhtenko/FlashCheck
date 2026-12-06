using FlashCheck.Core.Devices;
using FlashCheck.Core.Engine;
using FlashCheck.Core.Models;

namespace FlashCheck.Core.Tests;

/// <summary>Общие помощники тестов: доступ к эмулятору и приёмник снимков.</summary>
public static class TestFactory
{
    public const int MiB = 1024 * 1024;

    public static DiagnosticOptions FastOptions() => new()
    {
        BlockSizeBytes = MiB,
        QuickTestBytes = 8 * MiB,
        QuickSpotReads = 16,
        MinFreeBytes = MiB,
        MaxTestFileBytes = 8 * MiB,
        BenchmarkAreaBytes = 24 * MiB,
        SeqWriteSeconds = 2,
        StabilitySeconds = 3,
        SeqReadSeconds = 2,
        RandomSeconds = 2,
        QuickRandomSeconds = 2,
        FileSystemScanSeconds = 10,
        MinCoverageForVerdict = 0.05,
    };

    public static DiagnosticRequest Request(IDeviceAccess access, DiagnosticMode mode, DeviceInfo? device = null, DiagnosticOptions? options = null) =>
        new(device ?? access.Info, mode, options ?? FastOptions(), access);
}

/// <summary>Собирает снимки RunSnapshot в фоновом потоке — имитация интерфейса.</summary>
public sealed class SnapshotCollector(RunContext context) : IDisposable
{
    private Thread? _thread;
    private volatile bool _stop;
    public readonly List<RunSnapshot> Snapshots = [];

    public SnapshotCollector Start()
    {
        var thread = new Thread(() =>
        {
            while (!_stop)
            {
                Snapshots.Add(context.Snapshot());
                Thread.Sleep(50);
            }
        })
        { IsBackground = true };
        _thread = thread;
        thread.Start();
        return this;
    }

    public void Dispose()
    {
        _stop = true;
        _thread?.Join(2000);
    }
}
