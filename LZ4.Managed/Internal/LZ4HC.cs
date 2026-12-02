using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static LZ4.Managed.Internal.Mem;
using static System.Runtime.CompilerServices.Unsafe;

namespace LZ4.Managed.Internal;

/// <summary>
/// Port of the single-shot high compression path of lz4hc.c :
/// LZ4_compress_HC() / LZ4_compress_HC_extStateHC() with a freshly initialized state (no dictionary, no dictCtx),
/// covering the three strategies : lz4mid (level 2), lz4hc hash chain (levels 3-9), lz4opt optimal parser (levels 10-12).
/// Output is byte-identical to the native implementation.
/// </summary>
/// <remarks>
/// Positions are managed references (<c>ref byte</c>). In single-shot mode, the prefix (hc4->prefixStart) is the source :
/// it is passed explicitly as <c>prefixPtr</c>. The C helpers updating ip / op / anchor through pointers to pointers
/// (LZ4HC_encodeSequence, LZ4HC_encodeLastLiterals) return the number of bytes written instead.
/// </remarks>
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

    /// <summary>Returned by EncodeSequence / EncodeLastLiterals when dst is too small (limitedOutput).</summary>
    private const nint Overflow = -1;

    internal enum Strategy
    {
        Mid, HC, Opt
    }

    internal readonly struct CParams(Strategy strat, int nbSearches, int targetLength, int nbSearchesSeq)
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
        if (cLevel < 1)
        {
            cLevel = CLEVEL_DEFAULT;
        }

        cLevel = Math.Min(CLEVEL_MAX, cLevel);
        return ClTable[cLevel];
    }

    // ---------------------------------------------------------------- state

    [StructLayout(LayoutKind.Sequential)]
    internal struct Optimal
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

    /// <summary>LZ4HC_CCtx_internal (without prefixStart, passed as prefixPtr, nor the dictionary related fields).</summary>
    internal struct Ctx
    {
        public uint* HashTable;
        public ushort* ChainTable;
        public uint DictLimit;
        public uint LowLimit;
        public uint NextToUpdate;
        public bool FavorDecSpeed;
        public Optimal* Opt;
    }

    /// <summary>
    /// Working memory : tables (256 KB) and optimal parser buffer (64 KB), pinned.
    /// Single-shot compression uses one per thread ; each frame encoder stream owns one.
    /// </summary>
    internal sealed class Workspace
    {
        public readonly uint[] HashTable = GC.AllocateUninitializedArray<uint>(HASHTABLESIZE, pinned: true);
        public readonly ushort[] ChainTable = GC.AllocateUninitializedArray<ushort>(MAXD, pinned: true);
        public readonly Optimal[] Opt = GC.AllocateUninitializedArray<Optimal>(LZ4_OPT_NUM + TRAILING_LITERALS, pinned: true);

        /// <summary>
        /// Single-shot compression : the index the next call can start at without clearing the tables, at least 64 KB past
        /// every index they hold ; 0 when they must be cleared (new, or used by a frame).
        /// </summary>
        public uint NextIndex;
    }

    /// <summary>Highest index a single-shot call may reach without clearing the tables (indexes stay below 2 GB).</summary>
    private const uint ReuseIndexLimit = 0x7FFF0000 - (64 * KB);

    [ThreadStatic] private static Workspace? t_workspace;

    /// <summary>Tests : where the next single-shot call of this thread starts (0 : the tables will be cleared).</summary>
    internal static uint SingleShotNextIndex
    {
        get => (t_workspace ??= new Workspace()).NextIndex;
        set => (t_workspace ??= new Workspace()).NextIndex = value;
    }

    /// <summary>Tests : the highest index a single-shot call reaches without clearing the tables.</summary>
    internal const uint SingleShotReuseLimit = ReuseIndexLimit;

    // ---------------------------------------------------------------- hashing

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint HashPtr(ref byte p) => (ReadUnaligned<uint>(ref p) * 2654435761U) >> ((MINMATCH * 8) - HASH_LOG);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint MidHash4Ptr(ref byte p) => (ReadUnaligned<uint>(ref p) * 2654435761U) >> (32 - MID_HASHLOG);

    /// <summary>LZ4MID_hash7 of LZ4_readLE64 : hashes the lower 56 bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint MidHash8Ptr(ref byte p) => (uint)(((ReadUnaligned<ulong>(ref p) << (64 - 56)) * 58295818150454627UL) >> (64 - MID_HASHLOG));

    // ---------------------------------------------------------------- entry point

    /// <summary>
    /// LZ4_compress_HC() equivalent. favorDecSpeed matches LZ4_favorDecompressionSpeed() (only used by levels >= 10).
    /// </summary>
    public static int Compress(ref byte src, ref byte dst, int srcSize, int dstCapacity, int compressionLevel, bool favorDecSpeed)
    {
        // LZ4_setCompressionLevel()
        if (compressionLevel < 1)
        {
            compressionLevel = CLEVEL_DEFAULT;
        }

        if (compressionLevel > CLEVEL_MAX)
        {
            compressionLevel = CLEVEL_MAX;
        }

        bool limit = dstCapacity < LZ4Codec.CompressBound(srcSize);

        // LZ4HC_compress_generic_internal() : input sanitization
        if ((uint)srcSize > (uint)LZ4Codec.MaxInputSize)
        {
            return 0;
        }

        if (dstCapacity < 1)
        {
            return 0;
        }

        if (srcSize == 0)
        {
            dst = 0;
            return 1;
        }

        Workspace ws = t_workspace ??= new Workspace();
        CParams cParam = GetCLevelParams(compressionLevel);
        fixed (uint* hashTable = ws.HashTable)
        fixed (ushort* chainTable = ws.ChainTable)
        fixed (Optimal* opt = ws.Opt)
        {
            // LZ4_initStreamHC() : the state is zeroed ; LZ4HC_init_internal() : indexes start at 64 KB.
            // The hash chain and the optimal parser (levels 3 to 12) skip the clearing when the tables hold only indexes at
            // least 64 KB below the start : the search rejects every candidate below the start (lowestMatchIndex), and a
            // chain entry from such an index is clamped to LZ4_DISTANCE_MAX, as from a zeroed entry. Same output, as native
            // gives when a state is reused without being cleared. Level 2 (lz4mid) keeps a zeroed state.
            uint startIndex = ws.NextIndex;
            if (cParam.Strat == Strategy.Mid || startIndex == 0 || (ulong)startIndex + (uint)srcSize > ReuseIndexLimit)
            {
                new Span<uint>(hashTable, HASHTABLESIZE).Clear();
                new Span<ushort>(chainTable, MAXD).Clear();
                startIndex = 64 * KB;
            }

            ws.NextIndex = 0;   // until this call completes
            Ctx ctx;
            ctx.HashTable = hashTable;
            ctx.ChainTable = chainTable;
            ctx.DictLimit = startIndex;
            ctx.LowLimit = startIndex;
            ctx.NextToUpdate = startIndex;
            ctx.FavorDecSpeed = favorDecSpeed;
            ctx.Opt = opt;

            int result = CompressWithStrategy(ref ctx, cParam, ref src, ref src, ref dst, srcSize, dstCapacity, limit);
            ws.NextIndex = startIndex + (uint)srcSize + (64 * KB);
            return result;
        }
    }

    /// <summary>LZ4HC_compress_generic_internal() : runs the strategy of the level, for input [src, src + srcSize) of prefix prefixPtr.</summary>
    private static int CompressWithStrategy(ref Ctx ctx, CParams cParam, ref byte prefixPtr, ref byte src, ref byte dst,
        int srcSize, int dstCapacity, bool limit)
    {
        return cParam.Strat switch
        {
            Strategy.Mid => MidCompress(ref ctx, ref prefixPtr, ref src, ref dst, srcSize, dstCapacity, limit),
            Strategy.HC => CompressHashChain(ref ctx, ref prefixPtr, ref src, ref dst, srcSize, dstCapacity, cParam.NbSearches, limit),
            _ => CompressOptimal(ref ctx, ref prefixPtr, ref src, ref dst, srcSize, dstCapacity,
                    cParam.NbSearches, cParam.NbSearchesSeq, cParam.TargetLength, limit, ctx.FavorDecSpeed),
        };
    }

    // ---------------------------------------------------------------- frames (LZ4F_compressFrame())

    /// <summary>
    /// HC state of a frame (LZ4F_compressFrame()) : an extended LZ4_streamHC_t, zeroed at frame start (LZ4F_initLZ4State()),
    /// kept across the blocks of the frame. Its tables are those of a <see cref="Workspace"/>, which must remain alive.
    /// Linked blocks : HC indexes are frame positions + <see cref="IndexDelta"/> (64 KB at frame start).
    /// </summary>
    internal struct FrameState
    {
        internal Ctx Ctx;
        internal CParams Params;
        internal uint EndIndex;      // independent blocks : dictLimit + (end - prefixStart) of the previous block
        internal bool Started;       // linked blocks : LZ4HC_init_internal() done (first block)
        internal long IndexDelta;    // linked blocks : HC index of frame position p = p + IndexDelta
        internal long PrefixStart;   // linked blocks : frame position of prefixStart (0, or the dictionary reloaded at 2 GB)
    }

    /// <summary>LZ4F_initLZ4State() + LZ4F_startStream(), on the per-thread workspace (one-shot compression).</summary>
    public static void BeginFrame(ref FrameState state, int compressionLevel, bool favorDecSpeed) =>
        BeginFrame(ref state, t_workspace ??= new Workspace(), compressionLevel, favorDecSpeed);

    /// <summary>LZ4F_initLZ4State() + LZ4F_startStream() : zeroed tables, compression level, favorDecSpeed.</summary>
    public static void BeginFrame(ref FrameState state, Workspace ws, int compressionLevel, bool favorDecSpeed)
    {
        ws.NextIndex = 0;   // the frame fills the tables with its own indexes
        state = default;
        // pinned arrays (pinned object heap) : their address is stable
        state.Ctx.HashTable = (uint*)AsPointer(ref MemoryMarshal.GetArrayDataReference(ws.HashTable));
        state.Ctx.ChainTable = (ushort*)AsPointer(ref MemoryMarshal.GetArrayDataReference(ws.ChainTable));
        state.Ctx.Opt = (Optimal*)AsPointer(ref MemoryMarshal.GetArrayDataReference(ws.Opt));
        new Span<uint>(state.Ctx.HashTable, HASHTABLESIZE).Clear();
        new Span<ushort>(state.Ctx.ChainTable, MAXD).Clear();
        state.Ctx.DictLimit = 0;
        state.Ctx.LowLimit = 0;
        state.Ctx.NextToUpdate = 0;
        state.Ctx.FavorDecSpeed = favorDecSpeed;
        state.EndIndex = 0;

        // LZ4_setCompressionLevel()
        if (compressionLevel < 1)
        {
            compressionLevel = CLEVEL_DEFAULT;
        }

        state.Params = GetCLevelParams(Math.Min(compressionLevel, CLEVEL_MAX));
    }

    /// <summary>
    /// LZ4F_compressBlockHC_continue() : LZ4_compress_HC_continue() on consecutive blocks of a frame.
    /// The stream starts at the first block (LZ4HC_init_internal() : indexes from 64 KB), and continues in prefix mode :
    /// the prefix is the frame start, all previous blocks are history (within LZ4_DISTANCE_MAX).
    /// The history in memory can be limited to a window : <paramref name="window"/> holds the frame from position
    /// <paramref name="windowPos"/> to the end of the block (at <paramref name="blockPos"/>), and must start at or before
    /// <see cref="HistoryStart"/> of the previous block. When indexes would exceed 2 GB, the stream restarts from the last
    /// 64 KB as dictionary (LZ4_loadDictHC()), as native.
    /// </summary>
    public static int CompressLinkedBlock(ref FrameState state, ref byte window, long windowPos, long blockPos, ref byte dst,
        int blockSize, int dstCapacity)
    {
        if (!state.Started)
        {
            // LZ4HC_init_internal() : prefixStart == first block
            state.Started = true;
            state.PrefixStart = blockPos;
            state.IndexDelta = (64 * KB) - blockPos;
            state.Ctx.DictLimit = 64 * KB;
            state.Ctx.LowLimit = 64 * KB;
            state.Ctx.NextToUpdate = 64 * KB;
        }
        else if (blockPos + state.IndexDelta > 1L << 31)
        {
            // Check overflow : (end - prefixStart) + dictLimit > 2 GB
            LoadDict(ref state, ref window, windowPos, blockPos - (64 * KB), 64 * KB);
        }

        if ((uint)blockSize > (uint)LZ4Codec.MaxInputSize || dstCapacity < 1)
        {
            return 0;
        }

        if (blockSize == 0)
        {
            dst = 0;
            return 1;
        }

        // prefix : the window start, or prefixStart if later (no position before it is referenced)
        long prefixPos = Math.Max(windowPos, state.PrefixStart);
        state.Ctx.DictLimit = (uint)(prefixPos + state.IndexDelta);
        ref byte prefixPtr = ref Add(ref window, (nint)(prefixPos - windowPos));
        bool limit = dstCapacity < LZ4Codec.CompressBound(blockSize);
        return CompressWithStrategy(ref state.Ctx, state.Params, ref prefixPtr, ref Add(ref window, (nint)(blockPos - windowPos)), ref dst,
            blockSize, dstCapacity, limit);
    }

    /// <summary>
    /// Linked blocks : frame position from which the history must be kept in memory to compress the next block,
    /// after a block ending at <paramref name="blockEnd"/> : the last 64 KB, and the positions not inserted
    /// into the hash chains yet (nextToUpdate, which lazy insertion can leave a block behind ; not used by lz4mid).
    /// </summary>
    public static long HistoryStart(ref FrameState state, long blockEnd)
    {
        long start = blockEnd - (64 * KB);
        if (state.Started && state.Params.Strat != Strategy.Mid)
        {
            start = Math.Min(start, state.Ctx.NextToUpdate - state.IndexDelta);
        }

        return Math.Max(start, state.Started ? state.PrefixStart : 0);
    }

    /// <summary>
    /// LZ4_loadDictHC() : the stream restarts (zeroed tables, same parameters) with the dictionary at frame position
    /// <paramref name="dictPos"/> (<paramref name="dictSize"/> bytes, within the window) as prefix, indexed from 64 KB.
    /// </summary>
    private static void LoadDict(ref FrameState state, ref byte window, long windowPos, long dictPos, int dictSize)
    {
        new Span<uint>(state.Ctx.HashTable, HASHTABLESIZE).Clear();
        new Span<ushort>(state.Ctx.ChainTable, MAXD).Clear();
        state.PrefixStart = dictPos;
        state.IndexDelta = (64 * KB) - dictPos;
        state.Ctx.DictLimit = 64 * KB;
        state.Ctx.LowLimit = 64 * KB;
        state.Ctx.NextToUpdate = 64 * KB;
        ref byte dict = ref Add(ref window, (nint)(dictPos - windowPos));
        if (state.Params.Strat == Strategy.Mid)
        {
            MidFillHTable(ref state.Ctx, ref dict, dictSize);
        }
        else if (dictSize >= 4)
        {
            Insert(ref state.Ctx, ref dict, ref Add(ref dict, dictSize - 3));   // LZ4HC_Insert(ctx, end - 3)
        }
    }

    /// <summary>LZ4MID_fillHTable() : fills the lz4mid hash tables with references into the dictionary (the prefix).</summary>
    private static void MidFillHTable(ref Ctx ctx, ref byte prefixPtr, int size)
    {
        uint* hash4Table = ctx.HashTable;
        uint* hash8Table = hash4Table + MID_HASHTABLESIZE;
        uint prefixIdx = ctx.DictLimit;
        uint target = prefixIdx + (uint)size - MID_HASHSIZE;
        uint idx = ctx.NextToUpdate;
        if (size <= MID_HASHSIZE)
        {
            return;
        }

        for (; idx < target; idx += 3)
        {
            hash4Table[MidHash4Ptr(ref Add(ref prefixPtr, idx - prefixIdx))] = idx;
            hash8Table[MidHash8Ptr(ref Add(ref prefixPtr, idx + 1 - prefixIdx))] = idx + 1;
        }

        idx = (size > (32 * KB) + MID_HASHSIZE) ? target - (32 * KB) : ctx.NextToUpdate;
        for (; idx < target; idx += 1)
        {
            hash8Table[MidHash8Ptr(ref Add(ref prefixPtr, idx - prefixIdx))] = idx;
        }

        ctx.NextToUpdate = target;
    }

    /// <summary>
    /// LZ4F_compressBlockHC() : LZ4_resetStreamHC_fast() then LZ4_compress_HC_extStateHC_fastReset() for each block.
    /// Tables are not cleared : the indexes of each block start 64 KB beyond the end of the previous one,
    /// so that its entries are out of reach (LZ4HC_init_internal()), until indexes exceed 1 GB (tables cleared then).
    /// </summary>
    public static int CompressIndependentBlock(ref FrameState state, ref byte src, ref byte dst, int blockSize, int dstCapacity)
    {
        uint start = state.EndIndex;
        if (start > 1u << 30)
        {
            new Span<uint>(state.Ctx.HashTable, HASHTABLESIZE).Clear();
            new Span<ushort>(state.Ctx.ChainTable, MAXD).Clear();
            start = 0;
        }

        start += 64 * KB;
        state.Ctx.DictLimit = start;
        state.Ctx.LowLimit = start;
        state.Ctx.NextToUpdate = start;
        state.EndIndex = start + (uint)blockSize;

        if ((uint)blockSize > (uint)LZ4Codec.MaxInputSize || dstCapacity < 1)
        {
            return 0;
        }

        if (blockSize == 0)
        {
            dst = 0;
            return 1;
        }

        bool limit = dstCapacity < LZ4Codec.CompressBound(blockSize);
        return CompressWithStrategy(ref state.Ctx, state.Params, ref src, ref src, ref dst, blockSize, dstCapacity, limit);
    }

    // ---------------------------------------------------------------- encoding

    /// <summary>
    /// LZ4HC_encodeSequence() : encodes the literals [anchor, ip) and a match at ip into op.
    /// Returns the number of bytes written into op, or <see cref="Overflow"/> if oend would be exceeded (limit only).
    /// On success, the caller advances op by the returned size, ip by matchLength, and sets anchor = ip.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static nint EncodeSequence(ref byte ip, ref byte anchor, ref byte op, int matchLength, int offset, bool limit, ref byte oend)
    {
        ref byte token = ref op;
        ref byte o = ref Add(ref op, 1);

        // Encode Literal length
        {
            nint litLen = ByteOffset(ref anchor, ref ip);
            // Check output limit : op + litLen/255 + litLen + (2+1+LASTLITERALS) > oend
            if (limit && ((litLen / 255) + litLen + (2 + 1 + LASTLITERALS) > ByteOffset(ref o, ref oend)))
            {
                return Overflow;
            }

            if (litLen >= (nint)RUN_MASK)
            {
                nint len = litLen - (nint)RUN_MASK;
                token = (byte)(RUN_MASK << ML_BITS);
                for (; len >= 255; len -= 255)
                {
                    o = 255;
                    o = ref Add(ref o, 1);
                }
                o = (byte)len;
                o = ref Add(ref o, 1);
            }
            else
            {
                token = (byte)(litLen << ML_BITS);
            }

            // Copy Literals
            WildCopy8(ref o, ref anchor, ref Add(ref o, litLen));
            o = ref Add(ref o, litLen);
        }

        // Encode Offset
        WriteUnaligned<ushort>(ref o, (ushort)offset);
        o = ref Add(ref o, 2);

        // Encode MatchLength
        {
            nint mlCode = (nint)matchLength - MINMATCH;
            if (limit && ((mlCode / 255) + (1 + LASTLITERALS) > ByteOffset(ref o, ref oend)))
            {
                return Overflow;
            }

            if (mlCode >= (nint)ML_MASK)
            {
                token += (byte)ML_MASK;
                mlCode -= (nint)ML_MASK;
                for (; mlCode >= 510; mlCode -= 510)
                {
                    o = 255;
                    Add(ref o, 1) = 255;
                    o = ref Add(ref o, 2);
                }
                if (mlCode >= 255)
                {
                    mlCode -= 255;
                    o = 255;
                    o = ref Add(ref o, 1);
                }
                o = (byte)mlCode;
                o = ref Add(ref o, 1);
            }
            else
            {
                token += (byte)mlCode;
            }
        }

        return ByteOffset(ref op, ref o);
    }

    /// <summary>
    /// LZ4HC_encodeLastLiterals() (limitedOutput / notLimited) : encodes [anchor, iend) into op.
    /// Returns the number of bytes written, or <see cref="Overflow"/> if dst is too small.
    /// </summary>
    private static nint EncodeLastLiterals(ref byte anchor, ref byte op, ref byte iend, bool limit, ref byte oend)
    {
        nint lastRunSize = ByteOffset(ref anchor, ref iend);
        nint llAdd = (lastRunSize + 255 - (nint)RUN_MASK) / 255;
        nint totalSize = 1 + llAdd + lastRunSize;
        if (limit && (ByteOffset(ref op, ref oend) < totalSize))
        {
            return Overflow;
        }

        ref byte o = ref op;
        if (lastRunSize >= (nint)RUN_MASK)
        {
            nint accumulator = lastRunSize - (nint)RUN_MASK;
            o = (byte)(RUN_MASK << ML_BITS);
            o = ref Add(ref o, 1);
            for (; accumulator >= 255; accumulator -= 255)
            {
                o = 255;
                o = ref Add(ref o, 1);
            }
            o = (byte)accumulator;
            o = ref Add(ref o, 1);
        }
        else
        {
            o = (byte)(lastRunSize << ML_BITS);
            o = ref Add(ref o, 1);
        }
        MemoryMarshal.CreateReadOnlySpan(ref anchor, (int)lastRunSize).CopyTo(MemoryMarshal.CreateSpan(ref o, (int)lastRunSize));
        o = ref Add(ref o, lastRunSize);
        return ByteOffset(ref op, ref o);
    }

    // ---------------------------------------------------------------- lz4mid (level 2)

    /// <summary>LZ4MID_countMatch() : no extDict in single-shot mode.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint MidCountMatch(ref byte ip, uint ipIndex, uint pos, ref byte matchlimit, ref byte prefixPtr, uint prefixIdx)
    {
        if (ipIndex - pos > LZ4_DISTANCE_MAX)
        {
            return 0;
        }

        if (pos >= prefixIdx)
        {
            return Count(ref ip, ref Add(ref prefixPtr, pos - prefixIdx), ref matchlimit);
        }
        return 0;   // pos >= dictIdx impossible : dictIdx == prefixIdx
    }

    private static int MidCompress(ref Ctx ctx, ref byte prefixPtr, ref byte src, ref byte dst, int srcSize, int maxOutputSize, bool limit)
    {
        uint* hash4Table = ctx.HashTable;
        uint* hash8Table = hash4Table + MID_HASHTABLESIZE;
        ref byte ip = ref src;
        ref byte anchor = ref ip;
        ref byte iend = ref Add(ref src, srcSize);
        ref byte matchlimit = ref src;   // set after the size check
        nint mflimit = 0;                // position of iend - MFLIMIT (a skip can jump beyond the input)
        ref byte op = ref dst;
        ref byte oend = ref Add(ref dst, maxOutputSize);

        uint prefixIdx = ctx.DictLimit;
        uint ilimitIdx;
        nint written;

        if (srcSize < LZ4_minLength)
        {
            goto _lz4mid_last_literals;
        }

        mflimit = srcSize - MFLIMIT;
        matchlimit = ref Subtract(ref iend, LASTLITERALS);
        ilimitIdx = (uint)(ByteOffset(ref prefixPtr, ref src) + srcSize - MID_HASHSIZE) + prefixIdx;

        // main loop
        while (ByteOffset(ref src, ref ip) <= mflimit)
        {
            uint ipIndex = (uint)ByteOffset(ref prefixPtr, ref ip) + prefixIdx;
            uint matchLength;
            uint matchDistance;
            // search long match
            {
                uint h8 = MidHash8Ptr(ref ip);
                uint pos8 = hash8Table[h8];
                hash8Table[h8] = ipIndex;
                matchLength = MidCountMatch(ref ip, ipIndex, pos8, ref matchlimit, ref prefixPtr, prefixIdx);
                matchDistance = ipIndex - pos8;
            }
            // search short match
            if (matchLength < MINMATCH)
            {
                uint h4 = MidHash4Ptr(ref ip);
                uint pos4 = hash4Table[h4];
                hash4Table[h4] = ipIndex;
                matchLength = MidCountMatch(ref ip, ipIndex, pos4, ref matchlimit, ref prefixPtr, prefixIdx);
                matchDistance = ipIndex - pos4;
            }
            if (matchLength >= MINMATCH)
            {
                if ((matchLength < 8) && (ByteOffset(ref src, ref ip) < mflimit))
                {
                    // short match : check ip+1 for longer, except ip itself
                    uint h8 = MidHash8Ptr(ref Add(ref ip, 1));
                    uint pos8 = hash8Table[h8];
                    uint ml2 = MidCountMatch(ref Add(ref ip, 1), ipIndex + 1, pos8, ref matchlimit, ref prefixPtr, prefixIdx);
                    if ((ml2 > matchLength) && (pos8 != ipIndex))
                    {
                        hash8Table[h8] = ipIndex + 1;
                        ip = ref Add(ref ip, 1);
                        matchLength = ml2;
                        matchDistance = ipIndex + 1 - pos8;
                    }
                }
                goto _lz4mid_encode_sequence;
            }
            // no match found : skip faster over incompressible data (the loop ends if ip goes beyond mflimit)
            {
                nint step = 1 + (ByteOffset(ref anchor, ref ip) >> 9);
                if (ByteOffset(ref src, ref ip) + step > mflimit)
                {
                    break;
                }

                ip = ref Add(ref ip, step);
            }
            continue;

        _lz4mid_encode_sequence:
            // catch back
            while ((IsAddressGreaterThan(ref ip, ref anchor) & ((uint)ByteOffset(ref prefixPtr, ref ip) > matchDistance))
                   && (Subtract(ref ip, 1) == Subtract(ref ip, (nint)matchDistance + 1)))
            {
                ip = ref Subtract(ref ip, 1);
                matchLength++;
            }

            // fill table with beginning of match
            {
                uint startMatchIdx = (uint)ByteOffset(ref prefixPtr, ref ip) + prefixIdx;
                hash8Table[MidHash8Ptr(ref Add(ref ip, 1))] = startMatchIdx + 1;
                hash8Table[MidHash8Ptr(ref Add(ref ip, 2))] = startMatchIdx + 2;
                hash4Table[MidHash4Ptr(ref Add(ref ip, 1))] = startMatchIdx + 1;
            }

            // encode
            written = EncodeSequence(ref ip, ref anchor, ref op, (int)matchLength, (int)matchDistance, limit, ref oend);
            if (written == Overflow)
            {
                return 0;   // compression failed
            }

            op = ref Add(ref op, written);
            ip = ref Add(ref ip, (int)matchLength);
            anchor = ref ip;

            // fill table with end of match
            {
                uint endMatchIdx = (uint)ByteOffset(ref prefixPtr, ref ip) + prefixIdx;
                uint pos_m2 = endMatchIdx - 2;
                if (pos_m2 < ilimitIdx)
                {
                    if (ByteOffset(ref prefixPtr, ref ip) > 5)
                    {
                        hash8Table[MidHash8Ptr(ref Subtract(ref ip, 5))] = endMatchIdx - 5;
                    }
                    hash8Table[MidHash8Ptr(ref Subtract(ref ip, 3))] = endMatchIdx - 3;
                    hash8Table[MidHash8Ptr(ref Subtract(ref ip, 2))] = endMatchIdx - 2;
                    hash4Table[MidHash4Ptr(ref Subtract(ref ip, 2))] = endMatchIdx - 2;
                    hash4Table[MidHash4Ptr(ref Subtract(ref ip, 1))] = endMatchIdx - 1;
                }
            }
        }

    _lz4mid_last_literals:
        written = EncodeLastLiterals(ref anchor, ref op, ref iend, limit, ref oend);
        if (written == Overflow)
        {
            return 0;   // not enough space in dst
        }

        return (int)(ByteOffset(ref dst, ref op) + written);
    }

    // ---------------------------------------------------------------- HC search

    /// <summary>LZ4HC_Insert() : update chains up to ip (excluded).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Insert(ref Ctx hc4, ref byte prefixPtr, ref byte ip)
    {
        ushort* chainTable = hc4.ChainTable;
        uint* hashTable = hc4.HashTable;
        uint prefixIdx = hc4.DictLimit;
        uint target = (uint)ByteOffset(ref prefixPtr, ref ip) + prefixIdx;
        uint idx = hc4.NextToUpdate;

        while (idx < target)
        {
            uint h = HashPtr(ref Add(ref prefixPtr, idx - prefixIdx));
            uint delta = idx - hashTable[h];
            if (delta > LZ4_DISTANCE_MAX)
            {
                delta = LZ4_DISTANCE_MAX;
            }

            chainTable[(ushort)idx] = (ushort)delta;
            hashTable[h] = idx;
            idx++;
        }

        hc4.NextToUpdate = target;
    }

    /// <summary>LZ4HC_countBack() : negative value, nb of common bytes before ip/match.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CountBack(ref byte ip, ref byte match, ref byte iMin, ref byte mMin)
    {
        int back = 0;
        int min = (int)Math.Max(ByteOffset(ref ip, ref iMin), ByteOffset(ref match, ref mMin));
        while ((back - min) > 3)
        {
            uint v = ReadUnaligned<uint>(ref Add(ref ip, back - 4)) ^ ReadUnaligned<uint>(ref Add(ref match, back - 4));
            if (v != 0)
            {
                return back - (int)((uint)BitOperations.LeadingZeroCount(v) >> 3);
            }
            back -= 4;
        }
        // check remainder if any
        while ((back > min) && (Add(ref ip, back - 1) == Add(ref match, back - 1)))
        {
            back--;
        }

        return back;
    }

    /// <summary>LZ4HC_countPattern() : pattern32 must be a sample of repetitive pattern of length 1, 2 or 4.</summary>
    private static uint CountPattern(ref byte ip, ref byte iEnd, uint pattern32)
    {
        nint pos = 0;
        nint end = ByteOffset(ref ip, ref iEnd);
        ulong pattern = pattern32 + ((ulong)pattern32 << 32);

        while (pos < end - 7)
        {
            ulong diff = ReadUnaligned<ulong>(ref Add(ref ip, pos)) ^ pattern;
            if (diff == 0)
            {
                pos += 8;
                continue;
            }
            return (uint)(pos + (nint)((uint)BitOperations.TrailingZeroCount(diff) >> 3));
        }

        ulong patternByte = pattern;
        while ((pos < end) && (Add(ref ip, pos) == (byte)patternByte))
        {
            pos++;
            patternByte >>= 8;
        }
        return (uint)pos;
    }

    /// <summary>LZ4HC_reverseCountPattern()</summary>
    private static uint ReverseCountPattern(ref byte ip, ref byte iLow, uint pattern)
    {
        nint back = 0;
        nint avail = ByteOffset(ref iLow, ref ip);

        while (avail - back >= 4)
        {
            if (ReadUnaligned<uint>(ref Subtract(ref ip, back + 4)) != pattern)
            {
                break;
            }

            back += 4;
        }
        {
            int byteIdx = 3;   // bytes of pattern, in memory order (little endian), compared backwards
            while (avail - back > 0)
            {
                if (Subtract(ref ip, back + 1) != (byte)(pattern >> (8 * byteIdx)))
                {
                    break;
                }

                back++;
                byteIdx--;
            }
        }
        return (uint)back;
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
    private static bool PatternSegment(ref Ctx hc4, ref byte prefixPtr, uint candidateIdx, uint pattern, ref byte iHighLimit,
        uint lowestMatchIndex, out nuint forward, out nuint back)
    {
        uint prefixIdx = hc4.DictLimit;
        ref byte matchPtr = ref Add(ref prefixPtr, candidateIdx - prefixIdx);
        if (ReadUnaligned<uint>(ref matchPtr) != pattern)
        {
            forward = 0;
            back = 0;
            return false;
        }

        forward = CountPattern(ref Add(ref matchPtr, sizeof(uint)), ref iHighLimit, pattern) + sizeof(uint);
        back = ReverseCountPattern(ref matchPtr, ref prefixPtr, pattern);
        // don't go below lowestMatchIndex
        back = candidateIdx - Math.Max(candidateIdx - (uint)back, lowestMatchIndex);
        return true;
    }

    private enum Repeat
    {
        Untested, Not, Confirmed
    }

    // compile-time switches of the search : generic value-type parameters are specialized by the JIT, so that each
    // instantiation keeps only its own branches, as the C version relies on inlining with constant arguments for.
    internal interface IFlag
    {
        static abstract bool Value { get; }
    }
    internal struct On : IFlag
    {
        public static bool Value => true;
    }
    internal struct Off : IFlag
    {
        public static bool Value => false;
    }

    /// <summary>State a repeated pattern updates, out of the search loop (<see cref="AnalyzePattern"/>).</summary>
    private struct PatternState
    {
        public uint MatchIndex;
        public int Longest;
        public int Offset;
        public Repeat Repeat;
        public nuint SrcPatternLength;
    }

    private const int PatternFollowChain = 0;   // not a usable pattern : follow the chain as usual
    private const int PatternContinue = 1;      // the search goes on at state.MatchIndex
    private const int PatternStop = 2;          // the search ends

    /// <summary>
    /// The pattern analysis of LZ4HC_InsertAndGetWiderMatch() : the candidate is one position past another of the same hash,
    /// maybe a repeated pattern, which the chain would walk a position at a time. Rare : a method of its own, so that the
    /// search loop keeps its values in registers ; the state it updates goes through <paramref name="state"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int AnalyzePattern(ref Ctx hc4, ref byte prefixPtr, ref byte ip, ref byte iHighLimit, uint pattern,
        uint lowestMatchIndex, uint ipIndex, int lookBackLength, ref PatternState state)
    {
        uint prefixIdx = hc4.DictLimit;
        uint matchCandidateIdx = state.MatchIndex - 1;
        // may be a repeated pattern
        if (state.Repeat == Repeat.Untested)
        {
            if ((((pattern & 0xFFFF) == (pattern >> 16)) & ((pattern & 0xFF) == (pattern >> 24))))
            {
                state.Repeat = Repeat.Confirmed;
                state.SrcPatternLength = CountPattern(ref Add(ref ip, sizeof(uint)), ref iHighLimit, pattern) + sizeof(uint);
            }
            else
            {
                state.Repeat = Repeat.Not;
            }
        }

        if (!((state.Repeat == Repeat.Confirmed) && (matchCandidateIdx >= lowestMatchIndex)
            && ProtectDictEnd(prefixIdx, matchCandidateIdx)
            && PatternSegment(ref hc4, ref prefixPtr, matchCandidateIdx, pattern, ref iHighLimit, lowestMatchIndex,
                              out nuint forwardPatternLength, out nuint backLength)))
        {
            return PatternFollowChain;
        }

        nuint srcPatternLength = state.SrcPatternLength;
        nuint currentSegmentLength = backLength + forwardPatternLength;
        bool fullPatternFits = (currentSegmentLength >= srcPatternLength)
                               && (forwardPatternLength <= srcPatternLength);
        uint newMatchIndex = fullPatternFits
            ? matchCandidateIdx + (uint)forwardPatternLength - (uint)srcPatternLength
            : matchCandidateIdx - (uint)backLength;
        if (!ProtectDictEnd(prefixIdx, newMatchIndex))
        {
            state.MatchIndex = prefixIdx;
            return PatternContinue;
        }

        uint matchIndex = newMatchIndex;
        if (!fullPatternFits && lookBackLength == 0)
        {
            // no back possible : the match length is known
            nuint maxML = Math.Min(currentSegmentLength, srcPatternLength);
            if ((nuint)state.Longest < maxML)
            {
                if ((ulong)ipIndex - matchIndex > LZ4_DISTANCE_MAX)
                {
                    return PatternStop;
                }

                state.Longest = (int)maxML;
                state.Offset = (int)(ipIndex - matchIndex);
            }

            uint distToNextPattern = hc4.ChainTable[(ushort)matchIndex];
            if (distToNextPattern > matchIndex)
            {
                return PatternStop;   // avoid overflow
            }

            matchIndex -= distToNextPattern;
        }

        state.MatchIndex = matchIndex;
        return PatternContinue;
    }

    /// <summary>LZ4HC_InsertAndGetWiderMatch() : noDictCtx.</summary>
    /// <remarks>
    /// The search loop keeps the 2 bytes a candidate must match to be longer (at longest - 1) and their position relative to
    /// the candidate, refreshed when <c>longest</c> grows, and leaves the pattern analysis to <see cref="AnalyzePattern"/>.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Match InsertAndGetWiderMatch<TPattern, TSwap, TFavor>(ref Ctx hc4, ref byte prefixPtr, ref byte ip, ref byte iLowLimit,
        ref byte iHighLimit, int longest, int maxNbAttempts)
        where TPattern : struct, IFlag
        where TSwap : struct, IFlag
        where TFavor : struct, IFlag
    {
        ushort* chainTable = hc4.ChainTable;
        uint* hashTable = hc4.HashTable;
        uint prefixIdx = hc4.DictLimit;
        uint ipIndex = (uint)ByteOffset(ref prefixPtr, ref ip) + prefixIdx;
        bool withinStartDistance = hc4.LowLimit + (LZ4_DISTANCE_MAX + 1) > ipIndex;
        uint lowestMatchIndex = withinStartDistance ? hc4.LowLimit : ipIndex - LZ4_DISTANCE_MAX;
        int lookBackLength = (int)ByteOffset(ref iLowLimit, ref ip);
        int maxLength = (int)ByteOffset(ref iLowLimit, ref iHighLimit);   // no match can be longer
        int nbAttempts = maxNbAttempts;
        uint matchChainPos = 0;
        uint pattern = ReadUnaligned<uint>(ref ip);
        uint matchIndex;
        int offset = 0, sBack = 0;

        // repeat and srcPatternLength are used only by the pattern analysis : kept in its state (memory), not in registers
        PatternState state;
        state.MatchIndex = 0;
        state.Longest = 0;
        state.Offset = 0;
        state.Repeat = Repeat.Untested;
        state.SrcPatternLength = 0;

        // LZ4_read16(iLowLimit + longest - 1) == LZ4_read16(matchPtr - lookBackLength + longest - 1) : the needle, and its
        // position from the candidate, change only with longest
        ushort needle = ReadUnaligned<ushort>(ref Add(ref iLowLimit, longest - 1));
        nint needleOffset = longest - 1 - lookBackLength;

        // First Match
        Insert(ref hc4, ref prefixPtr, ref ip);
        matchIndex = hashTable[HashPtr(ref ip)];

        // longest < maxLength is tested where longest grows, not on every candidate : once longest reaches maxLength, the rest
        // of the iteration can't change the match found (the pattern analysis only lengthens a match without look back, which
        // then can't be longer than maxLength), so leaving right away gives the same result.
        if (longest >= maxLength)
        {
            nbAttempts = 0;
        }

        while ((matchIndex >= lowestMatchIndex) && (nbAttempts > 0))
        {
            int matchLength = 0;
            nbAttempts--;
            if (TFavor.Value && (ipIndex - matchIndex < 8))
            {
                // favorDecSpeed intentionally skips matches with offset < 8
            }
            else
            {
                // within current Prefix (matchIndex >= lowestMatchIndex >= prefixIdx : no extDict)
                ref byte matchPtr = ref Add(ref prefixPtr, (nint)(matchIndex - prefixIdx));
                if (ReadUnaligned<ushort>(ref Add(ref matchPtr, needleOffset)) == needle
                    && ReadUnaligned<uint>(ref matchPtr) == pattern)
                {
                    int back = lookBackLength != 0 ? CountBack(ref ip, ref matchPtr, ref iLowLimit, ref prefixPtr) : 0;
                    matchLength = MINMATCH + (int)Count(ref Add(ref ip, MINMATCH), ref Add(ref matchPtr, MINMATCH), ref iHighLimit);
                    matchLength -= back;
                    if (matchLength > longest)
                    {
                        longest = matchLength;
                        offset = (int)(ipIndex - matchIndex);
                        sBack = back;
                        if (longest >= maxLength)
                        {
                            break;
                        }

                        needle = ReadUnaligned<ushort>(ref Add(ref iLowLimit, longest - 1));
                        needleOffset = longest - 1 - lookBackLength;
                    }
                }
            }

            if (TSwap.Value && matchLength == longest && matchIndex + (uint)longest <= ipIndex)
            {
                // better match => select a better chain
                uint distanceToNextMatch = SparsestChain(chainTable, matchIndex, longest, ref matchChainPos);
                if (distanceToNextMatch > 1)
                {
                    if (distanceToNextMatch > matchIndex)
                    {
                        break;   // avoid overflow
                    }

                    matchIndex -= distanceToNextMatch;
                    continue;
                }
            }

            uint distNextMatch = chainTable[(ushort)matchIndex];
            if (TPattern.Value && distNextMatch == 1 && matchChainPos == 0 && state.Repeat != Repeat.Not)
            {
                state.MatchIndex = matchIndex;
                state.Longest = longest;
                state.Offset = offset;
                int next = AnalyzePattern(ref hc4, ref prefixPtr, ref ip, ref iHighLimit, pattern, lowestMatchIndex, ipIndex,
                    lookBackLength, ref state);
                if (next == PatternStop)
                {
                    longest = state.Longest;   // a pattern may have lengthened the match before the search stopped
                    offset = state.Offset;
                    break;
                }

                if (next == PatternContinue)
                {
                    matchIndex = state.MatchIndex;
                    if (state.Longest != longest)
                    {
                        longest = state.Longest;
                        offset = state.Offset;
                        if (longest >= maxLength)
                        {
                            break;
                        }

                        needle = ReadUnaligned<ushort>(ref Add(ref iLowLimit, longest - 1));
                        needleOffset = longest - 1 - lookBackLength;
                    }

                    continue;
                }

                // not a usable pattern : follow the chain, whose entry is 1 here (matchChainPos is 0), so that the entry need
                // not be kept across the call
                matchIndex -= 1;
                continue;
            }

            // follow current chain (without chain swap, matchChainPos stays 0 : the entry just read)
            matchIndex -= TSwap.Value ? chainTable[(ushort)(matchIndex + matchChainPos)] : distNextMatch;
        }

        Match md;
        md.Len = longest;
        md.Off = offset;
        md.Back = sBack;
        return md;
    }

    // ---------------------------------------------------------------- hash chain (levels 3-9)

    private static int CompressHashChain(ref Ctx ctx, ref byte prefixPtr, ref byte src, ref byte dst, int inputSize, int maxOutputSize,
        int maxNbAttempts, bool limit) =>
        maxNbAttempts > 128   // levels 9+ : pattern analysis
            ? CompressHashChain<On>(ref ctx, ref prefixPtr, ref src, ref dst, inputSize, maxOutputSize, maxNbAttempts, limit)
            : CompressHashChain<Off>(ref ctx, ref prefixPtr, ref src, ref dst, inputSize, maxOutputSize, maxNbAttempts, limit);

    private static int CompressHashChain<TPattern>(ref Ctx ctx, ref byte prefixPtr, ref byte src, ref byte dst, int inputSize, int maxOutputSize,
        int maxNbAttempts, bool limit)
        where TPattern : struct, IFlag
    {

        ref byte ip = ref src;
        ref byte anchor = ref ip;
        ref byte iend = ref Add(ref src, inputSize);
        ref byte mflimit = ref src;      // set after the size check : would precede a small input
        ref byte matchlimit = ref src;

        ref byte op = ref dst;
        ref byte oend = ref Add(ref dst, maxOutputSize);

        ref byte start0 = ref src;
        ref byte start2 = ref src;
        ref byte start3 = ref src;
        Match m0 = default, m1, m2, m3;
        Match nomatch = default;
        nint written;

        if (inputSize < LZ4_minLength)
        {
            goto _last_literals;
        }

        mflimit = ref Subtract(ref iend, MFLIMIT);
        matchlimit = ref Subtract(ref iend, LASTLITERALS);

        // Main Loop
        while (!IsAddressGreaterThan(ref ip, ref mflimit))
        {
            m1 = InsertAndGetWiderMatch<TPattern, Off, Off>(ref ctx, ref prefixPtr, ref ip, ref ip, ref matchlimit, MINMATCH - 1, maxNbAttempts);
            if (m1.Len < MINMATCH)
            {
                ip = ref Add(ref ip, 1);
                continue;
            }

            // saved, in case we would skip too much
            start0 = ref ip;
            m0 = m1;

        _Search2:
            // m1 (at ip) is the next match to encode, m0 (at start0 <= ip) its fallback.
            if (m1.Len <= ByteOffset(ref ip, ref mflimit))   // ip + m1.len <= mflimit
            {
                start2 = ref Add(ref ip, m1.Len - 2);
                m2 = InsertAndGetWiderMatch<TPattern, Off, Off>(ref ctx, ref prefixPtr, ref start2, ref ip, ref matchlimit, m1.Len,
                                                                maxNbAttempts);
                start2 = ref Add(ref start2, m2.Back);
            }
            else
            {
                m2 = nomatch;
            }

            if (m2.Len <= m1.Len)
            {
                // No better match => encode m1 immediately
                written = EncodeSequence(ref ip, ref anchor, ref op, m1.Len, m1.Off, limit, ref oend);
                if (written == Overflow)
                {
                    return 0;
                }

                op = ref Add(ref op, written);
                ip = ref Add(ref ip, m1.Len);
                anchor = ref ip;
                continue;
            }

            if (IsAddressLessThan(ref start0, ref ip) && (ByteOffset(ref ip, ref start2) < m0.Len))   // start2 < ip + m0.len
            {
                // m1 was skipped at least once, and m2 starts early enough : restore m0
                ip = ref start0;
                m1 = m0;
            }

            if (ByteOffset(ref ip, ref start2) < 3)
            {
                // m1 too short before m2 : removed
                ip = ref start2;
                m1 = m2;
                goto _Search2;
            }

            // m2 (at start2) is the candidate after m1.
            while (true)
            {
                // m1 will be cut where m2 starts, but keeps up to OPTIMAL_ML bytes
                if (ByteOffset(ref ip, ref start2) < OPTIMAL_ML)
                {
                    int gap = (int)ByteOffset(ref ip, ref start2);
                    int newML = Math.Min(m1.Len, OPTIMAL_ML);
                    if (newML > gap + m2.Len - MINMATCH)
                    {
                        newML = gap + m2.Len - MINMATCH;
                    }

                    if (newML > gap)
                    {
                        // shift m2
                        start2 = ref Add(ref start2, newML - gap);
                        m2.Len -= newML - gap;
                    }
                }

                if (m2.Len <= ByteOffset(ref start2, ref mflimit))   // start2 + m2.len <= mflimit
                {
                    start3 = ref Add(ref start2, m2.Len - 3);
                    m3 = InsertAndGetWiderMatch<TPattern, Off, Off>(ref ctx, ref prefixPtr, ref start3, ref start2, ref matchlimit, m2.Len,
                                                                    maxNbAttempts);
                    start3 = ref Add(ref start3, m3.Back);
                }
                else
                {
                    m3 = nomatch;
                }

                if ((m3.Len > m2.Len) && (ByteOffset(ref ip, ref start3) < m1.Len + 3))   // start3 < ip + m1.len + 3
                {
                    // not enough room for m2 between m1 and m3
                    if (ByteOffset(ref ip, ref start3) >= m1.Len)   // start3 >= ip + m1.len
                    {
                        // m3 starts after m1 : encode m1, then m3 becomes m1, and m2 becomes the fallback m0
                        if (ByteOffset(ref ip, ref start2) < m1.Len)   // start2 < ip + m1.len
                        {
                            int correction = m1.Len - (int)ByteOffset(ref ip, ref start2);
                            start2 = ref Add(ref start2, correction);
                            m2.Len -= correction;
                            if (m2.Len < MINMATCH)
                            {
                                start2 = ref start3;
                                m2 = m3;
                            }
                        }

                        written = EncodeSequence(ref ip, ref anchor, ref op, m1.Len, m1.Off, limit, ref oend);
                        if (written == Overflow)
                        {
                            return 0;
                        }

                        op = ref Add(ref op, written);
                        ip = ref Add(ref ip, m1.Len);
                        anchor = ref ip;
                        ip = ref start3;
                        m1 = m3;

                        start0 = ref start2;
                        m0 = m2;
                        goto _Search2;
                    }

                    // m3 starts within m1 : m3 replaces m2
                    start2 = ref start3;
                    m2 = m3;
                    continue;
                }

                // encode m1, cut where m2 starts
                if (ByteOffset(ref ip, ref start2) < m1.Len)
                {
                    m1.Len = (int)ByteOffset(ref ip, ref start2);
                }

                written = EncodeSequence(ref ip, ref anchor, ref op, m1.Len, m1.Off, limit, ref oend);
                if (written == Overflow)
                {
                    return 0;
                }

                op = ref Add(ref op, written);
                ip = ref Add(ref ip, m1.Len);
                anchor = ref ip;

                // m2 becomes m1
                ip = ref start2;
                m1 = m2;

                if (m3.Len <= m1.Len)
                {
                    // No better match => encode m1 (former m2)
                    written = EncodeSequence(ref ip, ref anchor, ref op, m1.Len, m1.Off, limit, ref oend);
                    if (written == Overflow)
                    {
                        return 0;
                    }

                    op = ref Add(ref op, written);
                    ip = ref Add(ref ip, m1.Len);
                    anchor = ref ip;
                    break;
                }

                // m3 becomes m2
                start2 = ref start3;
                m2 = m3;
            }
        }

    _last_literals:
        written = EncodeLastLiterals(ref anchor, ref op, ref iend, limit, ref oend);
        if (written == Overflow)
        {
            return 0;
        }

        return (int)(ByteOffset(ref dst, ref op) + written);
    }

    // ---------------------------------------------------------------- optimal parser (levels 10-12)

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int LiteralsPrice(int litlen)
    {
        int price = litlen;
        if (litlen >= (int)RUN_MASK)
        {
            price += 1 + ((litlen - (int)RUN_MASK) / 255);
        }

        return price * PRICE_SCALE;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SequencePrice(int litlen, int mlen)
    {
        int price = 1 + 2;   // token + 16-bit offset
        if (mlen >= (int)(ML_MASK + MINMATCH))
        {
            price += 1 + ((mlen - (int)(ML_MASK + MINMATCH)) / 255);
        }

        return price * PRICE_SCALE + LiteralsPrice(litlen);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int PricedLitlen(int llen)
    {
        const int reduceFrom = (int)RUN_MASK + 255;
        if (llen < reduceFrom)
        {
            return llen;
        }

        return reduceFrom + ((llen - (int)RUN_MASK) % 255);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Match FindLongestMatch(ref Ctx ctx, ref byte prefixPtr, ref byte ip, ref byte iHighLimit, int nbSearches, bool favorDecSpeed)
    {
        Match md = favorDecSpeed
            ? InsertAndGetWiderMatch<On, On, On>(ref ctx, ref prefixPtr, ref ip, ref ip, ref iHighLimit, MINMATCH - 1, nbSearches)
            : InsertAndGetWiderMatch<On, On, Off>(ref ctx, ref prefixPtr, ref ip, ref ip, ref iHighLimit, MINMATCH - 1, nbSearches);
        if (md.Len < MINMATCH)
        {
            return default;
        }

        if (favorDecSpeed)
        {
            if ((md.Len > 18) & (md.Len <= 36))
            {
                md.Len = 18;   // favor dec.speed (shortcut)
            }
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
                if ((ml == match.Len) && (lastPos < pos))
                {
                    lastPos = pos;
                }
            }
        }

        // complete following positions with literals
        for (int addLit = 1; addLit <= TRAILING_LITERALS; addLit++)
        {
            SetLiteral(opt, lastPos + addLit, addLit, opt[lastPos].Price + LiteralsPrice(addLit));
        }

        return lastPos;
    }

    private static int CompressOptimal(ref Ctx ctx, ref byte prefixPtr, ref byte source, ref byte dst, int inputSize, int dstCapacity,
        int nbSearches, int nbSearchesSeq, int targetLength, bool limit, bool favorDecSpeed)
    {
        Optimal* opt = ctx.Opt;
        ref byte ip = ref source;
        ref byte anchor = ref ip;
        ref byte iend = ref Add(ref source, inputSize);
        ref byte mflimit = ref source;      // set after the size check
        ref byte matchlimit = ref source;
        ref byte op = ref dst;
        ref byte oend = ref Add(ref dst, dstCapacity);
        int sufficientLen = Math.Min(targetLength, LZ4_OPT_NUM - 1);
        nint written;

        if (inputSize < LZ4_minLength)
        {
            goto _last_literals;
        }

        mflimit = ref Subtract(ref iend, MFLIMIT);
        matchlimit = ref Subtract(ref iend, LASTLITERALS);

        // Main Loop
        while (!IsAddressGreaterThan(ref ip, ref mflimit))
        {
            int llen = PricedLitlen((int)ByteOffset(ref anchor, ref ip));
            int cur, lastPos;
            int lastSeqPos;   // position of the last sequence to encode
            Match lastSeq;

            Match firstMatch = FindLongestMatch(ref ctx, ref prefixPtr, ref ip, ref matchlimit, nbSearches, favorDecSpeed);
            if (firstMatch.Len == 0)
            {
                ip = ref Add(ref ip, 1);
                continue;
            }

            if (firstMatch.Len > sufficientLen)
            {
                // good enough solution : immediate encoding
                lastSeqPos = 0;
                lastSeq = firstMatch;
                goto encode;
            }

            // set prices for first positions (literals)
            for (int rPos = 0; rPos < MINMATCH; rPos++)
            {
                SetLiteral(opt, rPos, llen + rPos, LiteralsPrice(llen + rPos));
            }

            lastPos = AddMatch(opt, 0, firstMatch, 0, favorDecSpeed);

            // check further positions
            for (cur = 1; cur < lastPos; cur++)
            {
                Match newMatch;
                int nbS = nbSearches;

                if (cur > ByteOffset(ref ip, ref mflimit))
                {
                    break;   // curPtr > mflimit
                }
                // not useful to search here if next position has same (or lower) cost
                if (opt[cur + 1].Price <= opt[cur].Price)
                {
                    continue;
                }
                // favorDecSpeed : a match starting here might save some sequences : worth a cheaper search, if close to lastPos
                if (favorDecSpeed && (opt[cur + 1].Price < opt[cur].Price + PRICE_SCALE))
                {
                    if (lastPos - cur > SEQ_SEARCH_DIST)
                    {
                        continue;
                    }

                    nbS = nbSearchesSeq;
                }

                newMatch = FindLongestMatch(ref ctx, ref prefixPtr, ref Add(ref ip, cur), ref matchlimit, nbS, favorDecSpeed);
                if (newMatch.Len == 0)
                {
                    continue;
                }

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
                    if (ml == 1)
                    {
                        ip = ref Add(ref ip, 1);
                        rPos++;
                        continue;
                    }   // literal
                    rPos += ml;
                    written = EncodeSequence(ref ip, ref anchor, ref op, ml, offset, limit, ref oend);
                    if (written == Overflow)
                    {
                        return 0;   // compression failed
                    }

                    op = ref Add(ref op, written);
                    ip = ref Add(ref ip, ml);
                    anchor = ref ip;
                }
            }
        }

    _last_literals:
        written = EncodeLastLiterals(ref anchor, ref op, ref iend, limit, ref oend);
        if (written == Overflow)
        {
            return 0;
        }

        return (int)(ByteOffset(ref dst, ref op) + written);
    }
}
