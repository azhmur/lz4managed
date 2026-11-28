using System.Buffers;
using MessagePack;
using SerializerFoundation;

namespace LZ4Managed.MessagePack;

/// <summary>
/// The LZ4 frame format as a MessagePack-CSharp v4 <see cref="MessagePackMessageProcessor"/>, on the managed LZ4
/// implementation : every message is one standard LZ4 frame (with its content size), as written and read by the
/// <c>Lz4FrameProcessor</c> of the MessagePack.LZ4 package (native lz4). Each reads the other's messages.
/// </summary>
/// <remarks>
/// As <c>Lz4FrameProcessor</c> : no size threshold and no passthrough (input that isn't a frame is refused), and the
/// processor defines the message boundaries (frames), for the async entries reading several messages.
/// </remarks>
public sealed class LZ4ManagedFrameProcessor : MessagePackMessageProcessor
{
    /// <summary>Default cap on the decompressed size of one message : 64 MB, as the MessagePack.LZ4 processors.</summary>
    public const long DefaultMaxDecompressedSize = 64 * 1024 * 1024;

    [ThreadStatic]
    private static LZ4FrameCompressor? t_compressor;

    private readonly LZ4FrameOptions _options;

    /// <param name="maxDecompressedSize">Cap on the decompressed size of one message (decompression bomb guard) :
    /// a frame declaring more is refused from its header, other frames stop decoding there.</param>
    /// <param name="options">Frame options : compression level, block size, checksums... The content size is always written.
    /// With a <see cref="LZ4FrameOptions.Dictionary"/>, frames are written and read with it ; frames declaring a dictionary
    /// ID other than <see cref="LZ4FrameOptions.DictionaryId"/> are refused (as the MessagePack.LZ4 processor does).</param>
    public LZ4ManagedFrameProcessor(long maxDecompressedSize = DefaultMaxDecompressedSize, LZ4FrameOptions? options = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDecompressedSize);
        MaxDecompressedSize = maxDecompressedSize;
        _options = (options ?? LZ4FrameOptions.Default) with { ContentSize = true };
        LZ4Frame.MaxCompressedSize(0, _options);   // validates the options
    }

    /// <summary>Cap on the decompressed size of one message.</summary>
    public long MaxDecompressedSize { get; }

    /// <summary>Options of the frames written.</summary>
    public LZ4FrameOptions Options => _options;

    /// <inheritdoc/>
    public override bool DefinesMessageBoundaries => true;

    // ------------------------------------------------------------------ encoding

    /// <inheritdoc/>
    public override bool TryEncode(ref BufferSegments message, IBufferWriter<byte> output)
    {
        if (message.SegmentCount == 1 && message.Length <= LZ4Codec.MaxInputSize && message.TryGetNext(out ReadOnlySpan<byte> single))
        {
            LZ4Frame.Compress(single, output, _options);   // one pass, written block by block
            return true;
        }

        LZ4FrameCompressor compressor = RentCompressor(message.Length);
        while (message.TryGetNext(out ReadOnlySpan<byte> segment))
        {
            compressor.Compress(segment, output, isFinalBlock: false);
        }

        compressor.Compress([], output, isFinalBlock: true);
        return true;
    }

    /// <inheritdoc/>
    public override bool TryEncode<TWriteBuffer>(ref BufferSegments message, ref TWriteBuffer output)
    {
        LZ4FrameCompressor compressor = RentCompressor(message.Length);
        while (message.TryGetNext(out ReadOnlySpan<byte> segment))
        {
            Compress(compressor, segment, ref output, isFinalBlock: false);
        }

        Compress(compressor, [], ref output, isFinalBlock: true);
        return true;
    }

    /// <summary>Compresses into the target buffer of the serializer, a block bound at a time.</summary>
    private static void Compress<TWriteBuffer>(LZ4FrameCompressor compressor, ReadOnlySpan<byte> source, ref TWriteBuffer output, bool isFinalBlock)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        while (true)
        {
            OperationStatus status = compressor.Compress(source, output.GetSpan(compressor.OutputBound),
                out int consumed, out int written, isFinalBlock);
            output.Advance(written);
            source = source.Slice(consumed);
            if (status != OperationStatus.DestinationTooSmall)
            {
                return;
            }
        }
    }

    /// <summary>The compressor of this thread, reset for a frame of <paramref name="contentSize"/> bytes.</summary>
    private LZ4FrameCompressor RentCompressor(long contentSize)
    {
        LZ4FrameCompressor compressor = t_compressor ??= new LZ4FrameCompressor(_options, contentSize);
        compressor.Reset(_options, contentSize);   // an abandoned frame (exception) is dropped here
        return compressor;
    }

    // ------------------------------------------------------------------ decoding

    /// <inheritdoc/>
    public override bool TryDecode(ReadOnlySpan<byte> source, out DecodedMessage message)
    {
        var buffer = new PooledBuffer(InitialCapacity(source));
        try
        {
            LZ4Frame.Decompress(source, buffer, MaxDecompressedSize, _options.Dictionary);
        }
        catch (InvalidDataException e)
        {
            buffer.Dispose();
            throw new MessagePackSerializationException($"Invalid LZ4 frame : {e.Message}", e);
        }

        message = new DecodedMessage(buffer.WrittenSequence, buffer);
        return true;
    }

    /// <inheritdoc/>
    public override bool TryDecode(in ReadOnlySequence<byte> source, out DecodedMessage message)
    {
        if (source.IsSingleSegment)
        {
            return TryDecode(source.FirstSpan, out message);
        }

        Span<byte> header = stackalloc byte[19];
        int headerLength = (int)Math.Min(source.Length, header.Length);
        source.Slice(0, headerLength).CopyTo(header);
        var buffer = new PooledBuffer(InitialCapacity(header.Slice(0, headerLength)));
        try
        {
            LZ4Frame.Decompress(in source, buffer, MaxDecompressedSize, _options.Dictionary);
        }
        catch (InvalidDataException e)
        {
            buffer.Dispose();
            throw new MessagePackSerializationException($"Invalid LZ4 frame : {e.Message}", e);
        }

        message = new DecodedMessage(buffer.WrittenSequence, buffer);
        return true;
    }

    /// <summary>
    /// The content size from the frame header (bounded by the cap) : the buffer is then rented once.
    /// A frame declaring another dictionary than this processor's is refused : it would decode into garbage, or fail late.
    /// </summary>
    private int InitialCapacity(ReadOnlySpan<byte> frame)
    {
        if (!LZ4Frame.TryGetFrameInfo(frame, out LZ4FrameInfo? info))
        {
            return 4096;   // the decoder reports what's wrong
        }

        if (info.DictionaryId != 0 && info.DictionaryId != _options.DictionaryId)
        {
            throw new MessagePackSerializationException(_options.Dictionary is null
                ? $"The LZ4 frame was compressed with dictionary {info.DictionaryId}, and this reader has no dictionary."
                : $"The LZ4 frame was compressed with dictionary {info.DictionaryId}, and this reader holds dictionary {_options.DictionaryId}.");
        }

        if (info.ContentSize is ulong size and > 0)
        {
            // too large : the decoder refuses the frame from its header, nothing to rent for it
            return size <= (ulong)Math.Min(MaxDecompressedSize, Array.MaxLength) ? (int)size : 0;
        }

        return 4096;
    }

    // ------------------------------------------------------------------ message boundaries

    /// <inheritdoc/>
    public override bool TryFindMessageEnd(in ReadOnlySequence<byte> buffer, out long length)
    {
        long position = 0;
        return TryFindMessageEnd(in buffer, ref position, out length);
    }

    /// <inheritdoc/>
    public override bool TryFindMessageEnd(in ReadOnlySequence<byte> buffer, ref long position, out long length)
    {
        try
        {
            return LZ4Frame.TryFindFrameEnd(in buffer, ref position, out length);
        }
        catch (InvalidDataException e)
        {
            throw new MessagePackSerializationException($"Invalid LZ4 frame : {e.Message}", e);
        }
    }

    /// <summary>
    /// Decoded message : a buffer rented from <see cref="ArrayPool{T}.Shared"/>, growing by doubling, returned once on dispose.
    /// </summary>
    private sealed class PooledBuffer(int initialCapacity) : IBufferWriter<byte>, IDisposable
    {
        private byte[]? _array = initialCapacity > 0 ? ArrayPool<byte>.Shared.Rent(initialCapacity) : [];
        private int _count;

        public ReadOnlySequence<byte> WrittenSequence => new(_array!, 0, _count);

        public void Advance(int count) => _count += count;

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            Ensure(sizeHint);
            return _array.AsMemory(_count);
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            Ensure(sizeHint);
            return _array.AsSpan(_count);
        }

        private void Ensure(int sizeHint)
        {
            byte[] array = _array ?? throw new ObjectDisposedException(nameof(PooledBuffer));
            int needed = _count + Math.Max(sizeHint, 1);
            if (needed <= array.Length)
            {
                return;
            }

            byte[] larger = ArrayPool<byte>.Shared.Rent((int)Math.Min(Math.Max(needed, 2L * array.Length), Array.MaxLength));
            array.AsSpan(0, _count).CopyTo(larger);
            if (array.Length > 0)
            {
                ArrayPool<byte>.Shared.Return(array);
            }

            _array = larger;
        }

        public void Dispose()
        {
            byte[]? array = Interlocked.Exchange(ref _array, null);
            if (array is { Length: > 0 })
            {
                ArrayPool<byte>.Shared.Return(array);
            }
        }
    }
}

/// <summary>Options with the managed LZ4 frame processor.</summary>
public static class LZ4ManagedMessagePackOptionsExtensions
{
    /// <summary>
    /// Options writing every message as one standard LZ4 frame, with the managed implementation (compatible with
    /// <c>WithLz4Frame()</c> of the MessagePack.LZ4 package).
    /// </summary>
    public static MessagePackSerializerOptions WithLZ4ManagedFrame(this MessagePackSerializerOptions options,
        long maxDecompressedSize = LZ4ManagedFrameProcessor.DefaultMaxDecompressedSize, LZ4FrameOptions? frameOptions = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options with { MessageProcessor = new LZ4ManagedFrameProcessor(maxDecompressedSize, frameOptions) };
    }

    /// <summary>
    /// Options writing LZ4 frames compressed with a <paramref name="dictionary"/> (bytes typical of the messages), which
    /// the reader must hold too ; frames carry <paramref name="dictionaryId"/>, so a mismatch is refused. Compatible
    /// with <c>WithLz4Frame(dictionary, dictionaryId)</c> of the MessagePack.LZ4 package.
    /// </summary>
    public static MessagePackSerializerOptions WithLZ4ManagedFrame(this MessagePackSerializerOptions options, LZ4Dictionary dictionary,
        uint dictionaryId, long maxDecompressedSize = LZ4ManagedFrameProcessor.DefaultMaxDecompressedSize)
    {
        ArgumentNullException.ThrowIfNull(dictionary);
        return options.WithLZ4ManagedFrame(maxDecompressedSize, new LZ4FrameOptions { Dictionary = dictionary, DictionaryId = dictionaryId });
    }
}
