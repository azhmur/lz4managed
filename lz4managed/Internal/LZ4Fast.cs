using System.Runtime.CompilerServices;
using static LZ4Managed.Internal.Mem;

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
    internal interface ITableType { }
    internal struct ByU16 : ITableType { }
    internal struct ByU32 : ITableType { }

    internal interface IOutputDirective { }
    internal struct NotLimited : IOutputDirective { }
    internal struct LimitedOutput : IOutputDirective { }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint HashPosition<TTable>(byte* p) where TTable : struct, ITableType
    {
        if (typeof(TTable) == typeof(ByU16))
        {
            // LZ4_hash4, hashLog = LZ4_HASHLOG+1
            return (Read32(p) * 2654435761U) >> ((MINMATCH * 8) - (LZ4_HASHLOG + 1));
        }
        // LZ4_hash5 (64-bit, little endian)
        const ulong prime5bytes = 889523592379UL;
        return (uint)(((Read64(p) << 24) * prime5bytes) >> (64 - LZ4_HASHLOG));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetIndexOnHash<TTable>(uint h, void* table) where TTable : struct, ITableType
    {
        if (typeof(TTable) == typeof(ByU16)) return ((ushort*)table)[h];
        return ((uint*)table)[h];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void PutIndexOnHash<TTable>(uint idx, uint h, void* table) where TTable : struct, ITableType
    {
        if (typeof(TTable) == typeof(ByU16)) ((ushort*)table)[h] = (ushort)idx;
        else ((uint*)table)[h] = idx;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Match8(byte* p, byte* q) => Read64(p) == Read64(q);

    public static int ClampAcceleration(int acceleration)
    {
        if (acceleration < 1) return ACCELERATION_DEFAULT;
        if (acceleration > ACCELERATION_MAX) return ACCELERATION_MAX;
        return acceleration;
    }

    /// <summary>LZ4_compress_fast() equivalent. dst must be valid for dstCapacity bytes.</summary>
    [SkipLocalsInit]
    public static int Compress(byte* src, byte* dst, int srcSize, int dstCapacity, int acceleration)
    {
        acceleration = ClampAcceleration(acceleration);
        bool notLimited = dstCapacity >= LZ4Codec.CompressBound(srcSize);

        if ((uint)srcSize > (uint)LZ4Codec.MaxInputSize) return 0;
        if (!notLimited && dstCapacity <= 0) return 0;
        if (srcSize == 0) { dst[0] = 0; return 1; }

        // fresh state : the hash table is zeroed (LZ4_initStream)
        ulong* table = stackalloc ulong[LZ4_HASHTABLESIZE / sizeof(ulong)];
        new Span<byte>(table, LZ4_HASHTABLESIZE).Clear();

        if (srcSize < LZ4_64Klimit)
        {
            return notLimited
                ? CompressGeneric<ByU16, NotLimited>(table, src, dst, srcSize, 0, acceleration)
                : CompressGeneric<ByU16, LimitedOutput>(table, src, dst, srcSize, dstCapacity, acceleration);
        }
        return notLimited
            ? CompressGeneric<ByU32, NotLimited>(table, src, dst, srcSize, 0, acceleration)
            : CompressGeneric<ByU32, LimitedOutput>(table, src, dst, srcSize, dstCapacity, acceleration);
    }

    /// <summary>
    /// LZ4_compress_generic_validated() : noDict, noDictIssue, currentOffset == 0 (base == source).
    /// Presumes inputSize > 0.
    /// </summary>
    private static int CompressGeneric<TTable, TOut>(void* hashTable, byte* source, byte* dest,
        int inputSize, int maxOutputSize, int acceleration)
        where TTable : struct, ITableType
        where TOut : struct, IOutputDirective
    {
        bool limited = typeof(TOut) == typeof(LimitedOutput);
        bool byU16 = typeof(TTable) == typeof(ByU16);

        byte* ip = source;
        byte* @base = source;          // startIndex == currentOffset == 0
        byte* lowLimit = source;
        byte* anchor = source;
        byte* iend = source + inputSize;
        byte* mflimitPlusOne;
        byte* matchlimit;

        byte* op = dest;
        byte* olimit = dest + maxOutputSize;

        uint forwardH;
        byte* match;
        byte* token;

        if (inputSize < LZ4_minLength) goto _last_literals;   // Input too small, no compression (all literals)

        mflimitPlusOne = iend - MFLIMIT + 1;
        matchlimit = iend - LASTLITERALS;

        // First Byte
        PutIndexOnHash<TTable>(0, HashPosition<TTable>(ip), hashTable);
        ip++; forwardH = HashPosition<TTable>(ip);

        // Main Loop
        for (; ; )
        {
            // Find a match
            {
                byte* forwardIp = ip;
                int step = 1;
                int searchMatchNb = acceleration << LZ4_skipTrigger;
                do
                {
                    uint h = forwardH;
                    uint curIndex = (uint)(forwardIp - @base);
                    uint matchIndex = GetIndexOnHash<TTable>(h, hashTable);
                    ip = forwardIp;
                    forwardIp += step;
                    step = searchMatchNb++ >> LZ4_skipTrigger;

                    if (forwardIp > mflimitPlusOne) goto _last_literals;

                    match = @base + matchIndex;
                    forwardH = HashPosition<TTable>(forwardIp);
                    PutIndexOnHash<TTable>(curIndex, h, hashTable);

                    if (Read32(match) == Read32(ip))
                    {
                        // byU16 with LZ4_DISTANCE_MAX == 65535 : distance can't be exceeded
                        if (!byU16 && (matchIndex + LZ4_DISTANCE_MAX < curIndex)) continue;   // too far
                        break;   // match found
                    }
                } while (true);
            }

            // Catch up
            if ((match > lowLimit) && (ip[-1] == match[-1]))
            {
                do { ip--; match--; } while (((ip > anchor) & (match > lowLimit)) && (ip[-1] == match[-1]));
            }

            // Encode Literals
            {
                uint litLength = (uint)(ip - anchor);
                token = op++;
                if (limited && (op + litLength + (2 + 1 + LASTLITERALS) + (litLength / 255) > olimit))
                    return 0;   // cannot compress within dst budget
                if (litLength >= RUN_MASK)
                {
                    uint len = litLength - RUN_MASK;
                    *token = (byte)(RUN_MASK << ML_BITS);
                    for (; len >= 255; len -= 255) *op++ = 255;
                    *op++ = (byte)len;
                }
                else *token = (byte)(litLength << ML_BITS);

                // Copy Literals
                WildCopy8(op, anchor, op + litLength);
                op += litLength;
            }

        _next_match:
            // Encode Offset
            Write16(op, (ushort)(ip - match)); op += 2;

            // Encode MatchLength
            {
                uint matchCode = Count(ip + MINMATCH, match + MINMATCH, matchlimit);
                ip += (nuint)matchCode + MINMATCH;

                if (limited && (op + (1 + LASTLITERALS) + ((matchCode + 240) / 255) > olimit))
                    return 0;

                if (matchCode >= ML_MASK)
                {
                    *token += (byte)ML_MASK;
                    matchCode -= ML_MASK;
                    Write32(op, 0xFFFFFFFF);
                    while (matchCode >= 4 * 255)
                    {
                        op += 4;
                        Write32(op, 0xFFFFFFFF);
                        matchCode -= 4 * 255;
                    }
                    op += matchCode / 255;
                    *op++ = (byte)(matchCode % 255);
                }
                else
                    *token += (byte)matchCode;
            }

            anchor = ip;

            // Test end of chunk
            if (ip >= mflimitPlusOne) break;

            // Fill table, and test next position.
            // First, the position after the previous occurrence of ip-1, if it matches 8+ bytes.
            {
                uint h = HashPosition<TTable>(ip);
                uint curIndex = (uint)(ip - @base);
                uint hPrev = HashPosition<TTable>(ip - 1);
                uint prevIndex = GetIndexOnHash<TTable>(hPrev, hashTable);
                uint matchIndex;
                PutIndexOnHash<TTable>(curIndex - 1, hPrev, hashTable);
                {
                    uint ctxIndex = prevIndex + 1;   // usedTable == 0 (noDictIssue)
                    if ((byU16 || (ctxIndex + LZ4_DISTANCE_MAX >= curIndex))
                        && Match8(@base + ctxIndex, ip))
                    {
                        matchIndex = ctxIndex;
                    }
                    else
                    {
                        matchIndex = GetIndexOnHash<TTable>(h, hashTable);
                    }
                }
                match = @base + matchIndex;
                PutIndexOnHash<TTable>(curIndex, h, hashTable);
                if ((byU16 || (matchIndex + LZ4_DISTANCE_MAX >= curIndex))
                    && (Read32(match) == Read32(ip)))
                {
                    token = op++;
                    *token = 0;
                    goto _next_match;
                }
            }

            // Prepare next loop
            forwardH = HashPosition<TTable>(++ip);
        }

    _last_literals:
        // Encode Last Literals
        {
            nuint lastRun = (nuint)(iend - anchor);
            if (limited && (op + lastRun + 1 + ((lastRun + 255 - RUN_MASK) / 255) > olimit))
                return 0;
            if (lastRun >= RUN_MASK)
            {
                nuint accumulator = lastRun - RUN_MASK;
                *op++ = (byte)(RUN_MASK << ML_BITS);
                for (; accumulator >= 255; accumulator -= 255) *op++ = 255;
                *op++ = (byte)accumulator;
            }
            else
            {
                *op++ = (byte)(lastRun << ML_BITS);
            }
            Buffer.MemoryCopy(anchor, op, lastRun, lastRun);
            op += lastRun;
        }

        return (int)(op - dest);
    }
}
