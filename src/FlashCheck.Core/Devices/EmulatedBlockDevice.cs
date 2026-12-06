using FlashCheck.Core.Engine;
using FlashCheck.Core.Models;

namespace FlashCheck.Core.Devices;

/// <summary>Вид неисправности, моделируемой в диапазоне логических адресов.</summary>
public enum EmulatedFaultKind
{
    ReadError,
    WriteError,
    /// <summary>Данные читаются, но с искажениями (повреждённые ячейки).</summary>
    CorruptOnRead,
    /// <summary>Запись проходит без ошибок, но сохраняется мусор.</summary>
    CorruptAfterWrite,
}

/// <summary>Неисправность в диапазоне логических адресов [FromBytes, ToBytes).</summary>
public sealed record EmulatedFault(EmulatedFaultKind Kind, long FromBytes, long ToBytes, int Win32Error = IoErrors.NotReady)
{
    public bool Intersects(long offset, long length) => FromBytes < offset + length && ToBytes > offset;
}

/// <summary>Модель производительности эмулятора. Нулевые значения — без ограничений.</summary>
public sealed record EmulatedPerformance
{
    public long WriteBytesPerSecond { get; init; }
    public long ReadBytesPerSecond { get; init; }
    public double WriteLatencyMs { get; init; }
    public double ReadLatencyMs { get; init; }

    /// <summary>Объём быстрой записи до «схлопывания» внутреннего кэша (SLC-режим).</summary>
    public long FastWriteBudgetBytes { get; init; }

    /// <summary>Во сколько раз падает скорость записи после исчерпания быстрого бюджета.</summary>
    public double SlowdownFactor { get; init; } = 4.0;
}

/// <summary>
/// Эмулятор накопителя. Данные хранятся по физическому адресу: если фактическая ёмкость
/// меньше заявленной, старшие адреса заворачиваются на начало, и запись «в конец»
/// перезаписывает «начало» — в точности как у контейнера с поддельной ёмкостью.
/// </summary>
public sealed class EmulatedBlockDevice : IRawDevice
{
    private readonly IBackingStore _store;
    private readonly List<EmulatedFault> _faults;
    private readonly EmulatedPerformance _perf;
    private readonly object _gate = new();
    private double _writeDebtMs, _readDebtMs;
    private long _fastBudgetLeft;
    private int? _goneAfterOperations;
    private bool _gone;

    public long CapacityBytes { get; }
    public long RealCapacityBytes { get; }
    public int SectorSize { get; }
    public string DevicePath { get; }
    public bool CanWrite { get; }

    /// <summary>Аппаратная защита от записи (переключатель Lock на SD-карте).</summary>
    public bool WriteProtected { get; }

    public long BytesWritten { get; private set; }
    public long BytesRead { get; private set; }
    public long OperationsCount { get; private set; }

    public EmulatedBlockDevice(
        long capacityBytes,
        long? realCapacityBytes = null,
        int sectorSize = 512,
        string? devicePath = null,
        IReadOnlyList<EmulatedFault>? faults = null,
        bool canWrite = true,
        bool writeProtected = false,
        IBackingStore? store = null,
        EmulatedPerformance? performance = null)
    {
        RealCapacityBytes = realCapacityBytes ?? capacityBytes;
        if (capacityBytes <= 0) throw new ArgumentOutOfRangeException(nameof(capacityBytes));
        if (RealCapacityBytes <= 0 || RealCapacityBytes > capacityBytes)
            throw new ArgumentException("фактическая ёмкость должна быть положительной и не превышать заявленную");
        CapacityBytes = capacityBytes;
        SectorSize = sectorSize;
        DevicePath = devicePath ?? @"\\.\EMULATED";
        CanWrite = canWrite;
        WriteProtected = writeProtected;
        _faults = faults?.ToList() ?? [];
        _perf = performance ?? new EmulatedPerformance();
        _store = store ?? new MemoryBackingStore(RealCapacityBytes);
        _fastBudgetLeft = _perf.FastWriteBudgetBytes;
    }

    /// <summary>Тестовый сценарий «отключение во время проверки»: после N операций устройство исчезает.</summary>
    public int? GoneAfterOperations
    {
        get => _goneAfterOperations;
        set
        {
            _goneAfterOperations = value;
            _gone = false;
        }
    }

    public bool IsGone
    {
        get { lock (_gate) return _gone; }
    }

    /// <summary>Читает физические байты хранилища напрямую (для проверки сохранности «пользовательских» данных).</summary>
    public void ReadPhysical(long offset, byte[] buffer, int count) => _store.Read(offset, buffer.AsSpan(0, count));

    public void WritePhysical(long offset, byte[] buffer, int count) => _store.Write(offset, buffer.AsSpan(0, count));

    private bool TickOperation()
    {
        OperationsCount++;
        if (_gone) return false;
        if (_goneAfterOperations is { } n && OperationsCount > n)
        {
            _gone = true;
            return false;
        }
        return true;
    }

    private void ThrottleRead(long bytes)
    {
        double ms = _perf.ReadLatencyMs;
        if (_perf.ReadBytesPerSecond > 0) ms += bytes * 1000.0 / _perf.ReadBytesPerSecond;
        _readDebtMs += ms;
        SleepDebt(ref _readDebtMs);
    }

    private void ThrottleWrite(long bytes)
    {
        double speed = _perf.WriteBytesPerSecond;
        if (_perf.FastWriteBudgetBytes > 0 && speed > 0)
        {
            if (_fastBudgetLeft >= bytes)
            {
                _fastBudgetLeft -= bytes;
            }
            else
            {
                _fastBudgetLeft = 0;
                speed = Math.Max(1, (long)(speed / Math.Max(1.0, _perf.SlowdownFactor)));
            }
        }
        double ms = _perf.WriteLatencyMs;
        if (speed > 0) ms += bytes * 1000.0 / speed;
        _writeDebtMs += ms;
        SleepDebt(ref _writeDebtMs);
    }

    private static void SleepDebt(ref double debtMs)
    {
        if (debtMs < 1.0) return;
        int whole = (int)debtMs;
        debtMs -= whole;
        Thread.Sleep(whole);
    }

    /// <summary>Логический адрес → физический с учётом заворачивания.</summary>
    private long MapAddress(long logicalOffset, long remaining, out long chunk)
    {
        if (logicalOffset < RealCapacityBytes)
        {
            chunk = Math.Min(remaining, RealCapacityBytes - logicalOffset);
            return logicalOffset;
        }
        long wrapped = logicalOffset % RealCapacityBytes;
        chunk = Math.Min(remaining, RealCapacityBytes - wrapped);
        return wrapped;
    }

    private EmulatedFault? FindFault(long offset, long length, EmulatedFaultKind kind)
    {
        foreach (var f in _faults)
        {
            if (f.Kind == kind && f.Intersects(offset, length)) return f;
        }
        return null;
    }

    public BlockIoResult Read(long byteOffset, byte[] buffer, int count)
    {
        lock (_gate)
        {
            if (!TickOperation()) return BlockIoResult.Fail(IoErrors.DeviceRemoved, IoErrors.Describe(IoErrors.DeviceRemoved));
            if (byteOffset < 0 || byteOffset + count > CapacityBytes)
                return BlockIoResult.Fail(87, "адрес за пределами заявленной ёмкости");
            if (count % SectorSize != 0 || byteOffset % SectorSize != 0)
                return BlockIoResult.Fail(87, "смещение и длина должны быть кратны размеру сектора");

            ThrottleRead(count);
            if (FindFault(byteOffset, count, EmulatedFaultKind.ReadError) is { } rf)
                return BlockIoResult.Fail(rf.Win32Error, "эмуляция: " + IoErrors.Describe(rf.Win32Error));

            bool corrupt = FindFault(byteOffset, count, EmulatedFaultKind.CorruptOnRead) is not null
                        || FindFault(byteOffset, count, EmulatedFaultKind.CorruptAfterWrite) is not null;
            long pos = byteOffset;
            int done = 0;
            while (done < count)
            {
                long phys = MapAddress(pos, count - done, out long chunk);
                _store.Read(phys, buffer.AsSpan(done, (int)chunk));
                pos += chunk;
                done += (int)chunk;
            }
            if (corrupt)
            {
                for (int i = 0; i < count; i++) buffer[i] = (byte)(buffer[i] ^ 0x5A);
            }
            BytesRead += count;
            return BlockIoResult.Ok(count);
        }
    }

    public BlockIoResult Write(long byteOffset, byte[] buffer, int count)
    {
        lock (_gate)
        {
            if (!TickOperation()) return BlockIoResult.Fail(IoErrors.DeviceRemoved, IoErrors.Describe(IoErrors.DeviceRemoved));
            if (!CanWrite) return BlockIoResult.Fail(IoErrors.AccessDenied, "устройство открыто только для чтения");
            if (WriteProtected) return BlockIoResult.Fail(IoErrors.WriteProtect, IoErrors.Describe(IoErrors.WriteProtect));
            if (byteOffset < 0 || byteOffset + count > CapacityBytes)
                return BlockIoResult.Fail(87, "адрес за пределами заявленной ёмкости");
            if (count % SectorSize != 0 || byteOffset % SectorSize != 0)
                return BlockIoResult.Fail(87, "смещение и длина должны быть кратны размеру сектора");

            ThrottleWrite(count);
            if (FindFault(byteOffset, count, EmulatedFaultKind.WriteError) is { } wf)
                return BlockIoResult.Fail(wf.Win32Error, "эмуляция: " + IoErrors.Describe(wf.Win32Error));

            bool corruptAfter = FindFault(byteOffset, count, EmulatedFaultKind.CorruptAfterWrite) is not null;
            long pos = byteOffset;
            int done = 0;
            while (done < count)
            {
                long phys = MapAddress(pos, count - done, out long chunk);
                if (corruptAfter)
                {
                    var garbage = new byte[(int)chunk];
                    TestData.Xoshiro256.Fill(garbage, (ulong)(phys + 7) & 0xFFFFFFFFul);
                    _store.Write(phys, garbage);
                }
                else
                {
                    _store.Write(phys, buffer.AsSpan(done, (int)chunk));
                }
                pos += chunk;
                done += (int)chunk;
            }
            BytesWritten += count;
            return BlockIoResult.Ok(count);
        }
    }

    public void Flush()
    {
    }

    public void Dispose()
    {
        (_store as IDisposable)?.Dispose();
    }
}
