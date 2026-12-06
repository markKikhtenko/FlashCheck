
namespace FlashCheck.Core.TestData;

/// <summary>
/// xoshiro256** — быстрый детерминированный генератор. Одна и та же пара (seed, позиция)
/// всегда даёт одинаковый поток, поэтому эталонное содержимое блока можно восстановить
/// в любой момент, не храня его в памяти.
/// </summary>
public struct Xoshiro256
{
    private ulong _s0, _s1, _s2, _s3;

    public Xoshiro256(ulong seed)
    {
        _s0 = SplitMix(ref seed);
        _s1 = SplitMix(ref seed);
        _s2 = SplitMix(ref seed);
        _s3 = SplitMix(ref seed);
        if ((_s0 | _s1 | _s2 | _s3) == 0) _s0 = 0x9E3779B97F4A7C15ul;
    }

    public ulong NextUInt64()
    {
        ulong result = RotateLeft(_s1 * 5, 7) * 9;
        ulong t = _s1 << 17;
        _s2 ^= _s0;
        _s3 ^= _s1;
        _s1 ^= _s2;
        _s0 ^= _s3;
        _s2 ^= t;
        _s3 = RotateLeft(_s3, 45);
        return result;
    }

    private static ulong RotateLeft(ulong value, int shift) => (value << shift) | (value >> (64 - shift));

    private static ulong SplitMix(ref ulong state)
    {
        state += 0x9E3779B97F4A7C15ul;
        ulong z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ul;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBul;
        return z ^ (z >> 31);
    }

    /// <summary>Необратимое смешивание двух значений.</summary>
    public static ulong Mix(ulong a, ulong b)
    {
        ulong x = unchecked(a * 0x9E3779B97F4A7C15ul + 0x165667B19E3779F9ul) ^ b;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9ul;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBul;
        return x ^ (x >> 31);
    }

    /// <summary>Заполняет буфер потоком псевдослучайных байтов.</summary>
    public void Fill(Span<byte> target)
    {
        unsafe
        {
            fixed (byte* start = target)
            {
                ulong* p = (ulong*)start;
                int whole = target.Length / 8;
                for (int i = 0; i < whole; i++) p[i] = NextUInt64();
                for (int i = whole * 8; i < target.Length; i++) start[i] = (byte)NextUInt64();
            }
        }
    }

    public static void Fill(Span<byte> target, ulong seed) => new Xoshiro256(seed).Fill(target);
}
