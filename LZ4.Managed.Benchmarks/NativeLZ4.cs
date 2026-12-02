using System.Buffers;
using NativeCompressions;
using NativeCompressions.Interop;

namespace LZ4.Managed.Benchmarks;

/// <summary>
/// The native baseline : native lz4 as .NET code gets it from the NativeCompressions.LZ4 NuGet package (Cysharp).
/// Its public API where it covers the operation, its raw C API (<see cref="LZ4NativeMethods"/>) where it has no parameter
/// for it (acceleration, HC levels for blocks).
/// </summary>
internal static unsafe class NativeLZ4
{
    [ThreadStatic]
    private static nint t_hcState;

    /// <summary>NativeCompressions.LZ4.Block.Compress() (LZ4_compress_default) at acceleration 1, LZ4_compress_fast() otherwise.</summary>
    public static int CompressFast(ReadOnlySpan<byte> src, Span<byte> dst, int acceleration)
    {
        if (acceleration == 1)
        {
            return NativeCompressions.LZ4.Block.Compress(src, dst);
        }

        fixed (byte* s = src)
        fixed (byte* d = dst)
        {
            return LZ4NativeMethods.LZ4_compress_fast(s, d, src.Length, dst.Length, acceleration);
        }
    }

    /// <summary>
    /// LZ4_compress_HC_extStateHC() on a per-thread state allocated once : same output as LZ4_compress_HC(), without its
    /// per-call state allocation. The state is initialized (zeroed) per call, the work the managed side does.
    /// </summary>
    public static int CompressHC(ReadOnlySpan<byte> src, Span<byte> dst, int level)
    {
        if (t_hcState == 0)
        {
            t_hcState = (nint)System.Runtime.InteropServices.NativeMemory.AlignedAlloc((nuint)LZ4NativeMethods.LZ4_sizeofStateHC(), 64);
        }

        fixed (byte* s = src)
        fixed (byte* d = dst)
        {
            return LZ4NativeMethods.LZ4_compress_HC_extStateHC((void*)t_hcState, s, d, src.Length, dst.Length, level);
        }
    }

    /// <summary>NativeCompressions.LZ4.Block.Decompress() (LZ4_decompress_safe).</summary>
    public static int Decompress(ReadOnlySpan<byte> src, Span<byte> dst) => NativeCompressions.LZ4.Block.Decompress(src, dst, null!);

    /// <summary>The package's options equivalent to managed frame options (content size : the given length, when set).</summary>
    public static LZ4CompressionOptions ToOptions(LZ4FrameOptions options, int contentLength) => LZ4CompressionOptions.Default with
    {
        CompressionLevel = options.CompressionLevel,
        BlockSizeId = (BlockSizeId)(int)options.BlockSize,
        BlockMode = options.IndependentBlocks ? BlockMode.BlockIndependent : BlockMode.BlockLinked,
        ContentChecksumFlag = options.ContentChecksum ? ContentChecksum.ContentChecksumEnabled : ContentChecksum.NoContentChecksum,
        BlockChecksumFlag = options.BlockChecksum ? BlockChecksum.BlockChecksumEnabled : BlockChecksum.NoBlockChecksum,
        ContentSize = options.ContentSize ? (ulong)contentLength : 0,
        FavorDecompressionSpeed = options.FavorDecompressionSpeed,
    };

    /// <summary>
    /// Streaming frame compression with LZ4Encoder (LZ4F_compressBegin / Update / End), source given in chunks, on an
    /// encoder created once and reused for each frame.
    /// </summary>
    public sealed class FrameEncoder(LZ4FrameOptions options) : IDisposable
    {
        private readonly LZ4Encoder _encoder = new(ToOptions(options, 0));

        /// <summary>Capacity sufficient for a frame of <paramref name="srcSize"/> bytes compressed in chunks of <paramref name="chunkSize"/>.</summary>
        public long Bound(long srcSize, int chunkSize)
        {
            long chunks = (srcSize + chunkSize - 1) / chunkSize;
            return NativeCompressions.LZ4.MaxFrameHeaderLength + (chunks * _encoder.GetMaxCompressedLength(chunkSize, false, false)) + _encoder.GetMaxFlushBufferLength(true);
        }

        /// <summary>Compresses <paramref name="src"/>, given in chunks of <paramref name="chunkSize"/> bytes : returns the frame size.</summary>
        public long Compress(ReadOnlySpan<byte> src, int chunkSize, Span<byte> dst)
        {
            int pos = 0;
            for (int ip = 0; ip < src.Length; ip += chunkSize)
            {
                ReadOnlySpan<byte> chunk = src.Slice(ip, Math.Min(chunkSize, src.Length - ip));
                Check(_encoder.Compress(chunk, dst.Slice(pos), out int consumed, out int written, isFinalBlock: false));
                if (consumed != chunk.Length)
                {
                    throw new InvalidOperationException("LZ4Encoder did not take the whole chunk.");
                }

                pos += written;
            }

            Check(_encoder.Close(dst.Slice(pos), out int closing));
            return pos + closing;
        }

        public void Dispose() => _encoder.Dispose();
    }

    /// <summary>Frame decompression with LZ4Decoder (LZ4F_decompress), on a decoder created once and reused.</summary>
    public sealed class FrameDecoder : IDisposable
    {
        private readonly LZ4Decoder _decoder = new();

        /// <summary>
        /// Decodes the frame <paramref name="src"/>, output into <paramref name="chunk"/>, refilled at each call
        /// (as reading a stream into a buffer) : returns the decompressed size.
        /// </summary>
        public long Decompress(ReadOnlySpan<byte> src, Span<byte> chunk)
        {
            _decoder.Reset();
            long total = 0;
            while (true)
            {
                OperationStatus status = _decoder.Decompress(src, chunk, out int consumed, out int written);
                total += written;
                src = src.Slice(consumed);
                if (status == OperationStatus.Done)
                {
                    return total;
                }

                if (status != OperationStatus.DestinationTooSmall)
                {
                    throw new InvalidDataException($"LZ4Decoder : {status}");
                }
            }
        }

        public void Dispose() => _decoder.Dispose();
    }

    private static void Check(OperationStatus status)
    {
        if (status != OperationStatus.Done)
        {
            throw new InvalidOperationException($"LZ4Encoder : {status}");
        }
    }
}
