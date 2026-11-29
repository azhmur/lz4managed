using System.Buffers;
using System.Buffers.Binary;
using System.IO.Hashing;
using LZ4Managed.Reference;
using Xunit;
using Xunit.Abstractions;

namespace LZ4Managed.Tests;

/// <summary>
/// Validates the <see cref="IBufferWriter{T}"/> overloads : same frames and blocks as the span overloads (so as native),
/// same decoding as native, through writers that only give the requested sizes and reclaim committed memory.
/// </summary>
public class BufferWriterTests(ITestOutputHelper output)
{
    /// <summary>
    /// A strict writer : each span is a new buffer of exactly the requested size (at least 1 byte), wiped once committed,
    /// so that reading committed memory (as history) gives garbage. Records the largest request.
    /// </summary>
    private sealed class StrictWriter : IBufferWriter<byte>
    {
        private readonly List<byte> _written = [];
        private byte[]? _current;

        public int MaxRequest { get; private set; }

        public int Requests { get; private set; }

        public byte[] WrittenData => [.. _written];

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            MaxRequest = Math.Max(MaxRequest, sizeHint);
            Requests++;
            _current = new byte[Math.Max(sizeHint, 1)];
            _current.AsSpan().Fill(0xCC);
            return _current;
        }

        public Memory<byte> GetMemory(int sizeHint = 0) => throw new NotSupportedException();

        public void Advance(int count)
        {
            Assert.NotNull(_current);
            Assert.InRange(count, 0, _current.Length);
            _written.AddRange(_current.AsSpan(0, count));
            _current.AsSpan().Fill(0xEE);
            _current = null;
        }
    }

    /// <summary>
    /// A writer that hands out a span larger than requested (the contract allows it) : the decoder must be
    /// constrained by the requested size, not by the span it gets back.
    /// </summary>
    private sealed class OversizedSpanWriter(int capacity) : IBufferWriter<byte>
    {
        private readonly byte[] _buffer = new byte[capacity];
        private readonly List<byte> _written = [];
        private int _advanceCount;

        public byte[] WrittenData => [.. _written];

        public int AdvanceCount => _advanceCount;

        public Span<byte> GetSpan(int sizeHint = 0) => _buffer;

        public Memory<byte> GetMemory(int sizeHint = 0) => _buffer;

        public void Advance(int count)
        {
            _advanceCount = count;
            _written.AddRange(_buffer.AsSpan(0, count));
        }
    }

    private static readonly int[] s_sizes = [0, 1, 13, 1000, 65535, 65536, 65537, 200_000, 262145, (1 << 20) + 5, (4 << 20) + 3000];

    private static IEnumerable<byte[]> Samples(int maxSize)
    {
        foreach (int size in s_sizes.Where(s => s <= maxSize))
        {
            yield return TestData.Compressible(size, size, 0.6);
            yield return TestData.Text(size, size + 1);
            if (size <= 300_000)
            {
                yield return TestData.Random(size, size + 2);
                yield return TestData.Repetitive(size, size + 3);
            }
        }
    }

    // ------------------------------------------------------------------ frame compression

    [Theory]
    [MemberData(nameof(FrameValidationTests.Profiles), MemberType = typeof(FrameValidationTests))]
    public void CompressFrame_IsIdenticalToNative(string profile, LZ4FrameOptions options, int maxSize)
    {
        int count = 0;
        foreach (byte[] src in Samples(maxSize))
        {
            byte[] expected = LZ4Native.CompressFrameToArray(src, options);

            var writer = new StrictWriter();
            int size = LZ4Frame.Compress(src, writer, options);
            byte[] actual = writer.WrittenData;
            Assert.Equal(actual.Length, size);
            Assert.True(expected.AsSpan().SequenceEqual(actual),
                $"{profile} size={src.Length} : frame differs at {expected.AsSpan().CommonPrefixLength(actual)}");

            // block by block : never more than a block, its header and checksum at a time
            int blockSize = 64 * 1024 << (2 * ((options.BlockSize == LZ4FrameBlockSize.Default ? 4 : (int)options.BlockSize) - 4));
            Assert.True(writer.MaxRequest <= blockSize + 8, $"{profile} size={src.Length} : requested {writer.MaxRequest} bytes");

            var arrayWriter = new ArrayBufferWriter<byte>();
            LZ4Frame.Compress(src, arrayWriter, options);
            Assert.True(expected.AsSpan().SequenceEqual(arrayWriter.WrittenSpan));
            count++;
        }

        output.WriteLine($"{count} frames");
    }

    [Fact]
    public void CompressFrame_AppendsToWriter()
    {
        byte[] a = TestData.Text(100_000, 1);
        byte[] b = TestData.Compressible(70_000, 2, 0.6);
        var writer = new ArrayBufferWriter<byte>();
        writer.Write<byte>([1, 2, 3]);
        int sizeA = LZ4Frame.Compress(a, writer);
        int sizeB = LZ4Frame.Compress(b, writer, new LZ4FrameOptions { ContentChecksum = true });
        Assert.Equal(3 + sizeA + sizeB, writer.WrittenCount);
        Assert.True(writer.WrittenSpan[..3].SequenceEqual(new byte[] { 1, 2, 3 }));
        Assert.True(LZ4Frame.Decompress(writer.WrittenSpan[3..]).AsSpan().SequenceEqual([.. a, .. b]));
    }

    // ------------------------------------------------------------------ frame decompression

    private static readonly LZ4FrameOptions[] s_decodeProfiles =
    [
        LZ4FrameOptions.Default,                                                           // linked, unknown size : window
        new() { ContentChecksum = true, BlockSize = LZ4FrameBlockSize.Max4MB },            // linked, large blocks
        new() { IndependentBlocks = true, BlockChecksum = true, ContentChecksum = true },  // independent, unknown size : direct
        new() { ContentSize = true },                                                      // known size : whole frame
        new() { ContentSize = true, ContentChecksum = true, IndependentBlocks = true, BlockSize = LZ4FrameBlockSize.Max256KB },
        new() { CompressionLevel = 9, BlockSize = LZ4FrameBlockSize.Max256KB, ContentChecksum = true },
    ];

    /// <summary>Decodes into both writers : same result as native with enough room, same data.</summary>
    private static void AssertSameDecode(byte[] frames, int capacity, string what)
    {
        var expected = new byte[capacity];
        int expectedSize = LZ4Native.DecompressFrames(frames, expected, out string? nativeError);
        Assert.False(nativeError?.Contains("destination too small") == true, $"{what} : capacity too small for native");

        foreach (bool strict in new[] { true, false })
        {
            IBufferWriter<byte> writer = strict ? new StrictWriter() : new ArrayBufferWriter<byte>();
            long actualSize;
            string? managedError = null;
            try
            {
                actualSize = LZ4Frame.Decompress(frames, writer);
            }
            catch (InvalidDataException e)
            {
                actualSize = -1;
                managedError = e.Message;
            }

            Assert.True((expectedSize >= 0) == (actualSize >= 0),
                $"{what} strict={strict} : native {expectedSize} ({nativeError}), managed {actualSize} ({managedError})");
            if (actualSize >= 0)
            {
                ReadOnlySpan<byte> actual = writer is StrictWriter s ? s.WrittenData : ((ArrayBufferWriter<byte>)writer).WrittenSpan;
                Assert.Equal(expectedSize, actualSize);
                Assert.Equal(actualSize, actual.Length);
                Assert.True(expected.AsSpan(0, expectedSize).SequenceEqual(actual), $"{what} strict={strict} : decoded data differs");
            }
        }
    }

    [Fact]
    public void Decompress_NativeFrames_RoundTrip()
    {
        int count = 0;
        foreach (var options in s_decodeProfiles)
        {
            foreach (byte[] src in Samples(options.CompressionLevel > 2 ? 300_000 : int.MaxValue))
            {
                byte[] frame = LZ4Native.CompressFrameToArray(src, options);
                AssertSameDecode(frame, src.Length + 64, $"{options} size={src.Length}");
                count++;
            }
        }

        output.WriteLine($"{count} frames");
    }

    [Fact]
    public void Decompress_LinkedBlocksOfUnknownSize_SlideTheWindow()
    {
        // 64 KB linked blocks over 3 MB : the 1 MB window moves its history several times
        byte[] src = TestData.Compressible(3 << 20, 5, 0.6);
        foreach (var options in new LZ4FrameOptions[] { new() { ContentChecksum = true }, new() { BlockSize = LZ4FrameBlockSize.Max1MB } })
        {
            byte[] frame = LZ4Native.CompressFrameToArray(src, options);
            var writer = new StrictWriter();
            Assert.Equal(src.Length, LZ4Frame.Decompress(frame, writer));
            Assert.True(src.AsSpan().SequenceEqual(writer.WrittenData));
            Assert.True(writer.MaxRequest <= 1 << 20, $"requested {writer.MaxRequest} bytes");   // by blocks
        }
    }

    [Fact]
    public void Decompress_ConcatenatedAndSkippableFrames_MatchNative()
    {
        byte[] a = LZ4Native.CompressFrameToArray(TestData.Text(200_000, 1), s_decodeProfiles[0]);
        byte[] b = LZ4Native.CompressFrameToArray(TestData.Compressible(70_000, 2, 0.6), s_decodeProfiles[3]);
        byte[] c = LZ4Native.CompressFrameToArray(TestData.Text(300_000, 3), s_decodeProfiles[2]);
        byte[] empty = LZ4Native.CompressFrameToArray([], s_decodeProfiles[3]);
        byte[] skippable = [0x5A, 0x2A, 0x4D, 0x18, 5, 0, 0, 0, 1, 2, 3, 4, 5];
        byte[][] streams =
        [
            [.. a, .. b, .. c],
            [.. skippable, .. a, .. skippable, .. b, .. empty, .. c, .. a],
            [.. empty, .. empty],
            skippable,
            [],
        ];
        for (int i = 0; i < streams.Length; i++)
        {
            AssertSameDecode(streams[i], 2 << 20, $"stream #{i}");
        }
    }

    [Fact]
    public void Decompress_CorruptedFrames_MatchNative()
    {
        var rng = new Random(13);
        int cases = 0;
        foreach (var options in s_decodeProfiles)
        {
            foreach (int size in new[] { 0, 10, 1000, 70_000, 300_000 })
            {
                byte[] src = TestData.Text(size, size);
                byte[] frame = LZ4Native.CompressFrameToArray(src, options);
                for (int iter = 0; iter < 40; iter++)
                {
                    byte[] corrupted = (byte[])frame.Clone();
                    switch (iter % 4)
                    {
                        case 0:
                            corrupted[rng.Next(corrupted.Length)] ^= (byte)(1 << rng.Next(8));
                            break;
                        case 1:
                            corrupted[rng.Next(Math.Min(corrupted.Length, 19))] = (byte)rng.Next(256);
                            break;
                        case 2:
                            corrupted = frame.AsSpan(0, rng.Next(frame.Length)).ToArray();
                            break;
                        default:
                            corrupted = [.. frame, .. TestData.Random(1 + rng.Next(20), iter)];
                            break;
                    }

                    // native decodes into a buffer large enough for any frame whose blocks are valid : no false "too small"
                    AssertSameDecode(corrupted, size + (4 << 20) + 64, $"{options} size={size} iter={iter}");
                    cases++;
                }
            }
        }

        output.WriteLine($"{cases} corrupted frames");
    }

    /// <summary>A native frame of <paramref name="src"/> with a content size, whose content size is replaced.</summary>
    private static byte[] WithContentSize(byte[] src, ulong contentSize, LZ4FrameOptions options)
    {
        byte[] frame = LZ4Native.CompressFrameToArray(src, options with { ContentSize = true });
        BinaryPrimitives.WriteUInt64LittleEndian(frame.AsSpan(6), contentSize);
        int headerSize = 7 + 8 + (options.DictionaryId != 0 ? 4 : 0);
        frame[headerSize - 1] = (byte)(XxHash32.HashToUInt32(frame.AsSpan(4, headerSize - 5), 0) >> 8);
        return frame;
    }

    [Fact]
    public void Decompress_WrongContentSize_Fails()
    {
        byte[] src = TestData.Text(300_000, 4);
        foreach (bool independent in new[] { false, true })
        {
            var options = new LZ4FrameOptions { IndependentBlocks = independent };
            foreach (ulong size in new ulong[] { 1, 299_999, 300_001, 1UL << 30, 1UL << 40, ulong.MaxValue })
            {
                byte[] frame = WithContentSize(src, size, options);
                AssertSameDecode(frame, src.Length + 64, $"independent={independent} content size {size}");

                // an implausible size (more than 255 bytes per input byte) is never requested from the writer
                var writer = new StrictWriter();
                Assert.Throws<InvalidDataException>(() => LZ4Frame.Decompress(frame, writer));
                if (size > 256UL * (ulong)frame.Length)
                {
                    Assert.Equal(0, writer.Requests);
                }
            }

            Assert.Equal(src.Length, LZ4Frame.Decompress(WithContentSize(src, (ulong)src.Length, options), new StrictWriter()));
        }
    }

    [Fact]
    public void ArrayDecompress_ImplausibleSize_IsRejectedBeforeAllocation()
    {
        byte[] frame = WithContentSize([1, 2, 3], 1 << 20, LZ4FrameOptions.Default);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidDataException>(() => LZ4Frame.Decompress(frame));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 256 * 1024);
    }

    [Fact]
    public void IncrementalWriter_RequestsMemoryOnlyForOutputWithinTheLimit()
    {
        var writer = new StrictWriter();
        byte[] sized = LZ4Frame.Compress([1, 2, 3], new LZ4FrameOptions { ContentSize = true });
        using var capped = new LZ4FrameDecompressor(maxDecompressedSize: 2);
        Assert.Equal(0, capped.Decompress(sized.AsSpan(0, 6), writer));
        Assert.Equal(0, writer.Requests);
        Assert.Throws<InvalidDataException>(() => capped.Decompress(sized.AsSpan(6), writer));
        Assert.Equal(0, writer.Requests);

        byte[] content = TestData.Repetitive(1000, 8);
        byte[] frame = LZ4Frame.Compress(content, new LZ4FrameOptions { IndependentBlocks = true, BlockChecksum = true });
        using var exact = new LZ4FrameDecompressor(maxDecompressedSize: content.Length);
        Assert.Equal(0, exact.Decompress(frame.AsSpan(0, 12), writer));
        Assert.Equal(0, writer.Requests);
        Assert.Equal(content.Length, exact.Decompress(frame.AsSpan(12), writer));
        Assert.Equal(content.Length, writer.MaxRequest);
        Assert.Equal(content, writer.WrittenData);
    }

    [Fact]
    public void Decompress_Error_KeepsPreviousFrames()
    {
        byte[] a = TestData.Text(100_000, 1);
        byte[] valid = LZ4Native.CompressFrameToArray(a, new LZ4FrameOptions { ContentSize = true });
        byte[] truncated = LZ4Native.CompressFrameToArray(a, LZ4FrameOptions.Default)[..^10];
        var writer = new ArrayBufferWriter<byte>();
        Assert.Throws<InvalidDataException>(() => LZ4Frame.Decompress([.. valid, .. truncated], writer));
        Assert.True(writer.WrittenSpan[..a.Length].SequenceEqual(a));

        // a frame of known size is committed only once valid
        writer.Clear();
        Assert.Throws<InvalidDataException>(() => LZ4Frame.Decompress([.. valid, .. valid[..^10]], writer));
        Assert.True(writer.WrittenSpan.SequenceEqual(a));
    }

    // ------------------------------------------------------------------ blocks

    [Fact]
    public void Block_CompressAndDecompress_MatchSpanOverloads()
    {
        foreach (byte[] src in Samples(1 << 21))
        {
            var expected = new byte[LZ4Codec.CompressBound(src.Length)];
            foreach (int level in new[] { 0, -8, 2, 9, 12 })
            {
                if (level >= 9 && src.Length > 300_000)
                {
                    continue;
                }

                int expectedSize = level < 2
                    ? LZ4Codec.Compress(src, expected, -level + 1)
                    : LZ4Codec.CompressHC(src, expected, level);
                var writer = new StrictWriter();
                int size = level < 2 ? LZ4Codec.Compress(src, writer, -level + 1) : LZ4Codec.CompressHC(src, writer, level);
                Assert.Equal(expectedSize, size);
                Assert.True(expected.AsSpan(0, expectedSize).SequenceEqual(writer.WrittenData), $"level={level} size={src.Length}");

                var decoded = new StrictWriter();
                Assert.Equal(src.Length, LZ4Codec.Decompress(writer.WrittenData, decoded, src.Length));
                Assert.True(src.AsSpan().SequenceEqual(decoded.WrittenData));
            }
        }
    }

    [Fact]
    public void Block_DecompressErrors_AppendNothing()
    {
        byte[] src = TestData.Text(10_000, 9);
        byte[] block = LZ4Codec.Compress(src);
        var writer = new ArrayBufferWriter<byte>();
        Assert.Equal(-2, LZ4Codec.Decompress(block, writer, src.Length - 1));   // too small
        Assert.True(LZ4Codec.Decompress(block[..^3], writer, src.Length) < 0);  // truncated
        Assert.Equal(0, writer.WrittenCount);
        Assert.Throws<ArgumentOutOfRangeException>(() => LZ4Codec.Decompress(block, writer, -1));
    }

    [Fact]
    public void Block_Decompress_LargerSpanThanMaxSize_IsStillBounded()
    {
        foreach (byte[] src in new[] { TestData.Text(50_000, 21), TestData.Compressible(13, 22, 0.6) })
        {
            byte[] block = LZ4Codec.Compress(src);
            foreach (int maxSize in new[] { src.Length + 100, src.Length, src.Length / 2, 0 })
            {
                var writer = new OversizedSpanWriter(1 << 20);
                int size = LZ4Codec.Decompress(block, writer, maxSize);
                if (maxSize >= src.Length)
                {
                    // success : the actual size is returned and appended, not maxDecompressedSize
                    Assert.Equal(src.Length, size);
                    Assert.Equal(src.Length, writer.AdvanceCount);
                    Assert.True(src.AsSpan().SequenceEqual(writer.WrittenData), $"size={src.Length} max={maxSize}");
                }
                else
                {
                    // too small : refused and nothing appended, even though the writer handed out a bigger span
                    Assert.Equal(-2, size);
                    Assert.Equal(0, writer.AdvanceCount);
                    Assert.Empty(writer.WrittenData);
                }
            }
        }
    }

    [Fact]
    public void NullWriter_IsRejected()
    {
        IBufferWriter<byte> none = null!;
        Assert.Throws<ArgumentNullException>(() => LZ4Codec.Compress([1, 2, 3], none));
        Assert.Throws<ArgumentNullException>(() => LZ4Codec.CompressHC([1, 2, 3], none));
        Assert.Throws<ArgumentNullException>(() => LZ4Codec.Decompress([0x10, 0x41], none, 10));
        Assert.Throws<ArgumentNullException>(() => LZ4Frame.Compress([1, 2, 3], none));
        Assert.Throws<ArgumentNullException>(() => LZ4Frame.Decompress(LZ4Frame.Compress([1, 2, 3]), none));
    }

    [Fact]
    public void WriterGivingLessThanRequested_Throws()
    {
        var tiny = new TinyWriter();
        Assert.Throws<InvalidOperationException>(() => LZ4Frame.Compress(new byte[1000], tiny));
        Assert.Throws<InvalidOperationException>(() => LZ4Codec.Compress(new byte[1000], tiny));
    }

    private sealed class TinyWriter : IBufferWriter<byte>
    {
        private readonly byte[] _buffer = new byte[4];

        public Span<byte> GetSpan(int sizeHint = 0) => _buffer;

        public Memory<byte> GetMemory(int sizeHint = 0) => _buffer;

        public void Advance(int count)
        {
        }
    }
}
