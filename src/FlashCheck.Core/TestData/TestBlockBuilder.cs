using System.Buffers.Binary;

namespace FlashCheck.Core.TestData;

public enum BlockVerifyState
{
    Ok = 0,
    /// <summary>Данные прочитаны, но не совпадают с записанными.</summary>
    Corrupted,
    /// <summary>Прочитан другой блок того же сеанса — циклическая перезапись адресного пространства.</summary>
    Overwritten,
    Unreadable,
}

public readonly record struct BlockVerifyResult(BlockVerifyState State, long? ReadBackBlockIndex, string? Detail)
{
    public bool IsOk => State == BlockVerifyState.Ok;
}

/// <summary>
/// Уникальные тестовые блоки (подход в духе H2testw и F3). Заголовок 64 байта:
///   0..3   сигнатура "FCHK"
///   4..11  соль сеанса (случайная для каждого запуска)
///   12..19 номер блока
///   20..27 сид тела (смесь соли и номера блока)
///   28..31 CRC-32 заголовка
///   32..63 резерв (нули)
/// Тело — поток xoshiro256** от сида. Наличие номера в заголовке позволяет при чтении
/// узнать, данные какого блока физически оказались на месте ожидаемого: так отличают
/// циклическую перезапись (поддельная ёмкость) от простого повреждения данных.
/// </summary>
public static class TestBlockBuilder
{
    public const int HeaderSize = 64;
    public const int DefaultBlockSize = 1024 * 1024;
    public const int MinBlockSize = HeaderSize + 512;

    private static ReadOnlySpan<byte> Magic => "FCHK"u8;

    public static ulong NewSalt()
    {
        Span<byte> b = stackalloc byte[8];
        System.Security.Cryptography.RandomNumberGenerator.Fill(b);
        return BinaryPrimitives.ReadUInt64LittleEndian(b);
    }

    public static ulong BodySeed(ulong salt, ulong blockIndex) => Xoshiro256.Mix(salt, blockIndex);

    /// <summary>Записывает в buffer первые length байт тестового блока.</summary>
    public static void Fill(byte[] buffer, int length, ulong salt, ulong blockIndex)
    {
        if (length < MinBlockSize) throw new ArgumentOutOfRangeException(nameof(length), "блок слишком мал");
        if (buffer.Length < length) throw new ArgumentException("буфер меньше блока", nameof(buffer));
        var span = buffer.AsSpan(0, length);
        span[..HeaderSize].Clear();
        Magic.CopyTo(span);
        BinaryPrimitives.WriteUInt64LittleEndian(span[4..], salt);
        BinaryPrimitives.WriteUInt64LittleEndian(span[12..], blockIndex);
        BinaryPrimitives.WriteUInt64LittleEndian(span[20..], BodySeed(salt, blockIndex));
        BinaryPrimitives.WriteUInt32LittleEndian(span[28..], Crc32.Compute(span[..28]));
        Xoshiro256.Fill(span[HeaderSize..], BodySeed(salt, blockIndex));
    }

    /// <summary>
    /// Проверяет прочитанные данные против эталонного блока expectedIndex.
    /// scratch — рабочий буфер не меньше length байт (переиспользуется, чтобы не выделять память на каждый блок).
    /// </summary>
    public static BlockVerifyResult Verify(byte[] actual, int length, ulong salt, ulong expectedIndex, byte[] scratch)
    {
        if (actual.Length < length || length < MinBlockSize || scratch.Length < length)
            return new BlockVerifyResult(BlockVerifyState.Unreadable, null, "неполное чтение блока");
        var span = actual.AsSpan(0, length);

        if (!span[..4].SequenceEqual(Magic))
        {
            bool zeros = true;
            foreach (var b in span[..Math.Min(length, 4096)])
            {
                if (b != 0) { zeros = false; break; }
            }
            return new BlockVerifyResult(BlockVerifyState.Corrupted, null,
                zeros ? "блок заполнен нулями: записанные данные не сохранились"
                      : "блок не распознан: записанные данные утрачены или искажены");
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(span[28..]) != Crc32.Compute(span[..28]))
            return new BlockVerifyResult(BlockVerifyState.Corrupted, null, "заголовок блока повреждён");

        if (BinaryPrimitives.ReadUInt64LittleEndian(span[4..]) != salt)
            return new BlockVerifyResult(BlockVerifyState.Corrupted, null, "запись не сохранилась: на месте блока данные прошлой записи");

        long readBackIndex = unchecked((long)BinaryPrimitives.ReadUInt64LittleEndian(span[12..]));
        if (readBackIndex != unchecked((long)expectedIndex))
            return new BlockVerifyResult(BlockVerifyState.Overwritten, readBackIndex,
                $"на месте блока {expectedIndex} прочитан блок {readBackIndex}");

        var body = span[HeaderSize..];
        Xoshiro256.Fill(scratch.AsSpan(0, body.Length), BodySeed(salt, expectedIndex));
        if (body.SequenceEqual(scratch.AsSpan(0, body.Length)))
            return new BlockVerifyResult(BlockVerifyState.Ok, null, null);

        long diff = 0;
        for (int i = 0; i < body.Length; i++)
        {
            if (body[i] != scratch[i]) diff++;
        }
        double ratio = (double)diff / body.Length;
        return new BlockVerifyResult(BlockVerifyState.Corrupted, null,
            ratio <= 0.02 ? $"единичные искажения в теле блока ({diff} байт)" : $"тело блока не совпадает ({ratio:P0} байтов)");
    }
}
