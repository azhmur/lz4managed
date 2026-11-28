using System.Buffers;
using System.Buffers.Binary;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using static LZ4Managed.Internal.LZ4FrameEncoder;

namespace LZ4Managed.Internal;

/// <summary>Result of frame decoding (subset of LZ4F_errorCodes).</summary>
internal enum LZ4FrameStatus
{
    Ok = 0,
    DestinationTooSmall,
    FrameTruncated,             // input ends within a frame (LZ4F_decompress() would wait for more input)
    FrameTypeUnknown,
    HeaderVersionWrong,
    ReservedFlagSet,
    MaxBlockSizeInvalid,
    HeaderChecksumInvalid,
    BlockChecksumInvalid,
    DecompressionFailed,
    FrameSizeWrong,
    ContentChecksumInvalid,
}

/// <summary>
/// One-shot decoder of LZ4 frames (lz4_Frame_format.md), with the validations of LZ4F_decompress() :
/// any sequence of LZ4 frames and skippable frames, linked or independent blocks, block and content checksums, content size.
/// The output is contiguous : linked blocks are decoded with all previous output of their frame as prefix.
/// </summary>
internal static class LZ4FrameDecoder
{
    /// <summary>Parsed frame header (LZ4F_decodeHeader()).</summary>
    internal struct Header
    {
        public int HeaderSize;
        public int BlockSizeId;
        public bool Independent;
        public bool BlockChecksum;
        public bool ContentChecksum;
        public bool HasContentSize;
        public ulong ContentSize;
        public uint DictId;
    }

    /// <summary>LZ4F_decodeHeader() : <paramref name="src"/> starts with the magic number of an LZ4 frame.</summary>
    public static LZ4FrameStatus DecodeHeader(ReadOnlySpan<byte> src, out Header header)
    {
        header = default;
        if (src.Length < HeaderSizeMin)
        {
            return LZ4FrameStatus.FrameTruncated;
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(src) != MagicNumber)
        {
            return LZ4FrameStatus.FrameTypeUnknown;
        }

        // Flags
        uint flg = src[4];
        uint version = (flg >> 6) & 3;
        header.BlockChecksum = ((flg >> 4) & 1) != 0;
        header.Independent = ((flg >> 5) & 1) != 0;
        header.HasContentSize = ((flg >> 3) & 1) != 0;
        header.ContentChecksum = ((flg >> 2) & 1) != 0;
        bool dictIdFlag = (flg & 1) != 0;
        if (((flg >> 1) & 1) != 0)
        {
            return LZ4FrameStatus.ReservedFlagSet;
        }

        if (version != 1)
        {
            return LZ4FrameStatus.HeaderVersionWrong;
        }

        // Frame Header Size
        header.HeaderSize = HeaderSizeMin + (header.HasContentSize ? 8 : 0) + (dictIdFlag ? 4 : 0);
        if (src.Length < header.HeaderSize)
        {
            return LZ4FrameStatus.FrameTruncated;
        }

        uint bd = src[5];
        header.BlockSizeId = (int)((bd >> 4) & 7);
        if (((bd >> 7) & 1) != 0)
        {
            return LZ4FrameStatus.ReservedFlagSet;
        }

        if (header.BlockSizeId < 4)
        {
            return LZ4FrameStatus.MaxBlockSizeInvalid;
        }

        if ((bd & 0x0F) != 0)
        {
            return LZ4FrameStatus.ReservedFlagSet;
        }

        // check header
        byte hc = (byte)(XxHash32.HashToUInt32(src.Slice(4, header.HeaderSize - 5), 0) >> 8);
        if (hc != src[header.HeaderSize - 1])
        {
            return LZ4FrameStatus.HeaderChecksumInvalid;
        }

        if (header.HasContentSize)
        {
            header.ContentSize = BinaryPrimitives.ReadUInt64LittleEndian(src.Slice(6));
        }

        if (dictIdFlag)
        {
            header.DictId = BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(header.HeaderSize - 5));
        }

        return LZ4FrameStatus.Ok;
    }

    /// <summary>Decodes all frames of <paramref name="src"/> into <paramref name="dst"/>.</summary>
    public static LZ4FrameStatus Decode(ReadOnlySpan<byte> src, Span<byte> dst, out int written)
    {
        var output = new SpanFrameOutput(dst);
        LZ4FrameStatus status = DecodeAll(src, ref output);
        written = output.Written;
        return status;
    }

    /// <summary>
    /// Decodes all frames of <paramref name="src"/> into <paramref name="dst"/>. Never returns
    /// <see cref="LZ4FrameStatus.DestinationTooSmall"/> : the writer grows as needed.
    /// On error, the data of the frames (and of the blocks of unknown-size frames) decoded before it is committed already.
    /// </summary>
    public static LZ4FrameStatus Decode(ReadOnlySpan<byte> src, IBufferWriter<byte> dst, out long written)
    {
        var output = new BufferWriterFrameOutput(dst);
        try
        {
            LZ4FrameStatus status = DecodeAll(src, ref output);
            written = output.Written;
            // frames of known size are decoded into a span of exactly their content size : a block decoding beyond it
            // doesn't fit, which means the content size is wrong
            return status == LZ4FrameStatus.DestinationTooSmall ? LZ4FrameStatus.FrameSizeWrong : status;
        }
        finally
        {
            output.Dispose();
        }
    }

    private static LZ4FrameStatus DecodeAll<TOutput>(ReadOnlySpan<byte> src, ref TOutput output)
        where TOutput : IFrameOutput, allows ref struct
    {
        int ip = 0;
        LZ4FrameStatus status = LZ4FrameStatus.Ok;
        while (ip < src.Length && status == LZ4FrameStatus.Ok)
        {
            status = DecodeFrame(src.Slice(ip), ref output, out int consumed);
            ip += consumed;
        }

        return status;
    }

    /// <summary>Decodes one frame (or skips one skippable frame) at the start of <paramref name="src"/>, into <paramref name="output"/>.</summary>
    private static LZ4FrameStatus DecodeFrame<TOutput>(ReadOnlySpan<byte> src, ref TOutput output, out int consumed)
        where TOutput : IFrameOutput, allows ref struct
    {
        consumed = 0;
        if (src.Length < 4)
        {
            return LZ4FrameStatus.FrameTruncated;
        }

        // special case : skippable frames
        if ((BinaryPrimitives.ReadUInt32LittleEndian(src) & 0xFFFFFFF0U) == MagicSkippableStart)
        {
            if (src.Length < 8)
            {
                return LZ4FrameStatus.FrameTruncated;
            }

            uint frameSize = BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(4));
            if ((ulong)(src.Length - 8) < frameSize)
            {
                return LZ4FrameStatus.FrameTruncated;
            }

            consumed = 8 + (int)frameSize;
            return LZ4FrameStatus.Ok;
        }

        LZ4FrameStatus status = DecodeHeader(src, out Header header);
        if (status != LZ4FrameStatus.Ok)
        {
            return status;
        }

        int maxBlockSize = GetBlockSize(header.BlockSizeId);
        int crcSize = header.BlockChecksum ? BlockChecksumSize : 0;
        bool checkSize = header.ContentSize != 0;   // 0 : unknown size, as native
        ulong remaining = header.ContentSize;
        int ip = header.HeaderSize;
        output.BeginFrame(in header, maxBlockSize, src.Length);

        while (true)
        {
            if (src.Length - ip < BlockHeaderSize)
            {
                return LZ4FrameStatus.FrameTruncated;
            }

            uint blockHeader = BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(ip));
            ip += BlockHeaderSize;
            if (blockHeader == 0)
            {
                break;   // endMark
            }

            int blockSize = (int)(blockHeader & 0x7FFFFFFFU);
            if (blockSize > maxBlockSize)
            {
                return LZ4FrameStatus.MaxBlockSizeInvalid;
            }

            if (src.Length - ip < blockSize + crcSize)
            {
                return LZ4FrameStatus.FrameTruncated;
            }

            ReadOnlySpan<byte> block = src.Slice(ip, blockSize);
            if (header.BlockChecksum
                && XxHash32.HashToUInt32(block, 0) != BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(ip + blockSize)))
            {
                return LZ4FrameStatus.BlockChecksumInvalid;
            }

            int decoded;
            Span<byte> target = output.GetBlockTarget(out int prefixSize);
            if ((blockHeader & BlockUncompressedFlag) != 0)
            {
                if (checkSize && (ulong)blockSize > remaining)
                {
                    return LZ4FrameStatus.FrameSizeWrong;
                }

                if (target.Length < blockSize)
                {
                    return LZ4FrameStatus.DestinationTooSmall;
                }

                block.CopyTo(target);
                decoded = blockSize;
            }
            else
            {
                // an empty target gives a reference to its end (dst[dst.Length] : nothing is written there)
                int capacity = Math.Min(maxBlockSize, target.Length);
                decoded = LZ4Decoder.DecompressSafe(ref MemoryMarshal.GetReference(block),
                    ref MemoryMarshal.GetReference(target), blockSize, capacity, prefixSize);
                if (decoded < 0)
                {
                    // output full with input left : the block would decode beyond dst, unless dst can hold a whole block
                    return decoded == -2 && capacity < maxBlockSize
                        ? LZ4FrameStatus.DestinationTooSmall
                        : LZ4FrameStatus.DecompressionFailed;
                }

                if (checkSize && (ulong)decoded > remaining)
                {
                    return LZ4FrameStatus.FrameSizeWrong;
                }
            }

            if (checkSize)
            {
                remaining -= (ulong)decoded;
            }

            output.Commit(decoded);
            ip += blockSize + crcSize;
        }

        // suffix
        if (remaining != 0)
        {
            return LZ4FrameStatus.FrameSizeWrong;
        }

        if (header.ContentChecksum)
        {
            if (src.Length - ip < 4)
            {
                return LZ4FrameStatus.FrameTruncated;
            }

            if (BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(ip)) != output.ContentChecksum())
            {
                return LZ4FrameStatus.ContentChecksumInvalid;
            }

            ip += 4;
        }

        output.EndFrame();
        consumed = ip;
        return LZ4FrameStatus.Ok;
    }
}
