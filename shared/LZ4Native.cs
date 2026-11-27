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
}
