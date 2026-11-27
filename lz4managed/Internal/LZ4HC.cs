using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static LZ4Managed.Internal.Mem;

namespace LZ4Managed.Internal;

/// <summary>
/// Port of the single-shot high compression path of lz4hc.c :
/// LZ4_compress_HC() / LZ4_compress_HC_extStateHC() with a freshly initialized state (no dictionary, no dictCtx),
/// covering the three strategies : lz4mid (level 2), lz4hc hash chain (levels 3-9), lz4opt optimal parser (levels 10-12).
/// Output is byte-identical to the native implementation.
/// </summary>
internal static unsafe class LZ4HC
{
    public const int CLEVEL_MIN = 2;
    public const int CLEVEL_DEFAULT = 9;
    public const int CLEVEL_OPT_MIN = 10;
    public const int CLEVEL_MAX = 12;

    private const int DICTIONARY_LOGSIZE = 16;
    private const int MAXD = 1 << DICTIONARY_LOGSIZE;
    private const int HASH_LOG = 15;
    private const int HASHTABLESIZE = 1 << HASH_LOG;

    private const int MID_HASHSIZE = 8;
    private const int MID_HASHLOG = HASH_LOG - 1;
    private const int MID_HASHTABLESIZE = 1 << MID_HASHLOG;

    private const int OPTIMAL_ML = (int)((ML_MASK - 1) + MINMATCH);
    private const int LZ4_OPT_NUM = 1 << 12;
    private const int TRAILING_LITERALS = 3;
    private const int PRICE_SCALE = 4;
    private const int SEQ_PRICE_FDS = 1;
    private const int SEQ_SEARCH_DIST = 4;

    private enum Strategy { Mid, HC, Opt }

    private readonly struct CParams(Strategy strat, int nbSearches, int targetLength, int nbSearchesSeq)
    {
        public readonly Strategy Strat = strat;
        public readonly int NbSearches = nbSearches;
        public readonly int TargetLength = targetLength;
        public readonly int NbSearchesSeq = nbSearchesSeq;
    }

    private static readonly CParams[] ClTable =
    [
        new(Strategy.Mid, 2, 16, 0),     // 0, unused
        new(Strategy.Mid, 2, 16, 0),     // 1, unused
        new(Strategy.Mid, 2, 16, 0),     // 2
        new(Strategy.HC, 4, 16, 0),      // 3
        new(Strategy.HC, 8, 16, 0),      // 4
        new(Strategy.HC, 16, 16, 0),     // 5
        new(Strategy.HC, 32, 16, 0),     // 6
        new(Strategy.HC, 64, 16, 0),     // 7
        new(Strategy.HC, 128, 16, 0),    // 8
        new(Strategy.HC, 256, 16, 0),    // 9
        new(Strategy.Opt, 96, 64, 1),    // 10 == CLEVEL_OPT_MIN
        new(Strategy.Opt, 512, 128, 2),  // 11
        new(Strategy.Opt, 16384, LZ4_OPT_NUM, 64), // 12 == CLEVEL_MAX
    ];

    private static CParams GetCLevelParams(int cLevel)
    {
        if (cLevel < 1) cLevel = CLEVEL_DEFAULT;
        cLevel = Math.Min(CLEVEL_MAX, cLevel);
        return ClTable[cLevel];
    }

    // ---------------------------------------------------------------- state

    [StructLayout(LayoutKind.Sequential)]
    private struct Optimal
    {
        public int Price;
        public int Off;
        public int Mlen;   // 1 means literal
        public int Litlen;
    }

    private struct Match
    {
        public int Off;
        public int Len;
        public int Back;   // negative value
    }

    /// <summary>LZ4HC_CCtx_internal (without the dictionary related fields, unused by single-shot compression).</summary>
    private struct Ctx
    {
        public uint* HashTable;
        public ushort* ChainTable;
        public byte* PrefixStart;
        public uint DictLimit;
        public uint LowLimit;
        public uint NextToUpdate;
        public bool FavorDecSpeed;
        public Optimal* Opt;
    }

    /// <summary>Per-thread working memory : tables (256 KB) and optimal parser buffer (64 KB), allocated once, pinned.</summary>
    private sealed class Workspace
    {
        public readonly uint[] HashTable = GC.AllocateUninitializedArray<uint>(HASHTABLESIZE, pinned: true);
        public readonly ushort[] ChainTable = GC.AllocateUninitializedArray<ushort>(MAXD, pinned: true);
        public readonly Optimal[] Opt = GC.AllocateUninitializedArray<Optimal>(LZ4_OPT_NUM + TRAILING_LITERALS, pinned: true);
    }

    [ThreadStatic] private static Workspace? t_workspace;

    // ---------------------------------------------------------------- hashing

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint HashPtr(byte* p) => (Read32(p) * 2654435761U) >> ((MINMATCH * 8) - HASH_LOG);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint MidHash4Ptr(byte* p) => (Read32(p) * 2654435761U) >> (32 - MID_HASHLOG);

    /// <summary>LZ4MID_hash7 of LZ4_readLE64 : hashes the lower 56 bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint MidHash8Ptr(byte* p) => (uint)(((Read64(p) << (64 - 56)) * 58295818150454627UL) >> (64 - MID_HASHLOG));

    // ---------------------------------------------------------------- entry point

    /// <summary>
    /// LZ4_compress_HC() equivalent. favorDecSpeed matches LZ4_favorDecompressionSpeed() (only used by levels >= 10).
    /// </summary>
    public static int Compress(byte* src, byte* dst, int srcSize, int dstCapacity, int compressionLevel, bool favorDecSpeed)
    {
        // LZ4_setCompressionLevel()
        if (compressionLevel < 1) compressionLevel = CLEVEL_DEFAULT;
        if (compressionLevel > CLEVEL_MAX) compressionLevel = CLEVEL_MAX;
        bool limit = dstCapacity < LZ4Codec.CompressBound(srcSize);

        // LZ4HC_compress_generic_internal() : input sanitization
        if ((uint)srcSize > (uint)LZ4Codec.MaxInputSize) return 0;
        if (dstCapacity < 1) return 0;
        if (srcSize == 0) { *dst = 0; return 1; }

        Workspace ws = t_workspace ??= new Workspace();
        fixed (uint* hashTable = ws.HashTable)
        fixed (ushort* chainTable = ws.ChainTable)
        fixed (Optimal* opt = ws.Opt)
        {
            // LZ4_initStreamHC() : the state is zeroed ; LZ4HC_init_internal() : indexes start at 64 KB
            new Span<uint>(hashTable, HASHTABLESIZE).Clear();
            new Span<ushort>(chainTable, MAXD).Clear();
            Ctx ctx;
            ctx.HashTable = hashTable;
            ctx.ChainTable = chainTable;
            ctx.PrefixStart = src;
            ctx.DictLimit = 64 * KB;
            ctx.LowLimit = 64 * KB;
            ctx.NextToUpdate = 64 * KB;
            ctx.FavorDecSpeed = favorDecSpeed;
            ctx.Opt = opt;

            CParams cParam = GetCLevelParams(compressionLevel);
            return cParam.Strat switch
            {
                Strategy.Mid => MidCompress(ref ctx, src, dst, srcSize, dstCapacity, limit),
                Strategy.HC => CompressHashChain(ref ctx, src, dst, srcSize, dstCapacity, cParam.NbSearches, limit),
                _ => CompressOptimal(ref ctx, src, dst, srcSize, dstCapacity,
                        cParam.NbSearches, cParam.NbSearchesSeq, cParam.TargetLength, limit, favorDecSpeed),
            };
        }
    }

    // ---------------------------------------------------------------- encoding

    /// <summary>LZ4HC_encodeSequence() : returns true if the output buffer is too small (ip, op, anchor then unchanged).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EncodeSequence(ref byte* ip, ref byte* op, ref byte* anchor, int matchLength, int offset, bool limit, byte* oend)
    {
        byte* token = op++;

        // Encode Literal length
        {
            nuint litLen = (nuint)(ip - anchor);
            if (limit && ((op + (litLen / 255) + litLen + (2 + 1 + LASTLITERALS)) > oend))
            {
                op = token;
                return true;
            }
            if (litLen >= RUN_MASK)
            {
                nuint len = litLen - RUN_MASK;
                *token = (byte)(RUN_MASK << ML_BITS);
                for (; len >= 255; len -= 255) *op++ = 255;
                *op++ = (byte)len;
            }
            else
            {
                *token = (byte)(litLen << ML_BITS);
            }

            // Copy Literals
            WildCopy8(op, anchor, op + litLen);
            op += litLen;
        }

        // Encode Offset
        Write16(op, (ushort)offset); op += 2;

        // Encode MatchLength
        {
            nuint mlCode = (nuint)matchLength - MINMATCH;
            if (limit && (op + (mlCode / 255) + (1 + LASTLITERALS) > oend))
            {
                op = token;
                return true;
            }
            if (mlCode >= ML_MASK)
            {
                *token += (byte)ML_MASK;
                mlCode -= ML_MASK;
                for (; mlCode >= 510; mlCode -= 510) { *op++ = 255; *op++ = 255; }
                if (mlCode >= 255) { mlCode -= 255; *op++ = 255; }
                *op++ = (byte)mlCode;
            }
            else
            {
                *token += (byte)mlCode;
            }
        }

        // Prepare next loop
        ip += matchLength;
        anchor = ip;
        return false;
    }

    /// <summary>LZ4HC_encodeLastLiterals() (limitedOutput / notLimited) : returns true if dst is too small.</summary>
    private static bool EncodeLastLiterals(ref byte* ip, ref byte* op, ref byte* anchor, byte* iend, bool limit, byte* oend)
    {
        nuint lastRunSize = (nuint)(iend - anchor);
        nuint llAdd = (lastRunSize + 255 - RUN_MASK) / 255;
        nuint totalSize = 1 + llAdd + lastRunSize;
        if (limit && ((nuint)(oend - op) < totalSize)) return true;
        ip = anchor + lastRunSize;

        if (lastRunSize >= RUN_MASK)
        {
            nuint accumulator = lastRunSize - RUN_MASK;
            *op++ = (byte)(RUN_MASK << ML_BITS);
            for (; accumulator >= 255; accumulator -= 255) *op++ = 255;
            *op++ = (byte)accumulator;
        }
        else
        {
            *op++ = (byte)(lastRunSize << ML_BITS);
        }
        Buffer.MemoryCopy(anchor, op, lastRunSize, lastRunSize);
        op += lastRunSize;
        return false;
    }

    // ---------------------------------------------------------------- lz4mid (level 2)

    /// <summary>LZ4MID_countMatch() : no extDict in single-shot mode.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint MidCountMatch(byte* ip, uint ipIndex, uint pos, byte* matchlimit, byte* prefixPtr, uint prefixIdx)
    {
        if (ipIndex - pos > LZ4_DISTANCE_MAX) return 0;
        if (pos >= prefixIdx)
        {
            byte* matchPtr = prefixPtr + (pos - prefixIdx);
            return Count(ip, matchPtr, matchlimit);
        }
        return 0;   // pos >= dictIdx impossible : dictIdx == prefixIdx
    }

    private static int MidCompress(ref Ctx ctx, byte* src, byte* dst, int srcSize, int maxOutputSize, bool limit)
    {
        uint* hash4Table = ctx.HashTable;
        uint* hash8Table = hash4Table + MID_HASHTABLESIZE;
        byte* ip = src;
        byte* anchor = ip;
        byte* iend = ip + srcSize;
        byte* mflimit;
        byte* matchlimit;
        byte* ilimit;
        byte* op = dst;
        byte* oend = op + maxOutputSize;

        byte* prefixPtr = ctx.PrefixStart;
        uint prefixIdx = ctx.DictLimit;
        uint ilimitIdx;

        if (srcSize < LZ4_minLength) goto _lz4mid_last_literals;
        mflimit = iend - MFLIMIT;
        matchlimit = iend - LASTLITERALS;
        ilimit = iend - MID_HASHSIZE;
        ilimitIdx = (uint)(ilimit - prefixPtr) + prefixIdx;

        // main loop
        while (ip <= mflimit)
        {
            uint ipIndex = (uint)(ip - prefixPtr) + prefixIdx;
            uint matchLength;
            uint matchDistance;
            // search long match
            {
                uint h8 = MidHash8Ptr(ip);
                uint pos8 = hash8Table[h8];
                hash8Table[h8] = ipIndex;
                matchLength = MidCountMatch(ip, ipIndex, pos8, matchlimit, prefixPtr, prefixIdx);
                matchDistance = ipIndex - pos8;
            }
            // search short match
            if (matchLength < MINMATCH)
            {
                uint h4 = MidHash4Ptr(ip);
                uint pos4 = hash4Table[h4];
                hash4Table[h4] = ipIndex;
                matchLength = MidCountMatch(ip, ipIndex, pos4, matchlimit, prefixPtr, prefixIdx);
                matchDistance = ipIndex - pos4;
            }
            if (matchLength >= MINMATCH)
            {
                if ((matchLength < 8) && (ip < mflimit))
                {
                    // short match : check ip+1 for longer, except ip itself
                    uint h8 = MidHash8Ptr(ip + 1);
                    uint pos8 = hash8Table[h8];
                    uint ml2 = MidCountMatch(ip + 1, ipIndex + 1, pos8, matchlimit, prefixPtr, prefixIdx);
                    if ((ml2 > matchLength) && (pos8 != ipIndex))
                    {
                        hash8Table[h8] = ipIndex + 1;
                        ip++;
                        matchLength = ml2;
                        matchDistance = ipIndex + 1 - pos8;
                    }
                }
                goto _lz4mid_encode_sequence;
            }
            // no match found
            ip += 1 + ((ip - anchor) >> 9);   // skip faster over incompressible data
            continue;

        _lz4mid_encode_sequence:
            // catch back
            while (((ip > anchor) & ((uint)(ip - prefixPtr) > matchDistance)) && (ip[-1] == ip[-(int)matchDistance - 1]))
            {
                ip--; matchLength++;
            }

            // fill table with beginning of match
            {
                uint startMatchIdx = (uint)(ip - prefixPtr) + prefixIdx;
                hash8Table[MidHash8Ptr(ip + 1)] = startMatchIdx + 1;
                hash8Table[MidHash8Ptr(ip + 2)] = startMatchIdx + 2;
                hash4Table[MidHash4Ptr(ip + 1)] = startMatchIdx + 1;
            }

            // encode
            if (EncodeSequence(ref ip, ref op, ref anchor, (int)matchLength, (int)matchDistance, limit, oend))
                return 0;   // compression failed

            // fill table with end of match
            {
                uint endMatchIdx = (uint)(ip - prefixPtr) + prefixIdx;
                uint pos_m2 = endMatchIdx - 2;
                if (pos_m2 < ilimitIdx)
                {
                    if (ip - prefixPtr > 5)
                    {
                        hash8Table[MidHash8Ptr(ip - 5)] = endMatchIdx - 5;
                    }
                    hash8Table[MidHash8Ptr(ip - 3)] = endMatchIdx - 3;
                    hash8Table[MidHash8Ptr(ip - 2)] = endMatchIdx - 2;
                    hash4Table[MidHash4Ptr(ip - 2)] = endMatchIdx - 2;
                    hash4Table[MidHash4Ptr(ip - 1)] = endMatchIdx - 1;
                }
            }
        }

    _lz4mid_last_literals:
        if (EncodeLastLiterals(ref ip, ref op, ref anchor, iend, limit, oend))
            return 0;   // not enough space in dst
        return (int)(op - dst);
    }

    // ---------------------------------------------------------------- HC search

    /// <summary>LZ4HC_Insert() : update chains up to ip (excluded).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Insert(ref Ctx hc4, byte* ip)
    {
        ushort* chainTable = hc4.ChainTable;
        uint* hashTable = hc4.HashTable;
        byte* prefixPtr = hc4.PrefixStart;
        uint prefixIdx = hc4.DictLimit;
        uint target = (uint)(ip - prefixPtr) + prefixIdx;
        uint idx = hc4.NextToUpdate;

        while (idx < target)
        {
            uint h = HashPtr(prefixPtr + idx - prefixIdx);
            uint delta = idx - hashTable[h];
            if (delta > LZ4_DISTANCE_MAX) delta = LZ4_DISTANCE_MAX;
            chainTable[(ushort)idx] = (ushort)delta;
            hashTable[h] = idx;
            idx++;
        }

        hc4.NextToUpdate = target;
    }

    /// <summary>LZ4HC_countBack() : negative value, nb of common bytes before ip/match.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CountBack(byte* ip, byte* match, byte* iMin, byte* mMin)
    {
        int back = 0;
        int min = (int)Math.Max(iMin - ip, mMin - match);
        while ((back - min) > 3)
        {
            uint v = Read32(ip + back - 4) ^ Read32(match + back - 4);
            if (v != 0)
            {
                return back - (int)((uint)BitOperations.LeadingZeroCount(v) >> 3);
            }
            back -= 4;
        }
        // check remainder if any
        while ((back > min) && (ip[back - 1] == match[back - 1]))
            back--;
        return back;
    }

    /// <summary>LZ4HC_countPattern() : pattern32 must be a sample of repetitive pattern of length 1, 2 or 4.</summary>
    private static uint CountPattern(byte* ip, byte* iEnd, uint pattern32)
    {
        byte* iStart = ip;
        ulong pattern = pattern32 + ((ulong)pattern32 << 32);

        while (ip < iEnd - 7)
        {
            ulong diff = Read64(ip) ^ pattern;
            if (diff == 0) { ip += 8; continue; }
            ip += NbCommonBytes(diff);
            return (uint)(ip - iStart);
        }

        ulong patternByte = pattern;
        while ((ip < iEnd) && (*ip == (byte)patternByte))
        {
            ip++; patternByte >>= 8;
        }
        return (uint)(ip - iStart);
    }

    /// <summary>LZ4HC_reverseCountPattern()</summary>
    private static uint ReverseCountPattern(byte* ip, byte* iLow, uint pattern)
    {
        byte* iStart = ip;

        while (ip >= iLow + 4)
        {
            if (Read32(ip - 4) != pattern) break;
            ip -= 4;
        }
        {
            byte* bytePtr = (byte*)&pattern + 3;   // little endian
            while (ip > iLow)
            {
                if (ip[-1] != *bytePtr) break;
                ip--; bytePtr--;
            }
        }
        return (uint)(iStart - ip);
    }

    /// <summary>LZ4HC_protectDictEnd() : true if the match index is not within the last 3 bytes of the dictionary.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ProtectDictEnd(uint dictLimit, uint matchIndex) => (uint)((dictLimit - 1) - matchIndex) >= 3;

    /// <summary>LZ4HC_sparsestChain()</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint SparsestChain(ushort* chainTable, uint matchIndex, int longest, ref uint matchChainPos)
    {
        const int kTrigger = 4;
        uint distanceToNextMatch = 1;
        int end = longest - MINMATCH + 1;
        int step = 1;
        int accel = 1 << kTrigger;
        for (int pos = 0; pos < end; pos += step)
        {
            uint candidateDist = chainTable[(ushort)(matchIndex + (uint)pos)];
            step = accel++ >> kTrigger;
            if (candidateDist > distanceToNextMatch)
            {
                distanceToNextMatch = candidateDist;
                matchChainPos = (uint)pos;
                accel = 1 << kTrigger;
            }
        }
        return distanceToNextMatch;
    }

    /// <summary>LZ4HC_patternSegment() : prefix only (no extDict in single-shot mode).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool PatternSegment(ref Ctx hc4, uint candidateIdx, uint pattern, byte* iHighLimit, uint lowestMatchIndex,
        out nuint forward, out nuint back)
    {
        byte* prefixPtr = hc4.PrefixStart;
        uint prefixIdx = hc4.DictLimit;
        byte* matchPtr = prefixPtr + (candidateIdx - prefixIdx);
        if (Read32(matchPtr) != pattern) { forward = 0; back = 0; return false; }

        forward = CountPattern(matchPtr + sizeof(uint), iHighLimit, pattern) + sizeof(uint);
        back = ReverseCountPattern(matchPtr, prefixPtr, pattern);
        // don't go below lowestMatchIndex
        back = candidateIdx - Math.Max(candidateIdx - (uint)back, lowestMatchIndex);
        return true;
    }

    private enum Repeat { Untested, Not, Confirmed }

    /// <summary>LZ4HC_InsertAndGetWiderMatch() : noDictCtx.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Match InsertAndGetWiderMatch(ref Ctx hc4, byte* ip, byte* iLowLimit, byte* iHighLimit, int longest,
        int maxNbAttempts, bool patternAnalysis, bool chainSwap, bool favorDecSpeed)
    {
        ushort* chainTable = hc4.ChainTable;
        uint* hashTable = hc4.HashTable;
        byte* prefixPtr = hc4.PrefixStart;
        uint prefixIdx = hc4.DictLimit;
        uint ipIndex = (uint)(ip - prefixPtr) + prefixIdx;
        bool withinStartDistance = hc4.LowLimit + (LZ4_DISTANCE_MAX + 1) > ipIndex;
        uint lowestMatchIndex = withinStartDistance ? hc4.LowLimit : ipIndex - LZ4_DISTANCE_MAX;
        int lookBackLength = (int)(ip - iLowLimit);
        int maxLength = (int)(iHighLimit - iLowLimit);   // no match can be longer
        int nbAttempts = maxNbAttempts;
        uint matchChainPos = 0;
        uint pattern = Read32(ip);
        uint matchIndex;
        Repeat repeat = Repeat.Untested;
        nuint srcPatternLength = 0;
        int offset = 0, sBack = 0;

        // First Match
        Insert(ref hc4, ip);
        matchIndex = hashTable[HashPtr(ip)];

        while ((matchIndex >= lowestMatchIndex) && (nbAttempts > 0) && (longest < maxLength))
        {
            int matchLength = 0;
            nbAttempts--;
            if (favorDecSpeed && (ipIndex - matchIndex < 8))
            {
                // favorDecSpeed intentionally skips matches with offset < 8
            }
            else
            {
                // within current Prefix (matchIndex >= lowestMatchIndex >= prefixIdx : no extDict)
                byte* matchPtr = prefixPtr + (matchIndex - prefixIdx);
                if (Read16(iLowLimit + longest - 1) == Read16(matchPtr - lookBackLength + longest - 1))
                {
                    if (Read32(matchPtr) == pattern)
                    {
                        int back = lookBackLength != 0 ? CountBack(ip, matchPtr, iLowLimit, prefixPtr) : 0;
                        matchLength = MINMATCH + (int)Count(ip + MINMATCH, matchPtr + MINMATCH, iHighLimit);
                        matchLength -= back;
                        if (matchLength > longest)
                        {
                            longest = matchLength;
                            offset = (int)(ipIndex - matchIndex);
                            sBack = back;
                        }
                    }
                }
            }

            if (chainSwap && matchLength == longest && matchIndex + (uint)longest <= ipIndex)
            {
                // better match => select a better chain
                uint distanceToNextMatch = SparsestChain(chainTable, matchIndex, longest, ref matchChainPos);
                if (distanceToNextMatch > 1)
                {
                    if (distanceToNextMatch > matchIndex) break;   // avoid overflow
                    matchIndex -= distanceToNextMatch;
                    continue;
                }
            }

            {
                uint distNextMatch = chainTable[(ushort)matchIndex];
                if (patternAnalysis && distNextMatch == 1 && matchChainPos == 0)
                {
                    uint matchCandidateIdx = matchIndex - 1;
                    // may be a repeated pattern
                    if (repeat == Repeat.Untested)
                    {
                        if ((((pattern & 0xFFFF) == (pattern >> 16)) & ((pattern & 0xFF) == (pattern >> 24))))
                        {
                            repeat = Repeat.Confirmed;
                            srcPatternLength = CountPattern(ip + sizeof(uint), iHighLimit, pattern) + sizeof(uint);
                        }
                        else
                        {
                            repeat = Repeat.Not;
                        }
                    }
                    if ((repeat == Repeat.Confirmed) && (matchCandidateIdx >= lowestMatchIndex)
                        && ProtectDictEnd(prefixIdx, matchCandidateIdx)
                        && PatternSegment(ref hc4, matchCandidateIdx, pattern, iHighLimit, lowestMatchIndex,
                                          out nuint forwardPatternLength, out nuint backLength))
                    {
                        nuint currentSegmentLength = backLength + forwardPatternLength;
                        bool fullPatternFits = (currentSegmentLength >= srcPatternLength)
                                               && (forwardPatternLength <= srcPatternLength);
                        uint newMatchIndex = fullPatternFits
                            ? matchCandidateIdx + (uint)forwardPatternLength - (uint)srcPatternLength
                            : matchCandidateIdx - (uint)backLength;
                        if (!ProtectDictEnd(prefixIdx, newMatchIndex))
                        {
                            matchIndex = prefixIdx;
                            continue;
                        }
                        matchIndex = newMatchIndex;
                        if (!fullPatternFits && lookBackLength == 0)
                        {
                            // no back possible : the match length is known
                            nuint maxML = Math.Min(currentSegmentLength, srcPatternLength);
                            if ((nuint)longest < maxML)
                            {
                                if ((ulong)(ip - prefixPtr) + prefixIdx - matchIndex > LZ4_DISTANCE_MAX) break;
                                longest = (int)maxML;
                                offset = (int)(ipIndex - matchIndex);
                            }
                            {
                                uint distToNextPattern = chainTable[(ushort)matchIndex];
                                if (distToNextPattern > matchIndex) break;   // avoid overflow
                                matchIndex -= distToNextPattern;
                            }
                        }
                        continue;
                    }
                }
            }

            // follow current chain
            matchIndex -= chainTable[(ushort)(matchIndex + matchChainPos)];
        }

        Match md;
        md.Len = longest;
        md.Off = offset;
        md.Back = sBack;
        return md;
    }

    // ---------------------------------------------------------------- hash chain (levels 3-9)

    private static int CompressHashChain(ref Ctx ctx, byte* src, byte* dst, int inputSize, int maxOutputSize,
        int maxNbAttempts, bool limit)
    {
        bool patternAnalysis = maxNbAttempts > 128;   // levels 9+

        byte* ip = src;
        byte* anchor = ip;
        byte* iend = ip + inputSize;
        byte* mflimit;
        byte* matchlimit;

        byte* op = dst;
        byte* oend = op + maxOutputSize;

        byte* start0;
        byte* start2 = null;
        byte* start3 = null;
        Match m0, m1 = default, m2, m3;
        Match nomatch = default;

        if (inputSize < LZ4_minLength) goto _last_literals;
        mflimit = iend - MFLIMIT;
        matchlimit = iend - LASTLITERALS;

        // Main Loop
        while (ip <= mflimit)
        {
            m1 = InsertAndGetWiderMatch(ref ctx, ip, ip, matchlimit, MINMATCH - 1, maxNbAttempts, patternAnalysis, false, false);
            if (m1.Len < MINMATCH) { ip++; continue; }

            // saved, in case we would skip too much
            start0 = ip; m0 = m1;

        _Search2:
            // m1 (at ip) is the next match to encode, m0 (at start0 <= ip) its fallback.
            if (ip + m1.Len <= mflimit)
            {
                start2 = ip + m1.Len - 2;
                m2 = InsertAndGetWiderMatch(ref ctx, start2, ip + 0, matchlimit, m1.Len,
                                            maxNbAttempts, patternAnalysis, false, false);
                start2 += m2.Back;
            }
            else
            {
                m2 = nomatch;
            }

            if (m2.Len <= m1.Len)
            {
                // No better match => encode m1 immediately
                if (EncodeSequence(ref ip, ref op, ref anchor, m1.Len, m1.Off, limit, oend))
                    return 0;
                continue;
            }

            if ((start0 < ip) && (start2 < ip + m0.Len))
            {
                // m1 was skipped at least once, and m2 starts early enough : restore m0
                ip = start0; m1 = m0;
            }

            if ((start2 - ip) < 3)
            {
                // m1 too short before m2 : removed
                ip = start2;
                m1 = m2;
                goto _Search2;
            }

            // m2 (at start2) is the candidate after m1.
            while (true)
            {
                // m1 will be cut where m2 starts, but keeps up to OPTIMAL_ML bytes
                if ((start2 - ip) < OPTIMAL_ML)
                {
                    int gap = (int)(start2 - ip);
                    int newML = Math.Min(m1.Len, OPTIMAL_ML);
                    if (newML > gap + m2.Len - MINMATCH)
                        newML = gap + m2.Len - MINMATCH;
                    if (newML > gap)
                    {
                        // shift m2
                        start2 += newML - gap;
                        m2.Len -= newML - gap;
                    }
                }

                if (start2 + m2.Len <= mflimit)
                {
                    start3 = start2 + m2.Len - 3;
                    m3 = InsertAndGetWiderMatch(ref ctx, start3, start2, matchlimit, m2.Len,
                                                maxNbAttempts, patternAnalysis, false, false);
                    start3 += m3.Back;
                }
                else
                {
                    m3 = nomatch;
                }

                if ((m3.Len > m2.Len) && (start3 < ip + m1.Len + 3))
                {
                    // not enough room for m2 between m1 and m3
                    if (start3 >= (ip + m1.Len))
                    {
                        // m3 starts after m1 : encode m1, then m3 becomes m1, and m2 becomes the fallback m0
                        if (start2 < ip + m1.Len)
                        {
                            int correction = (int)(ip + m1.Len - start2);
                            start2 += correction;
                            m2.Len -= correction;
                            if (m2.Len < MINMATCH)
                            {
                                start2 = start3;
                                m2 = m3;
                            }
                        }

                        if (EncodeSequence(ref ip, ref op, ref anchor, m1.Len, m1.Off, limit, oend))
                            return 0;
                        ip = start3;
                        m1 = m3;

                        start0 = start2;
                        m0 = m2;
                        goto _Search2;
                    }

                    // m3 starts within m1 : m3 replaces m2
                    start2 = start3;
                    m2 = m3;
                    continue;
                }

                // encode m1, cut where m2 starts
                if (start2 < ip + m1.Len) m1.Len = (int)(start2 - ip);
                if (EncodeSequence(ref ip, ref op, ref anchor, m1.Len, m1.Off, limit, oend))
                    return 0;

                // m2 becomes m1
                ip = start2; m1 = m2;

                if (m3.Len <= m1.Len)
                {
                    // No better match => encode m1 (former m2)
                    if (EncodeSequence(ref ip, ref op, ref anchor, m1.Len, m1.Off, limit, oend))
                        return 0;
                    break;
                }

                // m3 becomes m2
                start2 = start3; m2 = m3;
            }
        }

    _last_literals:
        if (EncodeLastLiterals(ref ip, ref op, ref anchor, iend, limit, oend))
            return 0;
        return (int)(op - dst);
    }

    // ---------------------------------------------------------------- optimal parser (levels 10-12)

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int LiteralsPrice(int litlen)
    {
        int price = litlen;
        if (litlen >= (int)RUN_MASK)
            price += 1 + ((litlen - (int)RUN_MASK) / 255);
        return price * PRICE_SCALE;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SequencePrice(int litlen, int mlen)
    {
        int price = 1 + 2;   // token + 16-bit offset
        if (mlen >= (int)(ML_MASK + MINMATCH))
            price += 1 + ((mlen - (int)(ML_MASK + MINMATCH)) / 255);
        return price * PRICE_SCALE + LiteralsPrice(litlen);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int PricedLitlen(int llen)
    {
        const int reduceFrom = (int)RUN_MASK + 255;
        if (llen < reduceFrom) return llen;
        return reduceFrom + ((llen - (int)RUN_MASK) % 255);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Match FindLongestMatch(ref Ctx ctx, byte* ip, byte* iHighLimit, int nbSearches, bool favorDecSpeed)
    {
        Match md = InsertAndGetWiderMatch(ref ctx, ip, ip, iHighLimit, MINMATCH - 1, nbSearches, true, true, favorDecSpeed);
        if (md.Len < MINMATCH) return default;
        if (favorDecSpeed)
        {
            if ((md.Len > 18) & (md.Len <= 36)) md.Len = 18;   // favor dec.speed (shortcut)
        }
        return md;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetLiteral(Optimal* opt, int pos, int litlen, int price)
    {
        opt[pos].Mlen = 1;
        opt[pos].Off = 0;
        opt[pos].Litlen = litlen;
        opt[pos].Price = price;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetMatch(Optimal* opt, int pos, int mlen, int off, int price)
    {
        opt[pos].Mlen = mlen;
        opt[pos].Off = off;
        opt[pos].Litlen = 0;
        opt[pos].Price = price;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int RunStartPrice(Optimal* opt, int pos)
    {
        int ll = opt[pos].Litlen;
        return (ll <= pos) ? opt[pos - ll].Price : 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int AddMatch(Optimal* opt, int cur, Match match, int lastPos, bool favorDecSpeed)
    {
        int ll = opt[cur].Litlen;
        int fds = favorDecSpeed ? 1 : 0;
        int basePrice = RunStartPrice(opt, cur) + (favorDecSpeed ? SEQ_PRICE_FDS : 0);
        for (int ml = MINMATCH; ml <= match.Len; ml++)
        {
            int pos = cur + ml;
            int price = basePrice + SequencePrice(ll, ml);
            // on equal price, favorDecSpeed keeps the existing solution
            if (pos > lastPos + TRAILING_LITERALS
                || price <= opt[pos].Price - fds)
            {
                SetMatch(opt, pos, ml, match.Off, price);
                if ((ml == match.Len) && (lastPos < pos)) lastPos = pos;
            }
        }

        // complete following positions with literals
        for (int addLit = 1; addLit <= TRAILING_LITERALS; addLit++)
            SetLiteral(opt, lastPos + addLit, addLit, opt[lastPos].Price + LiteralsPrice(addLit));
        return lastPos;
    }

    private static int CompressOptimal(ref Ctx ctx, byte* source, byte* dst, int inputSize, int dstCapacity,
        int nbSearches, int nbSearchesSeq, int targetLength, bool limit, bool favorDecSpeed)
    {
        Optimal* opt = ctx.Opt;
        byte* ip = source;
        byte* anchor = ip;
        byte* iend = ip + inputSize;
        byte* mflimit;
        byte* matchlimit;
        byte* op = dst;
        byte* oend = op + dstCapacity;
        int sufficientLen = Math.Min(targetLength, LZ4_OPT_NUM - 1);

        if (inputSize < LZ4_minLength) goto _last_literals;
        mflimit = iend - MFLIMIT;
        matchlimit = iend - LASTLITERALS;

        // Main Loop
        while (ip <= mflimit)
        {
            int llen = PricedLitlen((int)(ip - anchor));
            int cur, lastPos;
            int lastSeqPos;   // position of the last sequence to encode
            Match lastSeq;

            Match firstMatch = FindLongestMatch(ref ctx, ip, matchlimit, nbSearches, favorDecSpeed);
            if (firstMatch.Len == 0) { ip++; continue; }

            if (firstMatch.Len > sufficientLen)
            {
                // good enough solution : immediate encoding
                lastSeqPos = 0;
                lastSeq = firstMatch;
                goto encode;
            }

            // set prices for first positions (literals)
            for (int rPos = 0; rPos < MINMATCH; rPos++)
                SetLiteral(opt, rPos, llen + rPos, LiteralsPrice(llen + rPos));
            lastPos = AddMatch(opt, 0, firstMatch, 0, favorDecSpeed);

            // check further positions
            for (cur = 1; cur < lastPos; cur++)
            {
                byte* curPtr = ip + cur;
                Match newMatch;
                int nbS = nbSearches;

                if (curPtr > mflimit) break;
                // not useful to search here if next position has same (or lower) cost
                if (opt[cur + 1].Price <= opt[cur].Price) continue;
                // favorDecSpeed : a match starting here might save some sequences : worth a cheaper search, if close to lastPos
                if (favorDecSpeed && (opt[cur + 1].Price < opt[cur].Price + PRICE_SCALE))
                {
                    if (lastPos - cur > SEQ_SEARCH_DIST) continue;
                    nbS = nbSearchesSeq;
                }

                newMatch = FindLongestMatch(ref ctx, curPtr, matchlimit, nbS, favorDecSpeed);
                if (newMatch.Len == 0) continue;

                if ((newMatch.Len > sufficientLen)
                    || (newMatch.Len + cur >= LZ4_OPT_NUM))
                {
                    // immediate encoding
                    lastSeqPos = cur;
                    lastSeq = newMatch;
                    goto encode;
                }

                lastPos = AddMatch(opt, cur, newMatch, lastPos, favorDecSpeed);
            }

            lastSeq = default;
            lastSeq.Len = opt[lastPos].Mlen;
            lastSeq.Off = opt[lastPos].Off;
            lastSeqPos = lastPos - lastSeq.Len;

        encode: // lastSeqPos and lastSeq must be set
            // Walk the path backward, moving each step to its starting position
            {
                int pos = lastSeqPos;
                int mlen = lastSeq.Len;
                int off = lastSeq.Off;
                while (pos > 0)
                {
                    int prevMlen = opt[pos].Mlen;
                    int prevOff = opt[pos].Off;
                    opt[pos].Mlen = mlen;
                    opt[pos].Off = off;
                    mlen = prevMlen;
                    off = prevOff;
                    pos -= mlen;
                }
                opt[0].Mlen = mlen;
                opt[0].Off = off;
            }

            // encode all recorded sequences in order
            {
                int rPos = 0;   // relative position (to ip)
                while (rPos <= lastSeqPos)
                {
                    int ml = opt[rPos].Mlen;
                    int offset = opt[rPos].Off;
                    if (ml == 1) { ip++; rPos++; continue; }   // literal
                    rPos += ml;
                    if (EncodeSequence(ref ip, ref op, ref anchor, ml, offset, limit, oend))
                        return 0;   // compression failed
                }
            }
        }

    _last_literals:
        if (EncodeLastLiterals(ref ip, ref op, ref anchor, iend, limit, oend))
            return 0;
        return (int)(op - dst);
    }
}
