using System.Buffers;
using LZ4Managed.Internal;

namespace LZ4Managed;

/// <summary>
/// LZ4 frame format (lz4_Frame_format.md), the format of .lz4 files, ported from the reference C implementation (lz4frame.c).
/// Compressed frames are byte-identical to those of the native library (LZ4F_compressFrame()) for the same input and options.
/// </summary>
public static class LZ4Frame
{
    /// <summary>
    /// Maximum size of a frame compressed from <paramref name="sourceSize"/> bytes with <paramref name="options"/>
    /// (LZ4F_compressFrameBound()) : <see cref="Compress(ReadOnlySpan{byte}, Span{byte}, LZ4FrameOptions?)"/> succeeds
    /// with a destination of at least this size.
    /// </summary>
    public static int MaxCompressedSize(int sourceSize, LZ4FrameOptions? options = null)
    {
        options = Validate(options);
        ArgumentOutOfRangeException.ThrowIfNegative(sourceSize);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sourceSize, LZ4Codec.MaxInputSize);
        return checked((int)LZ4FrameEncoder.CompressFrameBound(sourceSize, options));
    }

    /// <summary>Compresses <paramref name="source"/> into a single LZ4 frame (LZ4F_compressFrame()).</summary>
    /// <returns>Size of the frame written into destination, or 0 if it doesn't fit.</returns>
    /// <exception cref="ArgumentException">Invalid options, or source larger than <see cref="LZ4Codec.MaxInputSize"/>.</exception>
    public static int Compress(ReadOnlySpan<byte> source, Span<byte> destination, LZ4FrameOptions? options = null)
    {
        options = Validate(options);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(source.Length, LZ4Codec.MaxInputSize, nameof(source));
        return LZ4FrameEncoder.CompressFrame(source, destination, options);
    }

    /// <summary>
    /// Compresses <paramref name="source"/> into a single LZ4 frame appended to <paramref name="destination"/>,
    /// the same frame as <see cref="Compress(ReadOnlySpan{byte}, Span{byte}, LZ4FrameOptions?)"/>.
    /// The frame is written block by block : the writer is asked for at most a block size (plus 8 bytes) at a time.
    /// </summary>
    /// <returns>Size of the frame written.</returns>
    /// <exception cref="ArgumentException">Invalid options, or source larger than <see cref="LZ4Codec.MaxInputSize"/>.</exception>
    public static int Compress(ReadOnlySpan<byte> source, IBufferWriter<byte> destination, LZ4FrameOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        options = Validate(options);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(source.Length, LZ4Codec.MaxInputSize, nameof(source));
        return LZ4FrameEncoder.CompressFrame(source, destination, options);
    }

    /// <summary>Compresses <paramref name="source"/> into a new array holding a single LZ4 frame.</summary>
    public static byte[] Compress(ReadOnlySpan<byte> source, LZ4FrameOptions? options = null)
    {
        byte[] buffer = GC.AllocateUninitializedArray<byte>(MaxCompressedSize(source.Length, options));
        int size = Compress(source, buffer, options);
        return buffer.AsSpan(0, size).ToArray();
    }

    /// <summary>
    /// Decompresses all frames of <paramref name="source"/> (LZ4 frames and skippable frames, concatenated).
    /// </summary>
    /// <param name="bytesWritten">Number of bytes decompressed into destination.</param>
    /// <returns>false if destination is too small.</returns>
    /// <exception cref="InvalidDataException">The input is not valid LZ4 frames (truncated, corrupted, checksum mismatch...).</exception>
    public static bool TryDecompress(ReadOnlySpan<byte> source, Span<byte> destination, out int bytesWritten)
    {
        LZ4FrameStatus status = LZ4FrameDecoder.Decode(source, destination, out bytesWritten);
        if (status == LZ4FrameStatus.DestinationTooSmall)
        {
            return false;
        }

        ThrowIfError(status);
        return true;
    }

    /// <summary>Decompresses all frames of <paramref name="source"/> into <paramref name="destination"/>.</summary>
    /// <returns>Number of bytes decompressed into destination.</returns>
    /// <exception cref="ArgumentException">destination is too small.</exception>
    /// <exception cref="InvalidDataException">The input is not valid LZ4 frames.</exception>
    public static int Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        if (!TryDecompress(source, destination, out int bytesWritten))
        {
            throw new ArgumentException("Destination is too small for the decompressed content.", nameof(destination));
        }

        return bytesWritten;
    }

    /// <summary>
    /// Decompresses all frames of <paramref name="source"/>, appending the content to <paramref name="destination"/>.
    /// A frame with a content size in its header is decoded in place into one span of that size, committed once the frame
    /// is checked. Other frames are committed block by block : the writer is asked for at most a block size at a time,
    /// and linked blocks go through a pooled buffer holding their 64 KB history.
    /// </summary>
    /// <returns>Number of bytes appended to destination.</returns>
    /// <exception cref="InvalidDataException">The input is not valid LZ4 frames. The content decoded before the error
    /// (previous frames, previous blocks of a frame without content size) has been appended to destination already.</exception>
    public static long Decompress(ReadOnlySpan<byte> source, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ThrowIfError(LZ4FrameDecoder.Decode(source, destination, out long written));
        return written;
    }

    /// <summary>
    /// Decompresses all frames of <paramref name="source"/> into a new array.
    /// The content size stored in the first frame header, if any, sizes the output ; otherwise it grows as needed.
    /// </summary>
    /// <exception cref="InvalidDataException">The input is not valid LZ4 frames.</exception>
    public static byte[] Decompress(ReadOnlySpan<byte> source)
    {
        long capacity = Math.Max(64 * 1024, 4L * source.Length);
        if (source.Length >= 4 && LZ4FrameDecoder.DecodeHeader(source, out LZ4FrameDecoder.Header header) == LZ4FrameStatus.Ok
            && header.HasContentSize && header.ContentSize != 0)
        {
            capacity = (long)Math.Min(header.ContentSize, (ulong)Array.MaxLength);
        }

        while (true)
        {
            byte[] buffer = GC.AllocateUninitializedArray<byte>((int)Math.Min(capacity, Array.MaxLength));
            LZ4FrameStatus status = LZ4FrameDecoder.Decode(source, buffer, out int written);
            if (status == LZ4FrameStatus.Ok)
            {
                return written == buffer.Length ? buffer : buffer.AsSpan(0, written).ToArray();
            }

            if (status != LZ4FrameStatus.DestinationTooSmall || buffer.Length == Array.MaxLength)
            {
                ThrowIfError(status == LZ4FrameStatus.DestinationTooSmall ? LZ4FrameStatus.FrameSizeWrong : status);
            }

            capacity = 2 * (long)buffer.Length;
        }
    }

    /// <summary>Reads the header of the LZ4 frame at the start of <paramref name="source"/> (LZ4F_getFrameInfo()).</summary>
    /// <exception cref="InvalidDataException">source doesn't start with a valid LZ4 frame header.</exception>
    public static LZ4FrameInfo GetFrameInfo(ReadOnlySpan<byte> source)
    {
        ThrowIfError(LZ4FrameDecoder.DecodeHeader(source, out LZ4FrameDecoder.Header header));
        return new LZ4FrameInfo(
            header.HeaderSize,
            (LZ4FrameBlockSize)header.BlockSizeId,
            header.Independent,
            header.ContentChecksum,
            header.BlockChecksum,
            header.HasContentSize ? header.ContentSize : null,
            header.DictId);
    }

    private static LZ4FrameOptions Validate(LZ4FrameOptions? options)
    {
        options ??= LZ4FrameOptions.Default;
        if (!LZ4FrameEncoder.IsValidBlockSizeId((int)options.BlockSize))
        {
            throw new ArgumentException($"Invalid block size {options.BlockSize}.", nameof(options));
        }

        return options;
    }

    private static void ThrowIfError(LZ4FrameStatus status)
    {
        string? message = status switch
        {
            LZ4FrameStatus.Ok => null,
            LZ4FrameStatus.FrameTruncated => "The LZ4 frame is truncated.",
            LZ4FrameStatus.FrameTypeUnknown => "Unknown frame type : not an LZ4 frame.",
            LZ4FrameStatus.HeaderVersionWrong => "Unsupported LZ4 frame version.",
            LZ4FrameStatus.ReservedFlagSet => "Reserved flag set in the LZ4 frame header.",
            LZ4FrameStatus.MaxBlockSizeInvalid => "Invalid block size in the LZ4 frame.",
            LZ4FrameStatus.HeaderChecksumInvalid => "LZ4 frame header checksum mismatch.",
            LZ4FrameStatus.BlockChecksumInvalid => "LZ4 frame block checksum mismatch.",
            LZ4FrameStatus.DecompressionFailed => "Corrupted LZ4 block.",
            LZ4FrameStatus.FrameSizeWrong => "The decompressed size doesn't match the LZ4 frame content size.",
            LZ4FrameStatus.ContentChecksumInvalid => "LZ4 frame content checksum mismatch.",
            _ => "Invalid LZ4 frame.",
        };
        if (message != null)
        {
            throw new InvalidDataException(message);
        }
    }
}
