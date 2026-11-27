using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static LZ4Managed.Internal.Mem;
using static System.Runtime.CompilerServices.Unsafe;

namespace LZ4Managed.Internal;

/// <summary>
/// Port of the single-shot fast compressor of lz4.c : LZ4_compress_fast() with a freshly initialized state,
/// i.e. LZ4_compress_generic_validated() instantiated with noDict / noDictIssue,
/// and tableType byU16 (inputs &lt; 64 KB + 11) or byU32 (larger inputs, 64-bit targets).
/// Output is byte-identical to the native implementation.
/// </summary>
internal static unsafe class LZ4Fast
{
    public const int LZ4_MEMORY_USAGE = 14;
    public const int LZ4_HASHLOG = LZ4_MEMORY_USAGE - 2;
    public const int LZ4_HASHTABLESIZE = 1 << LZ4_MEMORY_USAGE;        // bytes
    public const int LZ4_64Klimit = (64 * KB) + (MFLIMIT - 1);
    public const int LZ4_skipTrigger = 6;
    public const int ACCELERATION_DEFAULT = 1;
    public const int ACCELERATION_MAX = 65537;

    // compile-time directives : generic value-type parameters are specialized by the JIT,
    // so that branches on them are removed, like the C version relies on inlining for.
    internal interface ITableType
    {
    }
    internal struct ByU16 : ITableType
    {
    }
    internal struct ByU32 : ITableType
    {
    }

    internal interface IOutputDirective
    {
    }
    internal struct NotLimited : IOutputDirective
    {
    }
    internal struct LimitedOutput : IOutputDirective
    {
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint HashPosition<TTable>(ref byte p) where TTable : struct, ITableType
    {
        if (typeof(TTable) == typeof(ByU16))
        {
            // LZ4_hash4, hashLog = LZ4_HASHLOG+1
            return (ReadUnaligned<uint>(ref p) * 2654435761U) >> ((MINMATCH * 8) - (LZ4_HASHLOG + 1));
        }
        // LZ4_hash5 (64-bit, little endian)
        const ulong prime5bytes = 889523592379UL;
        return (uint)(((ReadUnaligned<ulong>(ref p) << 24) * prime5bytes) >> (64 - LZ4_HASHLOG));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetIndexOnHash<TTable>(uint h, void* table) where TTable : struct, ITableType
    {
        if (typeof(TTable) == typeof(ByU16))
        {
            return ((ushort*)table)[h];
        }

        return ((uint*)table)[h];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void PutIndexOnHash<TTable>(uint idx, uint h, void* table) where TTable : struct, ITableType
    {
        if (typeof(TTable) == typeof(ByU16))
        {
            ((ushort*)table)[h] = (ushort)idx;
        }
        else
        {
            ((uint*)table)[h] = idx;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Match8(ref byte p, ref byte q) => ReadUnaligned<ulong>(ref p) == ReadUnaligned<ulong>(ref q);

    public static int ClampAcceleration(int acceleration)
    {
        if (acceleration < 1)
        {
            return ACCELERATION_DEFAULT;
        }

        if (acceleration > ACCELERATION_MAX)
        {
            return ACCELERATION_MAX;
        }

        return acceleration;
    }

    /// <summary>LZ4_compress_fast() equivalent. dst must be valid for dstCapacity bytes.</summary>
    [SkipLocalsInit]
    public static int Compress(ref byte src, ref byte dst, int srcSize, int dstCapacity, int acceleration)
    {
        acceleration = ClampAcceleration(acceleration);
        bool notLimited = dstCapacity >= LZ4Codec.CompressBound(srcSize);

        if ((uint)srcSize > (uint)LZ4Codec.MaxInputSize)
        {
            return 0;
        }

        if (!notLimited && dstCapacity <= 0)
        {
            return 0;
        }

        if (srcSize == 0)
        {
            dst = 0;
            return 1;
        }

        // fresh state : the hash table is zeroed (LZ4_initStream)
        ulong* table = stackalloc ulong[LZ4_HASHTABLESIZE / sizeof(ulong)];
        new Span<byte>(table, LZ4_HASHTABLESIZE).Clear();

        if (srcSize < LZ4_64Klimit)
        {
            return notLimited
                ? CompressGeneric<ByU16, NotLimited>(table, ref src, 0, 0, ref dst, srcSize, 0, acceleration)
                : CompressGeneric<ByU16, LimitedOutput>(table, ref src, 0, 0, ref dst, srcSize, dstCapacity, acceleration);
        }

        return notLimited
            ? CompressGeneric<ByU32, NotLimited>(table, ref src, 0, 0, ref dst, srcSize, 0, acceleration)
            : CompressGeneric<ByU32, LimitedOutput>(table, ref src, 0, 0, ref dst, srcSize, dstCapacity, acceleration);
    }

    /// <summary>
    /// Compresses one linked block of a frame (LZ4F_compressFrame()) : LZ4_compress_fast_continue() on a stream
    /// initialized at frame start (LZ4_initStream()), with consecutive blocks. Each block is then compressed
    /// in prefix mode (withPrefix64k, byU32, noDictIssue, limitedOutput), with all previous blocks as history :
    /// indexes are positions within the frame (currentOffset == dictSize == position of the block).
    /// The history in memory can be limited to a window : <paramref name="window"/> holds the frame from position
    /// <paramref name="windowIndex"/>, at least 64 KB before the block (or from the frame start), up to the end of the block,
    /// at position <paramref name="blockIndex"/>. Candidates beyond 64 KB are rejected before being read,
    /// and the catch up of a match can't reach the window start : same output as with the whole frame in memory.
    /// <paramref name="hashTable"/> (LZ4_HASHTABLESIZE bytes) must be zeroed at frame start, then kept across blocks.
    /// Indexes must stay below 2 GB (see <see cref="RenormDictT"/>).
    /// </summary>
    public static int CompressLinkedBlock(void* hashTable, ref byte window, uint windowIndex, int blockIndex, ref byte dst,
        int blockSize, int dstCapacity, int acceleration)
    {
        acceleration = ClampAcceleration(acceleration);
        if ((uint)blockSize > (uint)LZ4Codec.MaxInputSize || dstCapacity <= 0)
        {
            return 0;
        }

        if (blockSize == 0)
        {
            dst = 0;
            return 1;
        }

        return CompressGeneric<ByU32, LimitedOutput>(hashTable, ref window, windowIndex, blockIndex, ref dst, blockSize, dstCapacity, acceleration);
    }

    /// <summary>
    /// LZ4_renormDictT() : before compressing <paramref name="nextSize"/> bytes at index <paramref name="currentOffset"/>,
    /// if indexes would exceed 2 GB, they are shifted down, so that currentOffset becomes 64 KB (older entries are dropped).
    /// Returns the shift (0 : none), to subtract from the indexes of the caller.
    /// </summary>
    public static uint RenormDictT(void* hashTable, uint currentOffset, int nextSize)
    {
        if (currentOffset + (uint)nextSize <= 0x80000000U)
        {
            return 0;
        }

        uint delta = currentOffset - (64 * KB);
        uint* table = (uint*)hashTable;
        for (int i = 0; i < LZ4_HASHTABLESIZE / sizeof(uint); i++)
        {
            table[i] = table[i] < delta ? 0 : table[i] - delta;
        }

        return delta;
    }

    /// <summary>
    /// LZ4_compress_generic_validated() with noDictIssue, and startIndex == currentOffset == the position of the input
    /// within <paramref name="base"/> : indexes are positions relative to base.
    /// startIndex == 0 : noDict (single-shot compression).
    /// startIndex &gt; 0 : withPrefix64k, the preceding bytes of base being the history (lowLimit == base) ;
    /// the prefix mode tests the distance before comparing candidates, noDict compares first : same result.
    /// Presumes inputSize > 0.
    /// </summary>
    private static int CompressGeneric<TTable, TOut>(void* hashTable, ref byte @base, uint baseIndex, int startIndex, ref byte dest,
        int inputSize, int maxOutputSize, int acceleration)
        where TTable : struct, ITableType
        where TOut : struct, IOutputDirective
    {
        bool limited = typeof(TOut) == typeof(LimitedOutput);
        bool byU16 = typeof(TTable) == typeof(ByU16);

        ref byte source = ref Add(ref @base, startIndex - (nint)baseIndex);
        ref byte ip = ref source;
        ref byte lowLimit = ref @base;
        ref byte anchor = ref source;
        ref byte iend = ref Add(ref source, inputSize);
        ref byte matchlimit = ref source;     // set after the size check : would precede a small input
        nint mflimitPlusOne = 0;              // position (index) of iend - MFLIMIT + 1

        ref byte op = ref dest;
        ref byte olimit = ref Add(ref dest, maxOutputSize);

        uint forwardH;
        ref byte match = ref source;   // placeholders (parameter-derived refs : same ref-safe scope)
        ref byte token = ref dest;

        if (inputSize < LZ4_minLength)
        {
            goto _last_literals;   // Input too small, no compression (all literals)
        }

        mflimitPlusOne = startIndex + inputSize - MFLIMIT + 1;
        matchlimit = ref Subtract(ref iend, LASTLITERALS);

        // First Byte
        PutIndexOnHash<TTable>((uint)startIndex, HashPosition<TTable>(ref ip), hashTable);
        ip = ref Add(ref ip, 1);
        forwardH = HashPosition<TTable>(ref ip);

        // Main Loop
        for (; ; )
        {
            // Find a match
            {
                // forwardIp is tracked as a position : with a large acceleration, it can jump far beyond the input
                nint forwardIp = ByteOffset(ref @base, ref ip) + (nint)baseIndex;
                int step = 1;
                int searchMatchNb = acceleration << LZ4_skipTrigger;
                do
                {
                    uint h = forwardH;
                    uint curIndex = (uint)forwardIp;
                    uint matchIndex = GetIndexOnHash<TTable>(h, hashTable);
                    ip = ref Add(ref @base, forwardIp - (nint)baseIndex);
                    forwardIp += step;
                    step = searchMatchNb++ >> LZ4_skipTrigger;

                    if (forwardIp > mflimitPlusOne)
                    {
                        goto _last_literals;
                    }

                    forwardH = HashPosition<TTable>(ref Add(ref @base, forwardIp - (nint)baseIndex));
                    PutIndexOnHash<TTable>(curIndex, h, hashTable);

                    // byU16 with LZ4_DISTANCE_MAX == 65535 : distance can't be exceeded.
                    // The distance is tested before the candidate is read (order of the prefix mode ; noDict compares first,
                    // with the same result) : a candidate too far can precede base, where no reference can be formed.
                    if (!byU16 && (matchIndex + LZ4_DISTANCE_MAX < curIndex))
                    {
                        continue;   // too far
                    }

                    match = ref Add(ref @base, (nint)matchIndex - (nint)baseIndex);
                    if (ReadUnaligned<uint>(ref match) == ReadUnaligned<uint>(ref ip))
                    {
                        break;   // match found
                    }
                } while (true);
            }

            // Catch up
            if (IsAddressGreaterThan(ref match, ref lowLimit) && (Subtract(ref ip, 1) == Subtract(ref match, 1)))
            {
                do
                {
                    ip = ref Subtract(ref ip, 1);
                    match = ref Subtract(ref match, 1);
                }
                while ((IsAddressGreaterThan(ref ip, ref anchor) & IsAddressGreaterThan(ref match, ref lowLimit)) && (Subtract(ref ip, 1) == Subtract(ref match, 1)));
            }

            // Encode Literals
            {
                uint litLength = (uint)ByteOffset(ref anchor, ref ip);
                token = ref op;
                op = ref Add(ref op, 1);
                if (limited && ((nint)litLength + (2 + 1 + LASTLITERALS) + (nint)(litLength / 255) > ByteOffset(ref op, ref olimit)))
                {
                    return 0;   // cannot compress within dst budget
                }

                if (litLength >= RUN_MASK)
                {
                    uint len = litLength - RUN_MASK;
                    token = (byte)(RUN_MASK << ML_BITS);
                    for (; len >= 255; len -= 255)
                    {
                        op = 255;
                        op = ref Add(ref op, 1);
                    }
                    op = (byte)len;
                    op = ref Add(ref op, 1);
                }
                else
                {
                    token = (byte)(litLength << ML_BITS);
                }

                // Copy Literals
                WildCopy8(ref op, ref anchor, ref Add(ref op, litLength));
                op = ref Add(ref op, litLength);
            }

        _next_match:
            // Encode Offset
            WriteUnaligned<ushort>(ref op, (ushort)ByteOffset(ref match, ref ip));
            op = ref Add(ref op, 2);

            // Encode MatchLength
            {
                uint matchCode = Count(ref Add(ref ip, MINMATCH), ref Add(ref match, MINMATCH), ref matchlimit);
                ip = ref Add(ref ip, (nint)matchCode + MINMATCH);

                if (limited && ((1 + LASTLITERALS) + (nint)((matchCode + 240) / 255) > ByteOffset(ref op, ref olimit)))
                {
                    return 0;
                }

                if (matchCode >= ML_MASK)
                {
                    token += (byte)ML_MASK;
                    matchCode -= ML_MASK;
                    WriteUnaligned<uint>(ref op, 0xFFFFFFFF);
                    while (matchCode >= 4 * 255)
                    {
                        op = ref Add(ref op, 4);
                        WriteUnaligned<uint>(ref op, 0xFFFFFFFF);
                        matchCode -= 4 * 255;
                    }
                    op = ref Add(ref op, matchCode / 255);
                    op = (byte)(matchCode % 255);
                    op = ref Add(ref op, 1);
                }
                else
                {
                    token += (byte)matchCode;
                }
            }

            anchor = ref ip;

            // Test end of chunk
            if (ByteOffset(ref @base, ref ip) + (nint)baseIndex >= mflimitPlusOne)
            {
                break;
            }

            // Fill table, and test next position.
            // First, the position after the previous occurrence of ip-1, if it matches 8+ bytes.
            {
                uint h = HashPosition<TTable>(ref ip);
                uint curIndex = (uint)(ByteOffset(ref @base, ref ip) + (nint)baseIndex);
                uint hPrev = HashPosition<TTable>(ref Subtract(ref ip, 1));
                uint prevIndex = GetIndexOnHash<TTable>(hPrev, hashTable);
                uint matchIndex;
                PutIndexOnHash<TTable>(curIndex - 1, hPrev, hashTable);
                {
                    uint ctxIndex = prevIndex + 1;   // usedTable == 0 (noDictIssue)
                    if ((byU16 || (ctxIndex + LZ4_DISTANCE_MAX >= curIndex))
                        && Match8(ref Add(ref @base, (nint)ctxIndex - (nint)baseIndex), ref ip))
                    {
                        matchIndex = ctxIndex;
                    }
                    else
                    {
                        matchIndex = GetIndexOnHash<TTable>(h, hashTable);
                    }
                }
                PutIndexOnHash<TTable>(curIndex, h, hashTable);
                if (byU16 || (matchIndex + LZ4_DISTANCE_MAX >= curIndex))
                {
                    match = ref Add(ref @base, (nint)matchIndex - (nint)baseIndex);
                    if (ReadUnaligned<uint>(ref match) == ReadUnaligned<uint>(ref ip))
                    {
                        token = ref op;
                        op = ref Add(ref op, 1);
                        token = 0;
                        goto _next_match;
                    }
                }
            }

            // Prepare next loop
            ip = ref Add(ref ip, 1);
            forwardH = HashPosition<TTable>(ref ip);
        }

    _last_literals:
        // Encode Last Literals
        {
            nint lastRun = ByteOffset(ref anchor, ref iend);
            if (limited && (lastRun + 1 + ((lastRun + 255 - (nint)RUN_MASK) / 255) > ByteOffset(ref op, ref olimit)))
            {
                return 0;
            }

            if (lastRun >= RUN_MASK)
            {
                nint accumulator = lastRun - (nint)RUN_MASK;
                op = (byte)(RUN_MASK << ML_BITS);
                op = ref Add(ref op, 1);
                for (; accumulator >= 255; accumulator -= 255)
                {
                    op = 255;
                    op = ref Add(ref op, 1);
                }
                op = (byte)accumulator;
                op = ref Add(ref op, 1);
            }
            else
            {
                op = (byte)(lastRun << ML_BITS);
                op = ref Add(ref op, 1);
            }
            MemoryMarshal.CreateReadOnlySpan(ref anchor, (int)lastRun).CopyTo(MemoryMarshal.CreateSpan(ref op, (int)lastRun));
            op = ref Add(ref op, lastRun);
        }

        return (int)ByteOffset(ref dest, ref op);
    }
}
