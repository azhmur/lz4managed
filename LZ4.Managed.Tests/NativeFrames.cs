using NativeCompressions;
using NativeCompressions.Interop;
using NativeDictionary = NativeCompressions.LZ4Dictionary;

namespace LZ4.Managed.Tests;

/// <summary>
/// Native frame reference through the public API of NativeCompressions.LZ4 (<see cref="LZ4"/>), whose frames are those of
/// LZ4F_compressFrame() / LZ4F_compressFrame_usingCDict() and whose decoder is LZ4F_decompress().
/// The one exception : a dictionary ID without dictionary content, which the public API can't declare (it takes the ID
/// from a non-empty <see cref="NativeDictionary"/>), goes through LZ4F_compressFrame() of its raw bindings.
/// </summary>
internal static unsafe class NativeFrames
{
    /// <summary>The package's options equivalent to managed frame options, for a source of <paramref name="length"/> bytes.</summary>
    public static LZ4CompressionOptions ToNative(LZ4FrameOptions options, int length, NativeDictionary? dictionary = null) => LZ4CompressionOptions.Default with
    {
        CompressionLevel = options.CompressionLevel,
        BlockSizeId = (BlockSizeId)(int)options.BlockSize,
        BlockMode = options.IndependentBlocks ? BlockMode.BlockIndependent : BlockMode.BlockLinked,
        ContentChecksumFlag = options.ContentChecksum ? ContentChecksum.ContentChecksumEnabled : ContentChecksum.NoContentChecksum,
        BlockChecksumFlag = options.BlockChecksum ? BlockChecksum.BlockChecksumEnabled : BlockChecksum.NoBlockChecksum,
        ContentSize = options.ContentSize ? (ulong)length : 0,
        FavorDecompressionSpeed = options.FavorDecompressionSpeed,
        Dictionary = dictionary,
    };

    /// <summary>The frame bound (LZ4F_compressFrameBound()).</summary>
    public static long Bound(int length, LZ4FrameOptions options)
    {
        var o = ToNative(options, length);
        return NativeCompressions.LZ4.GetMaxCompressedLength(length, in o);
    }

    /// <summary>Compresses a frame into <paramref name="destination"/> : its size, or -1 if it doesn't fit.</summary>
    public static int Compress(ReadOnlySpan<byte> source, Span<byte> destination, LZ4FrameOptions options)
    {
        if (options.DictionaryId != 0)
        {
            return CompressWithIdOnly(source, destination, options);
        }

        var o = ToNative(options, source.Length);
        try
        {
            return NativeCompressions.LZ4.Compress(source, destination, in o);
        }
        catch (LZ4Exception)
        {
            return -1;   // ERROR_dstCapacity_tooSmall
        }
    }

    /// <summary>Compresses a frame into a new array of its exact size.</summary>
    public static byte[] Compress(ReadOnlySpan<byte> source, LZ4FrameOptions options)
    {
        var buffer = new byte[Bound(source.Length, options)];
        int size = Compress(source, buffer, options);
        if (size < 0)
        {
            throw new InvalidOperationException("native frame compression failed");
        }

        return buffer[..size];
    }

    /// <summary>Compresses a frame with <paramref name="dictionary"/> content, its ID that of the options.</summary>
    public static byte[] Compress(ReadOnlySpan<byte> source, LZ4FrameOptions options, ReadOnlySpan<byte> dictionary)
    {
        using var dict = NativeDictionary.Create(dictionary, options.DictionaryId);
        var o = ToNative(options, source.Length, dict);
        return NativeCompressions.LZ4.Compress(source, in o);
    }

    /// <summary>
    /// Decodes all frames of <paramref name="source"/>, with <paramref name="dictionary"/> if not empty.
    /// Returns the decoded size, or -1 with the native error message.
    /// </summary>
    public static int Decompress(ReadOnlySpan<byte> source, Span<byte> destination, out string? error, ReadOnlySpan<byte> dictionary = default)
    {
        error = null;
        using var dict = dictionary.IsEmpty ? null : NativeDictionary.Create(dictionary, 0);
        var o = LZ4DecompressionOptions.Default with { Dictionary = dict };
        try
        {
            return NativeCompressions.LZ4.Decompress(source, destination, in o);
        }
        catch (LZ4Exception e)
        {
            error = e.Message;
            return -1;
        }
    }

    /// <summary>LZ4F_compressFrame() with a dictionary ID and no dictionary : size, or -1 if it doesn't fit.</summary>
    private static int CompressWithIdOnly(ReadOnlySpan<byte> source, Span<byte> destination, LZ4FrameOptions options)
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
        prefs.frameInfo.contentSize = options.ContentSize ? (ulong)source.Length : 0;
        prefs.frameInfo.dictID = options.DictionaryId;
        prefs.compressionLevel = options.CompressionLevel;
        prefs.favorDecSpeed = options.FavorDecompressionSpeed ? 1u : 0u;
        fixed (byte* s = source)
        fixed (byte* d = destination)
        {
            nuint r = LZ4NativeMethods.LZ4F_compressFrame(d, (nuint)destination.Length, s, (nuint)source.Length, &prefs);
            return LZ4NativeMethods.LZ4F_isError(r) != 0 ? -1 : (int)r;
        }
    }
}
