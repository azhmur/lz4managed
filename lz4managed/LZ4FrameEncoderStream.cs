using System.Buffers;
using System.IO.Hashing;
using LZ4Managed.Internal;

namespace LZ4Managed;

/// <summary>
/// Compresses data written to it into an LZ4 frame, written to an underlying stream.
/// The frame is completed when the stream is closed (disposed).
/// </summary>
/// <remarks>
/// <para>The frame is byte-identical to <see cref="LZ4Frame.Compress(ReadOnlySpan{byte}, LZ4FrameOptions?)"/>
/// (and native LZ4F_compressFrame()) of the whole content with the same options, whatever the sizes of the writes.
/// Blocks are compressed as soon as they are complete, with the previous 64 KB as history (linked blocks) :
/// memory use is bounded by about twice the block size. Buffers come from <see cref="System.Buffers.ArrayPool{T}.Shared"/>,
/// and the LZ4 state (pinned hash tables) from a pool of its own : they are reused by the next streams once disposed.</para>
/// <para>A full block is only compressed once more data follows (or at close), since a frame of a single block is
/// compressed differently. <see cref="Flush"/> flushes the underlying stream, but doesn't end the current block.</para>
/// <para>With <see cref="LZ4FrameOptions.ContentSize"/>, the header holds the content size, which must be declared
/// to the constructor ; closing the stream throws if the written size differs.</para>
/// </remarks>
public sealed class LZ4FrameEncoderStream : Stream
{
    private readonly Stream _output;
    private readonly bool _leaveOpen;
    private readonly LZ4FrameOptions _options;
    private readonly long _declaredSize;      // -1 : unknown
    private readonly int _blockSize;          // requested block size (frames of more than one block)

    // input window : _window[0] is at frame position _windowPos ; the block being filled starts at _blockStart
    private byte[] _window;
    private int _windowLength;
    private long _windowPos;
    private long _blockStart;
    private long _totalIn;
    private readonly XxHash32 _contentHash = new();

    // frame state, once the header is written (more than one block)
    private bool _headerWritten;
    private LZ4FrameEncoder.Prefs _prefs;
    private LZ4FrameEncoder.BlockEncoder _encoder;
    private FrameEncoderResources? _resources;   // pinned LZ4 state, pooled
    private byte[] _outBuffer;
    private bool _disposed;

    /// <summary>Creates a stream compressing into <paramref name="output"/>.</summary>
    /// <param name="output">Stream receiving the frame.</param>
    /// <param name="options">Frame options (default : <see cref="LZ4FrameOptions.Default"/>).</param>
    /// <param name="contentSize">Size of the content that will be written, or -1 if unknown.
    /// Required with <see cref="LZ4FrameOptions.ContentSize"/> ; otherwise, only verified.</param>
    /// <param name="leaveOpen">true to leave <paramref name="output"/> open once this stream is disposed.</param>
    public LZ4FrameEncoderStream(Stream output, LZ4FrameOptions? options = null, long contentSize = -1, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanWrite)
        {
            throw new ArgumentException("The output stream must be writable.", nameof(output));
        }

        options ??= LZ4FrameOptions.Default;
        if (!LZ4FrameEncoder.IsValidBlockSizeId((int)options.BlockSize))
        {
            throw new ArgumentException($"Invalid block size {options.BlockSize}.", nameof(options));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(contentSize, -1);
        if (options.ContentSize && contentSize < 0)
        {
            throw new ArgumentException("The content size must be declared when LZ4FrameOptions.ContentSize is set.", nameof(contentSize));
        }

        _output = output;
        _leaveOpen = leaveOpen;
        _options = options;
        _declaredSize = contentSize;
        _blockSize = LZ4FrameEncoder.GetBlockSize((int)options.BlockSize);
        _window = ArrayPool<byte>.Shared.Rent(_blockSize + Math.Max(_blockSize, 64 * 1024));
        _outBuffer = [];
    }

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => !_disposed;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        Write(buffer.AsSpan(offset, count));
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (!buffer.IsEmpty)
        {
            int consumed = Fill(buffer, out bool blockReady);
            buffer = buffer.Slice(consumed);
            if (blockReady)
            {
                // the first block allocates _outBuffer : size computed before the buffer is read
                int size = CompressPendingBlock(out int headerSize) + headerSize;
                _output.Write(_outBuffer, 0, size);
            }
        }
    }

    public override void WriteByte(byte value) => Write([value]);

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (!buffer.IsEmpty)
        {
            int consumed = Fill(buffer.Span, out bool blockReady);
            buffer = buffer.Slice(consumed);
            if (blockReady)
            {
                int size = CompressPendingBlock(out int headerSize) + headerSize;
                await _output.WriteAsync(_outBuffer.AsMemory(0, size), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Flushes the underlying stream. The block being filled is not ended (see remarks).</summary>
    public override void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _output.Flush();
    }

    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _output.FlushAsync(cancellationToken);
    }

    protected override void Dispose(bool disposing)
    {
        if (!_disposed && disposing)
        {
            _disposed = true;
            try
            {
                int size = FinishFrame();
                _output.Write(_outBuffer, 0, size);
                _output.Flush();
            }
            finally
            {
                ReturnBuffers();
                if (!_leaveOpen)
                {
                    _output.Dispose();
                }
            }
        }

        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            try
            {
                int size = FinishFrame();
                await _output.WriteAsync(_outBuffer.AsMemory(0, size)).ConfigureAwait(false);
                await _output.FlushAsync().ConfigureAwait(false);
            }
            finally
            {
                ReturnBuffers();
                if (!_leaveOpen)
                {
                    await _output.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        GC.SuppressFinalize(this);
    }

    // ------------------------------------------------------------------ frame construction

    private int PendingSize => (int)(_windowPos + _windowLength - _blockStart);

    /// <summary>
    /// Appends input to the block being filled. A full block is compressed only once more input follows :
    /// <paramref name="blockReady"/> is then set (and no input consumed), see <see cref="CompressPendingBlock"/>.
    /// </summary>
    private int Fill(ReadOnlySpan<byte> data, out bool blockReady)
    {
        int pending = PendingSize;
        if (pending == _blockSize)
        {
            blockReady = true;
            return 0;
        }

        blockReady = false;
        int n = Math.Min(_blockSize - pending, data.Length);
        if (_declaredSize >= 0 && _totalIn + n > _declaredSize)
        {
            throw new InvalidOperationException($"More data written than the declared content size ({_declaredSize} bytes).");
        }

        data.Slice(0, n).CopyTo(_window.AsSpan(_windowLength));
        _windowLength += n;
        _totalIn += n;
        if (_options.ContentChecksum)
        {
            _contentHash.Append(data.Slice(0, n));
        }

        return n;
    }

    /// <summary>
    /// Compresses the pending block (full, or the last one) into <see cref="_outBuffer"/>, after the frame header
    /// when it's the first block (<paramref name="headerSize"/>), then slides the window.
    /// Returns the size of the block written after the header.
    /// </summary>
    private int CompressPendingBlock(out int headerSize)
    {
        headerSize = 0;
        if (!_headerWritten)
        {
            // more than one block : the preferences are those of LZ4F_compressFrame() for any input larger than a block
            _prefs = LZ4FrameEncoder.Prefs.ForOnePass(_options, _declaredSize >= 0 ? _declaredSize : _blockSize + 1L);
            _resources = FrameEncoderResources.Rent(_prefs.CompressionLevel >= LZ4HC.CLEVEL_MIN);
            _encoder = CreateEncoder(in _prefs, _resources.FastTable, _resources.HcWorkspace);

            _outBuffer = ArrayPool<byte>.Shared.Rent(LZ4FrameEncoder.HeaderSizeMax + LZ4FrameEncoder.BlockHeaderSize
                + _blockSize + LZ4FrameEncoder.BlockChecksumSize + LZ4FrameEncoder.BlockHeaderSize + LZ4FrameEncoder.BlockChecksumSize);
            headerSize = LZ4FrameEncoder.WriteHeader(_outBuffer, in _prefs);
            _headerWritten = true;
        }

        int size = PendingSize;
        int written = _encoder.CompressBlock(ref _window[0], _windowPos, _blockStart, size, _outBuffer.AsSpan(headerSize));
        _blockStart += size;

        // slide : keep the history needed by the next block
        long keepFrom = _encoder.HistoryStart(_blockStart);
        int drop = (int)(keepFrom - _windowPos);
        if (drop > 0)
        {
            _window.AsSpan(drop, _windowLength - drop).CopyTo(_window);
            _windowLength -= drop;
            _windowPos = keepFrom;
        }

        if (_windowLength + _blockSize > _window.Length)
        {
            byte[] larger = ArrayPool<byte>.Shared.Rent(_windowLength + _blockSize);
            _window.AsSpan(0, _windowLength).CopyTo(larger);
            ArrayPool<byte>.Shared.Return(_window);
            _window = larger;
        }

        return written;
    }

    /// <summary>The block encoder of the frame, on the pinned table (pinned object heap : its address remains valid).</summary>
    private static unsafe LZ4FrameEncoder.BlockEncoder CreateEncoder(in LZ4FrameEncoder.Prefs prefs, ulong[] fastTable, LZ4HC.Workspace? workspace)
    {
        fixed (ulong* table = fastTable)
        {
            return LZ4FrameEncoder.BlockEncoder.Create(in prefs, table, workspace);
        }
    }

    /// <summary>Gives the buffers and the LZ4 state back to their pools (the frame is completed or abandoned).</summary>
    private void ReturnBuffers()
    {
        ArrayPool<byte>.Shared.Return(_window);
        _window = [];
        if (_outBuffer.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(_outBuffer);
            _outBuffer = [];
        }

        if (_resources != null)
        {
            FrameEncoderResources.Return(_resources);
            _resources = null;
        }
    }

    /// <summary>Completes the frame into <see cref="_outBuffer"/> : returns the size to write.</summary>
    private int FinishFrame()
    {
        if (_declaredSize >= 0 && _totalIn != _declaredSize)
        {
            throw new InvalidOperationException($"{_totalIn} bytes written, while the declared content size is {_declaredSize} bytes.");
        }

        if (!_headerWritten)
        {
            // a single block (or none) : the whole frame, compressed in one pass
            ReadOnlySpan<byte> content = _window.AsSpan(0, _windowLength);
            _outBuffer = ArrayPool<byte>.Shared.Rent((int)LZ4FrameEncoder.CompressFrameBound(content.Length, _options));
            return LZ4FrameEncoder.CompressFrame(content, _outBuffer, _options);
        }

        int size = PendingSize > 0 ? CompressPendingBlock(out _) : 0;
        return size + LZ4FrameEncoder.WriteFooter(_outBuffer.AsSpan(size), in _prefs, _contentHash.GetCurrentHashAsUInt32());
    }
}
