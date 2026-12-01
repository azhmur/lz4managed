using System.Runtime.InteropServices;
using NativeCompressions.Interop;
using static NativeCompressions.Interop.LZ4NativeMethods;

namespace LZ4Managed.Reference;

/// <summary>
/// Native lz4 reference : the C library shipped by the NativeCompressions.LZ4 NuGet package, through its raw bindings
/// (<see cref="LZ4NativeMethods"/>).
/// </summary>
internal static unsafe class LZ4Native
{
    private const uint LZ4F_VERSION = 100;

    [ThreadStatic]
    private static nint t_hcState;

    public static int LZ4_versionNumber() => LZ4NativeMethods.LZ4_versionNumber();

    public static int LZ4_compressBound(int inputSize) => LZ4NativeMethods.LZ4_compressBound(inputSize);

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

    /// <summary>
    /// LZ4_compress_HC_extStateHC() on a per-thread state allocated once (the benchmarks' native HC baseline) : same output
    /// as LZ4_compress_HC(), without its per-call state allocation. The state is initialized (zeroed) per call.
    /// </summary>
    public static int CompressHCReusedState(ReadOnlySpan<byte> src, Span<byte> dst, int level)
    {
        if (t_hcState == 0)
        {
            t_hcState = (nint)NativeMemory.AlignedAlloc((nuint)LZ4_sizeofStateHC(), 64);
        }

        fixed (byte* s = src)
        fixed (byte* d = dst)
        {
            return LZ4_compress_HC_extStateHC((void*)t_hcState, s, d, src.Length, dst.Length, level);
        }
    }

    /// <summary>
    /// LZ4_compress_HC() with favorDecSpeed enabled. LZ4_favorDecompressionSpeed() is not exported by the package's library :
    /// the flag is set in the state of a fresh stream, then its first LZ4_compress_HC_continue() compresses without
    /// dictionary, as LZ4_compress_HC_extStateHC_fastReset() would.
    /// </summary>
    public static int CompressHCFavorDecSpeed(ReadOnlySpan<byte> src, Span<byte> dst, int level)
    {
        LZ4_streamHC_u* stream = LZ4_createStreamHC();
        try
        {
            LZ4_resetStreamHC_fast(stream, level);
            stream->internal_donotuse.favorDecSpeed = 1;
            fixed (byte* s = src)
            fixed (byte* d = dst)
            {
                return LZ4_compress_HC_continue(stream, s, d, src.Length, dst.Length);
            }
        }
        finally
        {
            LZ4_freeStreamHC(stream);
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

    /// <summary>LZ4F_preferences_t equivalent of managed options (content size : any non-zero value is auto-corrected to the input size).</summary>
    public static LZ4F_preferences_t ToPreferences(LZ4Managed.LZ4FrameOptions options)
    {
        LZ4F_preferences_t prefs = default;
        prefs.frameInfo.blockSizeID = (LZ4F_blockSizeID_t)(int)options.BlockSize;
        prefs.frameInfo.blockMode = options.IndependentBlocks ? LZ4F_blockMode_t.LZ4F_blockIndependent : LZ4F_blockMode_t.LZ4F_blockLinked;
        prefs.frameInfo.contentChecksumFlag = options.ContentChecksum
            ? LZ4F_contentChecksum_t.LZ4F_contentChecksumEnabled
            : LZ4F_contentChecksum_t.LZ4F_noContentChecksum;
        prefs.frameInfo.blockChecksumFlag = options.BlockChecksum
            ? LZ4F_blockChecksum_t.LZ4F_blockChecksumEnabled
            : LZ4F_blockChecksum_t.LZ4F_noBlockChecksum;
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

    private static nuint Check(nuint result)
    {
        if (LZ4F_isError(result) != 0)
        {
            throw new InvalidOperationException(Marshal.PtrToStringAnsi((nint)LZ4F_getErrorName(result)));
        }

        return result;
    }

    private static string? ErrorName(nuint code) => Marshal.PtrToStringAnsi((nint)LZ4F_getErrorName(code));

    // ---------------------------------------------------------------- dictionaries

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
        LZ4F_cctx_s* cctx;
        Check(LZ4F_createCompressionContext(&cctx, LZ4F_VERSION));
        fixed (byte* k = dict)
        fixed (byte* s = src)
        fixed (byte* d = buffer)
        {
            LZ4F_CDict_s* cdict = LZ4F_createCDict(k, (nuint)dict.Length);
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
        LZ4_stream_u* stream = LZ4_createStream();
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

    /// <summary>
    /// A block compressed with a dictionary at an HC level : LZ4_loadDictHC() then LZ4_compress_HC_continue().
    /// The level is set by LZ4_resetStreamHC_fast() on the fresh stream (LZ4_setCompressionLevel() is not exported).
    /// </summary>
    public static int CompressHCUsingDict(ReadOnlySpan<byte> src, Span<byte> dst, ReadOnlySpan<byte> dict, int level)
    {
        LZ4_streamHC_u* stream = LZ4_createStreamHC();
        try
        {
            fixed (byte* k = dict)
            fixed (byte* s = src)
            fixed (byte* d = dst)
            {
                LZ4_resetStreamHC_fast(stream, level);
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
        LZ4F_dctx_s* dctx;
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
                        error = ErrorName(hint);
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
