using System.Runtime.InteropServices;

namespace LZ4Managed.Reference;

/// <summary>
/// P/Invoke bindings to the reference C implementation (lz4native.dll, built from the lz4 submodule by native/build-native.cmd).
/// </summary>
internal static unsafe partial class LZ4Native
{
    private const string Lib = "lz4native";

    [ThreadStatic]
    private static nint t_hcState;

    /// <summary>LZ4_STREAMHC_EXTSIZE : state followed by the optimal parser buffer (levels >= 10 then allocate nothing).</summary>
    public static nuint StreamHCExtSize => (nuint)LZ4_sizeofStateHC() + 65584;

    [LibraryImport(Lib)]
    public static partial int LZ4_versionNumber();

    [LibraryImport(Lib)]
    public static partial int LZ4_compressBound(int inputSize);

    [LibraryImport(Lib)]
    public static partial int LZ4_compress_default(byte* src, byte* dst, int srcSize, int dstCapacity);

    [LibraryImport(Lib)]
    public static partial int LZ4_compress_fast(byte* src, byte* dst, int srcSize, int dstCapacity, int acceleration);

    [LibraryImport(Lib)]
    public static partial int LZ4_decompress_safe(byte* src, byte* dst, int compressedSize, int dstCapacity);

    [LibraryImport(Lib)]
    public static partial int LZ4_compress_HC(byte* src, byte* dst, int srcSize, int dstCapacity, int compressionLevel);

    [LibraryImport(Lib)]
    public static partial int LZ4_sizeofStateHC();

    [LibraryImport(Lib)]
    public static partial void* LZ4_initStreamHC(void* buffer, nuint size);

    [LibraryImport(Lib)]
    public static partial void LZ4_favorDecompressionSpeed(void* stream, int favor);

    [LibraryImport(Lib)]
    public static partial int LZ4_compress_HC_extStateHC_fastReset(void* state, byte* src, byte* dst, int srcSize, int dstCapacity, int compressionLevel);

    [LibraryImport(Lib)]
    public static partial int LZ4_compress_HC_extStateHC(void* state, byte* src, byte* dst, int srcSize, int dstCapacity, int compressionLevel);

    /// <summary>
    /// Same output as LZ4_compress_HC(), on a per-thread extended state allocated once, instead of the per-call
    /// allocation of LZ4_compress_HC() (LZ4HC_HEAPMODE == 1 by default) : the state is initialized (zeroed, as
    /// LZ4_compress_HC() does) with its workspace, so levels >= 10 allocate nothing either.
    /// This is the work the managed implementation does per call (zeroing its reused tables).
    /// </summary>
    public static int CompressHCReusedState(ReadOnlySpan<byte> src, Span<byte> dst, int level)
    {
        if (t_hcState == 0)
        {
            t_hcState = (nint)NativeMemory.AlignedAlloc(StreamHCExtSize, 64);
        }

        void* state = (void*)t_hcState;
        LZ4_initStreamHC(state, StreamHCExtSize);
        fixed (byte* s = src)
        fixed (byte* d = dst)
        {
            return LZ4_compress_HC_extStateHC_fastReset(state, s, d, src.Length, dst.Length, level);
        }
    }

    public static int CompressFast(ReadOnlySpan<byte> src, Span<byte> dst, int acceleration)
    {
        fixed (byte* s = src)
        fixed (byte* d = dst)
        {
            return LZ4_compress_fast(s, d, src.Length, dst.Length, acceleration);
        }
    }

    public static int CompressHC(ReadOnlySpan<byte> src, Span<byte> dst, int level)
    {
        fixed (byte* s = src)
        fixed (byte* d = dst)
        {
            return LZ4_compress_HC(s, d, src.Length, dst.Length, level);
        }
    }

    /// <summary>LZ4_compress_HC() with LZ4_favorDecompressionSpeed() enabled on a freshly initialized state.</summary>
    public static int CompressHCFavorDecSpeed(ReadOnlySpan<byte> src, Span<byte> dst, int level)
    {
        nuint size = (nuint)LZ4_sizeofStateHC();
        void* state = NativeMemory.AlignedAlloc(size, 64);
        try
        {
            LZ4_initStreamHC(state, size);
            LZ4_favorDecompressionSpeed(state, 1);
            fixed (byte* s = src)
            fixed (byte* d = dst)
            {
                return LZ4_compress_HC_extStateHC_fastReset(state, s, d, src.Length, dst.Length, level);
            }
        }
        finally
        {
            NativeMemory.AlignedFree(state);
        }
    }

    public static int Decompress(ReadOnlySpan<byte> src, Span<byte> dst)
    {
        fixed (byte* s = src)
        fixed (byte* d = dst)
        {
            return LZ4_decompress_safe(s, d, src.Length, dst.Length);
        }
    }

    // ---------------------------------------------------------------- frame format (lz4frame.h)

    /// <summary>LZ4F_frameInfo_t (enums are ints)</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct LZ4F_frameInfo_t
    {
        public int blockSizeID;
        public int blockMode;
        public int contentChecksumFlag;
        public int frameType;
        public ulong contentSize;
        public uint dictID;
        public int blockChecksumFlag;
    }

    /// <summary>LZ4F_preferences_t</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct LZ4F_preferences_t
    {
        public LZ4F_frameInfo_t frameInfo;
        public int compressionLevel;
        public uint autoFlush;
        public uint favorDecSpeed;
        public uint nbWorkers;
        public uint reserved1;
        public uint reserved0;
    }

    private const uint LZ4F_VERSION = 100;

    [LibraryImport(Lib)]
    public static partial uint LZ4F_isError(nuint code);

    [LibraryImport(Lib)]
    public static partial byte* LZ4F_getErrorName(nuint code);

    [LibraryImport(Lib)]
    public static partial nuint LZ4F_compressFrameBound(nuint srcSize, LZ4F_preferences_t* preferences);

    [LibraryImport(Lib)]
    public static partial nuint LZ4F_compressFrame(byte* dst, nuint dstCapacity, byte* src, nuint srcSize, LZ4F_preferences_t* preferences);

    [LibraryImport(Lib)]
    public static partial nuint LZ4F_createDecompressionContext(void** dctx, uint version);

    [LibraryImport(Lib)]
    public static partial nuint LZ4F_freeDecompressionContext(void* dctx);

    [LibraryImport(Lib)]
    public static partial nuint LZ4F_decompress(void* dctx, byte* dst, nuint* dstSize, byte* src, nuint* srcSize, void* options);

    /// <summary>LZ4F_preferences_t equivalent of managed options (content size : any non-zero value is auto-corrected to the input size).</summary>
    public static LZ4F_preferences_t ToPreferences(LZ4Managed.LZ4FrameOptions options)
    {
        LZ4F_preferences_t prefs = default;
        prefs.frameInfo.blockSizeID = (int)options.BlockSize;
        prefs.frameInfo.blockMode = options.IndependentBlocks ? 1 : 0;
        prefs.frameInfo.contentChecksumFlag = options.ContentChecksum ? 1 : 0;
        prefs.frameInfo.blockChecksumFlag = options.BlockChecksum ? 1 : 0;
        prefs.frameInfo.contentSize = options.ContentSize ? 1UL : 0UL;
        prefs.frameInfo.dictID = options.DictionaryId;
        prefs.compressionLevel = options.CompressionLevel;
        prefs.favorDecSpeed = options.FavorDecompressionSpeed ? 1u : 0u;
        return prefs;
    }

    public static long CompressFrameBound(int srcSize, LZ4Managed.LZ4FrameOptions options)
    {
        LZ4F_preferences_t prefs = ToPreferences(options);
        return (long)LZ4F_compressFrameBound((nuint)srcSize, &prefs);
    }

    /// <summary>LZ4F_compressFrame() : frame size, or -1 on error (dstCapacity_tooSmall...).</summary>
    public static int CompressFrame(ReadOnlySpan<byte> src, Span<byte> dst, LZ4Managed.LZ4FrameOptions options)
    {
        LZ4F_preferences_t prefs = ToPreferences(options);
        fixed (byte* s = src)
        fixed (byte* d = dst)
        {
            nuint r = LZ4F_compressFrame(d, (nuint)dst.Length, s, (nuint)src.Length, &prefs);
            return LZ4F_isError(r) != 0 ? -1 : (int)r;
        }
    }

    [LibraryImport(Lib)]
    public static partial nuint LZ4F_createCompressionContext(void** cctx, uint version);

    [LibraryImport(Lib)]
    public static partial nuint LZ4F_freeCompressionContext(void* cctx);

    [LibraryImport(Lib)]
    public static partial nuint LZ4F_compressBound(nuint srcSize, LZ4F_preferences_t* preferences);

    [LibraryImport(Lib)]
    public static partial nuint LZ4F_compressBegin(void* cctx, byte* dst, nuint dstCapacity, LZ4F_preferences_t* preferences);

    [LibraryImport(Lib)]
    public static partial nuint LZ4F_compressUpdate(void* cctx, byte* dst, nuint dstCapacity, byte* src, nuint srcSize, void* options);

    [LibraryImport(Lib)]
    public static partial nuint LZ4F_compressEnd(void* cctx, byte* dst, nuint dstCapacity, void* options);

    /// <summary>
    /// Native streaming frame compression (LZ4F_compressBegin(), LZ4F_compressUpdate() per chunk, LZ4F_compressEnd()),
    /// on a compression context created once and reused for each frame.
    /// </summary>
    public sealed class FrameEncoder : IDisposable
    {
        private readonly void* _cctx;
        private LZ4F_preferences_t _prefs;

        public FrameEncoder(LZ4Managed.LZ4FrameOptions options)
        {
            void* cctx;
            if (LZ4F_isError(LZ4F_createCompressionContext(&cctx, LZ4F_VERSION)) != 0)
            {
                throw new InvalidOperationException("LZ4F_createCompressionContext failed");
            }

            _cctx = cctx;
            _prefs = ToPreferences(options);
        }

        /// <summary>Capacity sufficient for a frame of <paramref name="srcSize"/> bytes compressed in chunks of <paramref name="chunkSize"/>.</summary>
        public long Bound(long srcSize, int chunkSize)
        {
            fixed (LZ4F_preferences_t* prefs = &_prefs)
            {
                long chunks = (srcSize + chunkSize - 1) / chunkSize;
                return HeaderSizeMax + (chunks * (long)LZ4F_compressBound((nuint)chunkSize, prefs)) + (long)LZ4F_compressBound(0, prefs);
            }
        }

        private const int HeaderSizeMax = 19;

        /// <summary>Compresses <paramref name="src"/>, given in chunks of <paramref name="chunkSize"/> bytes : returns the frame size.</summary>
        public long Compress(ReadOnlySpan<byte> src, int chunkSize, Span<byte> dst)
        {
            fixed (LZ4F_preferences_t* prefs = &_prefs)
            fixed (byte* s = src)
            fixed (byte* d = dst)
            {
                nuint pos = Check(LZ4F_compressBegin(_cctx, d, (nuint)dst.Length, prefs));
                for (int ip = 0; ip < src.Length; ip += chunkSize)
                {
                    int n = Math.Min(chunkSize, src.Length - ip);
                    pos += Check(LZ4F_compressUpdate(_cctx, d + pos, (nuint)dst.Length - pos, s + ip, (nuint)n, null));
                }

                pos += Check(LZ4F_compressEnd(_cctx, d + pos, (nuint)dst.Length - pos, null));
                return (long)pos;
            }
        }

        public void Dispose() => LZ4F_freeCompressionContext(_cctx);
    }

    /// <summary>Native streaming frame decompression (LZ4F_decompress()), on a context created once and reused.</summary>
    public sealed class FrameDecoder : IDisposable
    {
        private readonly void* _dctx;

        public FrameDecoder()
        {
            void* dctx;
            if (LZ4F_isError(LZ4F_createDecompressionContext(&dctx, LZ4F_VERSION)) != 0)
            {
                throw new InvalidOperationException("LZ4F_createDecompressionContext failed");
            }

            _dctx = dctx;
        }

        /// <summary>
        /// Decodes all frames of <paramref name="src"/>, output into <paramref name="chunk"/>, refilled at each invocation
        /// (as reading a stream into a buffer) : returns the decompressed size.
        /// </summary>
        public long Decompress(ReadOnlySpan<byte> src, Span<byte> chunk)
        {
            fixed (byte* s = src)
            fixed (byte* d = chunk)
            {
                long total = 0;
                int srcPos = 0;
                while (true)
                {
                    nuint dstSize = (nuint)chunk.Length;
                    nuint srcSize = (nuint)(src.Length - srcPos);
                    nuint hint = Check(LZ4F_decompress(_dctx, d, &dstSize, s + srcPos, &srcSize, null));
                    srcPos += (int)srcSize;
                    total += (long)dstSize;
                    // decoded data can remain within the context once all input is consumed : until the frame is completed
                    if (hint == 0 && srcPos == src.Length)
                    {
                        return total;
                    }

                    if (srcSize == 0 && dstSize == 0)
                    {
                        throw new InvalidOperationException("LZ4F_decompress : no progress (truncated input)");
                    }
                }
            }
        }

        public void Dispose() => LZ4F_freeDecompressionContext(_dctx);
    }

    private static nuint Check(nuint result)
    {
        if (LZ4F_isError(result) != 0)
        {
            throw new InvalidOperationException(Marshal.PtrToStringAnsi((nint)LZ4F_getErrorName(result)));
        }

        return result;
    }

    /// <summary>LZ4F_compressFrame() into a new array of the exact frame size.</summary>
    public static byte[] CompressFrameToArray(ReadOnlySpan<byte> src, LZ4Managed.LZ4FrameOptions options)
    {
        var buffer = new byte[CompressFrameBound(src.Length, options)];
        int size = CompressFrame(src, buffer, options);
        if (size < 0)
        {
            throw new InvalidOperationException("LZ4F_compressFrame failed");
        }

        return buffer[..size];
    }

    // ---------------------------------------------------------------- dictionaries

    [LibraryImport(Lib)]
    public static partial int LZ4_decompress_safe_usingDict(byte* src, byte* dst, int compressedSize, int dstCapacity, byte* dict, int dictSize);

    [LibraryImport(Lib)]
    public static partial nuint LZ4F_decompress_usingDict(void* dctx, byte* dst, nuint* dstSize, byte* src, nuint* srcSize,
        byte* dict, nuint dictSize, void* options);

    [LibraryImport(Lib)]
    public static partial void* LZ4F_createCDict(byte* dict, nuint dictSize);

    [LibraryImport(Lib)]
    public static partial void LZ4F_freeCDict(void* cdict);

    [LibraryImport(Lib)]
    public static partial nuint LZ4F_compressFrame_usingCDict(void* cctx, byte* dst, nuint dstCapacity, byte* src, nuint srcSize,
        void* cdict, LZ4F_preferences_t* preferences);

    [LibraryImport(Lib)]
    public static partial void* LZ4_createStream();

    [LibraryImport(Lib)]
    public static partial int LZ4_freeStream(void* stream);

    [LibraryImport(Lib)]
    public static partial int LZ4_loadDictSlow(void* stream, byte* dict, int dictSize);

    [LibraryImport(Lib)]
    public static partial int LZ4_compress_fast_continue(void* stream, byte* src, byte* dst, int srcSize, int dstCapacity, int acceleration);

    [LibraryImport(Lib)]
    public static partial void* LZ4_createStreamHC();

    [LibraryImport(Lib)]
    public static partial int LZ4_freeStreamHC(void* stream);

    [LibraryImport(Lib)]
    public static partial void LZ4_setCompressionLevel(void* stream, int compressionLevel);

    [LibraryImport(Lib)]
    public static partial int LZ4_loadDictHC(void* stream, byte* dict, int dictSize);

    [LibraryImport(Lib)]
    public static partial int LZ4_compress_HC_continue(void* stream, byte* src, byte* dst, int srcSize, int dstCapacity);

    /// <summary>LZ4_decompress_safe_usingDict(), the dictionary in its own buffer (external dictionary mode).</summary>
    public static int DecompressUsingDict(ReadOnlySpan<byte> src, Span<byte> dst, ReadOnlySpan<byte> dict)
    {
        fixed (byte* s = src)
        fixed (byte* d = dst)
        fixed (byte* k = dict)
        {
            return LZ4_decompress_safe_usingDict(s, d, src.Length, dst.Length, k, dict.Length);
        }
    }

    /// <summary>
    /// LZ4F_compressFrame_usingCDict() with a CDict of <paramref name="dict"/> (LZ4F_createCDict()) : the frame, in a new array.
    /// </summary>
    public static byte[] CompressFrameUsingDict(ReadOnlySpan<byte> src, LZ4Managed.LZ4FrameOptions options, ReadOnlySpan<byte> dict)
    {
        LZ4F_preferences_t prefs = ToPreferences(options);
        var buffer = new byte[LZ4F_compressFrameBound((nuint)src.Length, &prefs)];
        void* cctx;
        Check(LZ4F_createCompressionContext(&cctx, LZ4F_VERSION));
        fixed (byte* k = dict)
        fixed (byte* s = src)
        fixed (byte* d = buffer)
        {
            void* cdict = LZ4F_createCDict(k, (nuint)dict.Length);
            try
            {
                nuint size = Check(LZ4F_compressFrame_usingCDict(cctx, d, (nuint)buffer.Length, s, (nuint)src.Length, cdict, &prefs));
                return buffer[..(int)size];
            }
            finally
            {
                LZ4F_freeCDict(cdict);
                LZ4F_freeCompressionContext(cctx);
            }
        }
    }

    /// <summary>A block compressed with a dictionary : LZ4_loadDictSlow() then LZ4_compress_fast_continue().</summary>
    public static int CompressFastUsingDict(ReadOnlySpan<byte> src, Span<byte> dst, ReadOnlySpan<byte> dict, int acceleration)
    {
        void* stream = LZ4_createStream();
        try
        {
            fixed (byte* k = dict)
            fixed (byte* s = src)
            fixed (byte* d = dst)
            {
                LZ4_loadDictSlow(stream, k, dict.Length);
                return LZ4_compress_fast_continue(stream, s, d, src.Length, dst.Length, acceleration);
            }
        }
        finally
        {
            LZ4_freeStream(stream);
        }
    }

    /// <summary>A block compressed with a dictionary at an HC level : LZ4_loadDictHC() then LZ4_compress_HC_continue().</summary>
    public static int CompressHCUsingDict(ReadOnlySpan<byte> src, Span<byte> dst, ReadOnlySpan<byte> dict, int level)
    {
        void* stream = LZ4_createStreamHC();
        try
        {
            fixed (byte* k = dict)
            fixed (byte* s = src)
            fixed (byte* d = dst)
            {
                LZ4_setCompressionLevel(stream, level);
                LZ4_loadDictHC(stream, k, dict.Length);
                return LZ4_compress_HC_continue(stream, s, d, src.Length, dst.Length);
            }
        }
        finally
        {
            LZ4_freeStreamHC(stream);
        }
    }

    /// <summary>
    /// Decodes all frames of src with LZ4F_decompress() (a new frame starts after each completed one), each with
    /// <paramref name="dict"/> if not empty (LZ4F_decompress_usingDict()).
    /// Returns the decoded size, or -1 with the error name : error code, or input ending within a frame, or dst too small.
    /// </summary>
    public static int DecompressFrames(ReadOnlySpan<byte> src, Span<byte> dst, out string? error, ReadOnlySpan<byte> dict = default)
    {
        void* dctx;
        error = null;
        if (LZ4F_isError(LZ4F_createDecompressionContext(&dctx, LZ4F_VERSION)) != 0)
        {
            throw new InvalidOperationException("LZ4F_createDecompressionContext failed");
        }

        try
        {
            fixed (byte* s = src)
            fixed (byte* d = dst)
            fixed (byte* k = dict)
            {
                int srcPos = 0;
                int dstPos = 0;
                nuint hint = 0;
                while (srcPos < src.Length)
                {
                    nuint dstSize = (nuint)(dst.Length - dstPos);
                    nuint srcSize = (nuint)(src.Length - srcPos);
                    hint = dict.IsEmpty
                        ? LZ4F_decompress(dctx, d + dstPos, &dstSize, s + srcPos, &srcSize, null)
                        : LZ4F_decompress_usingDict(dctx, d + dstPos, &dstSize, s + srcPos, &srcSize, k, (nuint)dict.Length, null);
                    if (LZ4F_isError(hint) != 0)
                    {
                        error = Marshal.PtrToStringAnsi((nint)LZ4F_getErrorName(hint));
                        return -1;
                    }

                    srcPos += (int)srcSize;
                    dstPos += (int)dstSize;
                    if (srcSize == 0 && dstSize == 0 && hint != 0)
                    {
                        error = "no progress (destination too small)";
                        return -1;
                    }
                }

                if (hint != 0)
                {
                    error = "input ends within a frame";
                    return -1;
                }

                return dstPos;
            }
        }
        finally
        {
            LZ4F_freeDecompressionContext(dctx);
        }
    }
}
