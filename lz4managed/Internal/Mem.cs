using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using static System.Runtime.CompilerServices.Unsafe;

namespace LZ4Managed.Internal;

/// <summary>
/// Unaligned memory primitives on managed references, equivalent of the LZ4_read*/LZ4_write*/LZ4_memcpy helpers of lz4.c.
/// The port presumes a little-endian, 64-bit target (as x64 / arm64), like the native build it is validated against.
/// </summary>
/// <remarks>
/// Positions are <c>ref byte</c> instead of <c>byte*</c> : buffers don't need to be pinned.
/// Unlike a pointer, a managed reference must stay within its buffer (it is reported to the GC) :
/// code using these helpers never forms references outside of the buffers, and compares remaining lengths
/// (<see cref="Diff"/>) where the C code compares pointers that may be out of range.
/// </remarks>
internal static class Mem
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

    // ------------------------------------------------------------ reference arithmetic

    /// <summary>a - b, in bytes (both within the same buffer).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static nint Diff(ref byte a, ref byte b) => ByteOffset(ref b, ref a);

    /// <summary>a &lt; b</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Lt(ref byte a, ref byte b) => IsAddressLessThan(ref a, ref b);

    /// <summary>a &gt; b</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Gt(ref byte a, ref byte b) => IsAddressGreaterThan(ref a, ref b);

    /// <summary>a &lt;= b</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Le(ref byte a, ref byte b) => !IsAddressGreaterThan(ref a, ref b);

    /// <summary>a &gt;= b</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Ge(ref byte a, ref byte b) => !IsAddressLessThan(ref a, ref b);

    // ------------------------------------------------------------ unaligned access

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort Read16(ref byte p) => ReadUnaligned<ushort>(ref p);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Read32(ref byte p) => ReadUnaligned<uint>(ref p);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Read64(ref byte p) => ReadUnaligned<ulong>(ref p);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Write16(ref byte p, ushort v) => WriteUnaligned(ref p, v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Write32(ref byte p, uint v) => WriteUnaligned(ref p, v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Write64(ref byte p, ulong v) => WriteUnaligned(ref p, v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Copy8(ref byte d, ref byte s) => Write64(ref d, Read64(ref s));

    /// <summary>memcpy(d, s, 16) : buffers must not overlap within these 16 bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Copy16(ref byte d, ref byte s) => Vector128.LoadUnsafe(ref s).StoreUnsafe(ref d);

    /// <summary>memmove(d, s, length)</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Move(ref byte d, ref byte s, nint length)
    {
        if (length > 0)
        {
            MemoryMarshal.CreateReadOnlySpan(ref s, checked((int)length))
                .CopyTo(MemoryMarshal.CreateSpan(ref d, (int)length));
        }
    }

    /// <summary>LZ4_wildCopy8 : copies [s, s + (e - d)) to d, can overwrite up to 8 bytes beyond e.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WildCopy8(ref byte d, ref byte s, ref byte e)
    {
        do
        {
            Copy8(ref d, ref s);
            d = ref Add(ref d, 8);
            s = ref Add(ref s, 8);
        } while (Lt(ref d, ref e));
    }

    /// <summary>LZ4_wildCopy32 : two 16-bytes copies per round, compatible with offsets >= 16.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WildCopy32(ref byte d, ref byte s, ref byte e)
    {
        do
        {
            Copy16(ref d, ref s);
            Copy16(ref Add(ref d, 16), ref Add(ref s, 16));
            d = ref Add(ref d, 32);
            s = ref Add(ref s, 32);
        } while (Lt(ref d, ref e));
    }

    /// <summary>LZ4_wildCopy64 : can overwrite up to 64 bytes beyond e ; offset must be >= 64.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WildCopy64(ref byte d, ref byte s, ref byte e)
    {
        do
        {
            Vector256<byte> a = Vector256.LoadUnsafe(ref s);
            Vector256<byte> b = Vector256.LoadUnsafe(ref s, 32);
            a.StoreUnsafe(ref d);
            b.StoreUnsafe(ref d, 32);
            d = ref Add(ref d, 64);
            s = ref Add(ref s, 64);
        } while (Lt(ref d, ref e));
    }

    /// <summary>LZ4_wildCopy16 : for non-overlapping buffers.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WildCopy16(ref byte d, ref byte s, ref byte e)
    {
        do
        {
            Copy16(ref d, ref s);
            d = ref Add(ref d, 16);
            s = ref Add(ref s, 16);
        } while (Lt(ref d, ref e));
    }

    /// <summary>LZ4_NbCommonBytes() (little endian, 64-bit register).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint NbCommonBytes(ulong val) => (uint)BitOperations.TrailingZeroCount(val) >> 3;

    /// <summary>
    /// LZ4_count() : length of the common prefix of pIn and pMatch, stopping at pInLimit.
    /// Uses <see cref="MemoryExtensions.CommonPrefixLength{T}(ReadOnlySpan{T}, ReadOnlySpan{T})"/> (vectorized).
    /// pMatch precedes pIn in the same buffer (the regions may overlap : they are only read),
    /// so reading as many bytes from pMatch as from pIn stays within the buffer.
    /// Most candidates differ within their first 8 bytes : like LZ4_count(), a first 8-bytes comparison is done inline,
    /// CommonPrefixLength() (whose call overhead would dominate on short matches) only measures longer matches.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Count(ref byte pIn, ref byte pMatch, ref byte pInLimit)
    {
        nint length = Diff(ref pInLimit, ref pIn);
        if (length >= 8)
        {
            ulong diff = Read64(ref pMatch) ^ Read64(ref pIn);
            if (diff != 0)
            {
                return NbCommonBytes(diff);
            }

            return 8 + (uint)MemoryMarshal.CreateReadOnlySpan(ref Add(ref pIn, 8), (int)length - 8)
                .CommonPrefixLength(MemoryMarshal.CreateReadOnlySpan(ref Add(ref pMatch, 8), (int)length - 8));
        }
        if (length <= 0)
        {
            return 0;
        }

        return (uint)MemoryMarshal.CreateReadOnlySpan(ref pIn, (int)length)
            .CommonPrefixLength(MemoryMarshal.CreateReadOnlySpan(ref pMatch, (int)length));
    }
}
