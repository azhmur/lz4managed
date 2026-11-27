using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace LZ4Managed.Internal;

/// <summary>
/// Unaligned memory primitives, equivalent of the LZ4_read*/LZ4_write*/LZ4_memcpy helpers of lz4.c.
/// The port presumes a little-endian, 64-bit target (as x64 / arm64), like the native build it is validated against.
/// </summary>
internal static unsafe class Mem
{
    public const int MINMATCH = 4;
    public const int WILDCOPYLENGTH = 8;
    public const int LASTLITERALS = 5;
    public const int MFLIMIT = 12;
    public const int MATCH_SAFEGUARD_DISTANCE = (2 * WILDCOPYLENGTH) - MINMATCH;
    public const int FASTLOOP_SAFE_DISTANCE = 64;
    public const int LZ4_minLength = MFLIMIT + 1;
    public const int ML_BITS = 4;
    public const uint ML_MASK = (1U << ML_BITS) - 1;
    public const int RUN_BITS = 8 - ML_BITS;
    public const uint RUN_MASK = (1U << RUN_BITS) - 1;
    public const int LZ4_DISTANCE_MAX = 65535;
    public const int KB = 1 << 10;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort Read16(void* p) => Unsafe.ReadUnaligned<ushort>(p);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Read32(void* p) => Unsafe.ReadUnaligned<uint>(p);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Read64(void* p) => Unsafe.ReadUnaligned<ulong>(p);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Write16(void* p, ushort v) => Unsafe.WriteUnaligned(p, v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Write32(void* p, uint v) => Unsafe.WriteUnaligned(p, v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Write64(void* p, ulong v) => Unsafe.WriteUnaligned(p, v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Copy8(byte* d, byte* s) => Write64(d, Read64(s));

    /// <summary>memcpy(d, s, 16) : buffers must not overlap within these 16 bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Copy16(byte* d, byte* s) => Vector128.Store(Vector128.Load(s), d);

    /// <summary>memcpy(d, s, 32) : buffers must not overlap within these 32 bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Copy32(byte* d, byte* s) => Vector256.Store(Vector256.Load(s), d);

    /// <summary>LZ4_wildCopy8 : can overwrite up to 8 bytes beyond dstEnd.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WildCopy8(byte* d, byte* s, byte* e)
    {
        do { Copy8(d, s); d += 8; s += 8; } while (d < e);
    }

    /// <summary>LZ4_wildCopy32 : two 16-bytes copies per round, compatible with offsets >= 16.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WildCopy32(byte* d, byte* s, byte* e)
    {
        do { Copy16(d, s); Copy16(d + 16, s + 16); d += 32; s += 32; } while (d < e);
    }

    /// <summary>LZ4_wildCopy64 : can overwrite up to 64 bytes beyond dstEnd ; offset must be >= 64.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WildCopy64(byte* d, byte* s, byte* e)
    {
        do
        {
            Vector256<byte> a = Vector256.Load(s);
            Vector256<byte> b = Vector256.Load(s + 32);
            Vector256.Store(a, d);
            Vector256.Store(b, d + 32);
            d += 64; s += 64;
        } while (d < e);
    }

    /// <summary>LZ4_wildCopy16 : for non-overlapping buffers.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WildCopy16(byte* d, byte* s, byte* e)
    {
        do { Copy16(d, s); d += 16; s += 16; } while (d < e);
    }

    /// <summary>LZ4_NbCommonBytes() (little endian, 64-bit register).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint NbCommonBytes(ulong val) => (uint)BitOperations.TrailingZeroCount(val) >> 3;

    /// <summary>LZ4_count() : length of the common prefix of pIn and pMatch, stopping at pInLimit.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Count(byte* pIn, byte* pMatch, byte* pInLimit)
    {
        byte* pStart = pIn;

        if (pIn < pInLimit - 7)
        {
            ulong diff = Read64(pMatch) ^ Read64(pIn);
            if (diff == 0) { pIn += 8; pMatch += 8; }
            else return NbCommonBytes(diff);
        }

        while (pIn < pInLimit - 7)
        {
            ulong diff = Read64(pMatch) ^ Read64(pIn);
            if (diff == 0) { pIn += 8; pMatch += 8; continue; }
            pIn += NbCommonBytes(diff);
            return (uint)(pIn - pStart);
        }

        if ((pIn < pInLimit - 3) && (Read32(pMatch) == Read32(pIn))) { pIn += 4; pMatch += 4; }
        if ((pIn < pInLimit - 1) && (Read16(pMatch) == Read16(pIn))) { pIn += 2; pMatch += 2; }
        if ((pIn < pInLimit) && (*pMatch == *pIn)) pIn++;
        return (uint)(pIn - pStart);
    }
}
