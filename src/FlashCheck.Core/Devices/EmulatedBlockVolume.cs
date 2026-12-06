using System.Diagnostics.CodeAnalysis;
using FlashCheck.Core.Engine;
using FlashCheck.Core.Models;

namespace FlashCheck.Core.Devices;

/// <summary>
/// Эмуляция тома поверх блочного устройства: тестовые файлы размещаются последовательными
/// кластерами, поэтому ошибки устройства (плохие блоки, защита от записи, циклическая
/// перезапись, замедление) честно проявляются в файловых режимах — как на реальной карте.
/// Область [0, usedByOtherBytes) считается занятой «пользовательскими файлами» и не используется.
/// </summary>
public sealed class EmulatedBlockVolume : ITestFileVolume
{
    private const int ClusterSize = 64 * 1024;

    private sealed class Entry
    {
        public readonly List<long> Blocks = [];
        public long Length;
    }

    private readonly IRawDevice _device;
    private readonly long _usedByOtherBytes;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = [];
    private readonly byte[] _stage = new byte[ClusterSize];
    private long _nextBlock;
    private long _freedBytes;

    public string VolumeName { get; }
    public string? RootPath => null;
    public bool UsesUnbufferedIo => true;

    /// <summary>Кластер 0 хранит загрузочный сектор тома; «пользовательские данные» начинаются с кластера 1.</summary>
    public const long MetadataBytes = ClusterSize;

    public EmulatedBlockVolume(IRawDevice device, long usedByOtherBytes = 0, string? volumeName = null)
    {
        _device = device;
        _usedByOtherBytes = Math.Min(usedByOtherBytes, Math.Max(0, device.CapacityBytes - MetadataBytes));
        _nextBlock = 1 + (_usedByOtherBytes + ClusterSize - 1) / ClusterSize;
        VolumeName = volumeName ?? device.DevicePath;
        WriteBootSector();
    }

    /// <summary>
    /// Записывает корректный загрузочный сектор exFAT: смонтированный том всегда имеет
    /// распознаваемую файловую систему, поэтому эмулятор ведёт себя так же.
    /// </summary>
    private void WriteBootSector()
    {
        try
        {
            int sector = Math.Min(512, _device.SectorSize <= 512 ? 512 : _device.SectorSize);
            var boot = new byte[sector];
            boot[0] = 0xEB; boot[1] = 0x76; boot[2] = 0x90;                 // jump
            System.Text.Encoding.ASCII.GetBytes("EXFAT   ").CopyTo(boot, 3);  // file system name
            boot[510] = 0x55; boot[511] = 0xAA;                               // signature
            _device.Write(0, boot, sector);
        }
        catch
        {
            // Устройство защищено от записи — загрузочный сектор оставить как есть.
        }
    }

    public long CapacityBytes => _device.CapacityBytes;
    public int SectorSize => Math.Max(512, _device.SectorSize);

    public long FreeBytes
    {
        // Граница размещения (frontier) движется только вперёд; удалённые тестовые файлы
        // возвращают место в пул, как это делает настоящая файловая система.
        get { lock (_gate) return Math.Max(0, _device.CapacityBytes - _nextBlock * ClusterSize + _freedBytes); }
    }

    /// <summary>Открывает доступ к лежащему в основе блочному устройству.</summary>
    public IRawDevice Device => _device;

    [DoesNotReturn]
    private static void Throw(int code, string message) => throw TestFileNames.CreateException(code, message);

    private static void Check(BlockIoResult r)
    {
        if (r.Success) return;
        Throw(r.Win32Error, r.ErrorMessage ?? IoErrors.Describe(r.Win32Error));
    }

    public Stream CreateTestFile(long index)
    {
        var name = TestFileNames.FileNameFor(index);
        lock (_gate)
        {
            if (_entries.TryGetValue(name, out var existing))
            {
                _freedBytes += existing.Blocks.Count * ClusterSize;
                _entries.Remove(name);
            }
            var entry = new Entry();
            _entries[name] = entry;
            return new VolumeStream(this, entry, writable: true);
        }
    }

    public string GetTestFilePath(long index) => TestFileNames.FileNameFor(index);

    public Stream OpenTestFile(string path, bool readWrite = false)
    {
        lock (_gate)
        {
            var name = Path.GetFileName(path);
            if (!_entries.TryGetValue(name, out var entry) || entry is null)
                Throw(2, "тестовый файл не найден: " + name);
            return new VolumeStream(this, entry, readWrite);
        }
    }

    public IEnumerable<string> EnumerateTestFiles()
    {
        lock (_gate) return _entries.Keys.ToList();
    }

    public void DeleteTestFile(string path)
    {
        lock (_gate)
        {
            var name = Path.GetFileName(path);
            if (_entries.Remove(name, out var entry))
                _freedBytes += entry.Blocks.Count * ClusterSize;
        }
    }

    public void DeleteAllTestFiles()
    {
        lock (_gate)
        {
            _entries.Clear();
            _freedBytes = _nextBlock * ClusterSize;
        }
    }

    public void Dispose() => _device.Dispose();

    private sealed class VolumeStream(EmulatedBlockVolume owner, Entry entry, bool writable) : Stream
    {
        private long _position;

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => writable;
        public override long Length => entry.Length;
        public override long Position { get => _position; set => _position = value; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            lock (owner._gate)
            {
                long available = Math.Max(0, entry.Length - _position);
                int requested = (int)Math.Min(count, available);
                int done = 0;
                while (done < requested)
                {
                    long cluster = (_position + done) / ClusterSize;
                    int inCluster = (int)((_position + done) % ClusterSize);
                    int chunk = (int)Math.Min((long)requested - done, ClusterSize - inCluster);
                    Check(owner._device.Read(entry.Blocks[(int)cluster] * ClusterSize, owner._stage, ClusterSize));
                    Array.Copy(owner._stage, inCluster, buffer, offset + done, chunk);
                    done += chunk;
                }
                _position += done;
                return done;
            }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (!writable) throw new NotSupportedException("поток открыт только для чтения");
            lock (owner._gate)
            {
                if (_position > entry.Length)
                    throw new NotSupportedException("запись с разрывом не поддерживается");
                int done = 0;
                while (done < count)
                {
                    long cluster = (_position + done) / ClusterSize;
                    int inCluster = (int)((_position + done) % ClusterSize);
                    int chunk = (int)Math.Min((long)count - done, ClusterSize - inCluster);
                    long blockNo;
                    if (cluster >= entry.Blocks.Count)
                    {
                        if (owner._device.CapacityBytes - (owner._nextBlock + 1) * ClusterSize + owner._freedBytes < 0)
                            Throw(IoErrors.DiskFull, IoErrors.Describe(IoErrors.DiskFull));
                        blockNo = owner._nextBlock++;
                        entry.Blocks.Add(blockNo);
                    }
                    else
                    {
                        blockNo = entry.Blocks[(int)cluster];
                    }
                    if (inCluster == 0 && chunk == ClusterSize)
                    {
                        Array.Copy(buffer, offset + done, owner._stage, 0, ClusterSize);
                        Check(owner._device.Write(blockNo * ClusterSize, owner._stage, ClusterSize));
                    }
                    else
                    {
                        Check(owner._device.Read(blockNo * ClusterSize, owner._stage, ClusterSize));
                        Array.Copy(buffer, offset + done, owner._stage, inCluster, chunk);
                        Check(owner._device.Write(blockNo * ClusterSize, owner._stage, ClusterSize));
                    }
                    done += chunk;
                }
                _position += done;
                entry.Length = Math.Max(entry.Length, _position);
            }
        }

        public override void Flush() => owner._device.Flush();
        public override long Seek(long offset, SeekOrigin origin)
        {
            _position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => entry.Length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            return _position;
        }

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
