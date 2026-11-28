using System.Buffers;
using System.Buffers.Binary;
using LZ4Managed.Reference;
using Xunit;
using Xunit.Abstractions;

namespace LZ4Managed.Tests;

/// <summary>
/// Validates the building blocks for framing protocols : <see cref="LZ4FrameCompressor"/> (frames identical to native
/// however the content is split, into any destination), sequences, the decompression cap, the frame end finder.
/// </summary>
public class CompressorTests(ITestOutputHelper output)
{
    private static readonly int[] s_sizes = [0, 1, 13, 1000, 65535, 65536, 65537, 200_000, 262145, (1 << 20) + 5, (4 << 20) + 3000];

    private static IEnumerable<byte[]> Samples(int maxSize)
    {
        foreach (int size in s_sizes.Where(s => s <= maxSize))
        {
            yield return TestData.Compressible(size, size, 0.6);
            if (size <= 300_000)
            {
                yield return TestData.Random(size, size + 2);
                yield return TestData.Text(size, size + 1);
            }
        }
    }

    /// <summary>
    /// Compresses <paramref name="src"/> in pieces of random sizes, into destinations of random sizes (some too small),
    /// as a caller of the span API would.
    /// </summary>
    private static byte[] CompressInPieces(LZ4FrameCompressor compressor, byte[] src, Random rng, int maxPiece)
    {
        var frame = new List<byte>();
        int pos = 0;
        bool done = false;
        while (!done)
        {
            int piece = Math.Min(src.Length - pos, rng.Next(maxPiece + 1));
            bool final = pos + piece == src.Length && rng.Next(4) != 0;   // sometimes ends with an empty final call
            var destination = new byte[rng.Next(3) == 0 ? rng.Next(64) : compressor.OutputBound];
            OperationStatus status = compressor.Compress(src.AsSpan(pos, piece), destination, out int consumed, out int written, final);
            Assert.InRange(consumed, 0, piece);
            frame.AddRange(destination.AsSpan(0, written));
            pos += consumed;
            switch (status)
            {
                case OperationStatus.Done:
                    Assert.True(final && pos == src.Length);
                    done = true;
                    break;
                case OperationStatus.NeedMoreData:
                    Assert.Equal(piece, consumed);
                    Assert.False(final);
                    break;
                default:
                    Assert.Equal(OperationStatus.DestinationTooSmall, status);
                    break;
            }
        }

        return [.. frame];
    }

    [Theory]
    [MemberData(nameof(FrameValidationTests.Profiles), MemberType = typeof(FrameValidationTests))]
    public void Compressor_AnySplit_IsIdenticalToNative(string profile, LZ4FrameOptions options, int maxSize)
    {
        var rng = new Random(profile.Length);
        using var compressor = new LZ4FrameCompressor();
        int count = 0;
        foreach (byte[] src in Samples(maxSize))
        {
            byte[] expected = LZ4Native.CompressFrameToArray(src, options);
            foreach (int maxPiece in new[] { 100_000, 7000 })
            {
                compressor.Reset(options, options.ContentSize || rng.Next(2) == 0 ? src.Length : -1);   // reused
                byte[] actual = CompressInPieces(compressor, src, rng, maxPiece);
                Assert.True(expected.AsSpan().SequenceEqual(actual),
                    $"{profile} size={src.Length} pieces<={maxPiece} : frame differs at {expected.AsSpan().CommonPrefixLength(actual)}");
                count++;
            }

            // into a buffer writer : one piece per call
            compressor.Reset(options, options.ContentSize ? src.Length : -1);
            var writer = new ArrayBufferWriter<byte>();
            for (int pos = 0; pos < src.Length; pos += 50_000)
            {
                compressor.Compress(src.AsSpan(pos, Math.Min(50_000, src.Length - pos)), writer, isFinalBlock: false);
            }

            compressor.Compress([], writer, isFinalBlock: true);
            Assert.True(expected.AsSpan().SequenceEqual(writer.WrittenSpan), $"{profile} size={src.Length} : writer frame differs");
        }

        output.WriteLine($"{count} frames");
    }

    [Fact]
    public void Compressor_Misuse_Throws()
    {
        using var compressor = new LZ4FrameCompressor(new LZ4FrameOptions { ContentSize = true }, 10);
        var destination = new byte[compressor.OutputBound];
        Assert.Throws<InvalidOperationException>(() => compressor.Compress(new byte[11], destination, out _, out _, false));

        compressor.Reset(null, 10);
        Assert.Throws<InvalidOperationException>(() => compressor.Compress(new byte[9], destination, out _, out _, true));

        compressor.Reset();
        Assert.Equal(OperationStatus.Done, compressor.Compress([1, 2, 3], destination, out _, out int written, true));
        Assert.Throws<InvalidOperationException>(() => compressor.Compress([], destination, out _, out _, true));   // complete
        Assert.Equal([1, 2, 3], LZ4Frame.Decompress(destination.AsSpan(0, written)));

        Assert.Throws<ArgumentException>(() => compressor.Reset(new LZ4FrameOptions { ContentSize = true }));
        Assert.Throws<ArgumentException>(() => compressor.Reset(new LZ4FrameOptions { BlockSize = (LZ4FrameBlockSize)3 }));
        compressor.Dispose();
        Assert.Throws<ObjectDisposedException>(() => compressor.Compress([], destination, out _, out _, true));
    }

    // ------------------------------------------------------------------ sequences

    /// <summary>A sequence of the data cut into segments of the given sizes (cycled).</summary>
    private static ReadOnlySequence<byte> Segmented(byte[] data, params int[] sizes)
    {
        if (data.Length == 0)
        {
            return ReadOnlySequence<byte>.Empty;
        }

        Segment? first = null, last = null;
        int pos = 0;
        for (int i = 0; pos < data.Length; i++)
        {
            int n = Math.Min(sizes[i % sizes.Length], data.Length - pos);
            var segment = new Segment(data.AsMemory(pos, n), last);
            first ??= segment;
            last = segment;
            pos += n;
        }

        return new ReadOnlySequence<byte>(first!, 0, last!, last!.Memory.Length);
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory, Segment? previous)
        {
            Memory = memory;
            if (previous != null)
            {
                RunningIndex = previous.RunningIndex + previous.Memory.Length;
                previous.Next = this;
            }
        }
    }

    [Fact]
    public void Sequences_CompressAndDecompress()
    {
        foreach (var options in new LZ4FrameOptions[] { new() { ContentSize = true, ContentChecksum = true }, new() { CompressionLevel = 9, BlockSize = LZ4FrameBlockSize.Max256KB } })
        {
            foreach (byte[] src in Samples(1 << 21))
            {
                byte[] expected = LZ4Native.CompressFrameToArray(src, options);
                foreach (int[] sizes in new[] { new[] { int.MaxValue }, new[] { 1000, 1, 70_000 } })
                {
                    var writer = new ArrayBufferWriter<byte>();
                    long size = LZ4Frame.Compress(Segmented(src, sizes), writer, options);
                    Assert.Equal(expected.Length, size);
                    Assert.True(expected.AsSpan().SequenceEqual(writer.WrittenSpan), $"size={src.Length} : sequence frame differs");

                    var decoded = new ArrayBufferWriter<byte>();
                    Assert.Equal(src.Length, LZ4Frame.Decompress(Segmented(expected, sizes), decoded));
                    Assert.True(src.AsSpan().SequenceEqual(decoded.WrittenSpan));
                }
            }
        }
    }

    // ------------------------------------------------------------------ decompression cap

    [Fact]
    public void DecompressionCap_IsEnforcedInEveryMode()
    {
        byte[] src = TestData.Text(300_000, 3);
        foreach (var options in new LZ4FrameOptions[]
        {
            new() { ContentSize = true },                          // whole frame : refused from the header
            new() { ContentSize = true, IndependentBlocks = true },
            LZ4FrameOptions.Default,                               // linked, unknown size : window
            new() { IndependentBlocks = true },                    // independent, unknown size : direct
        })
        {
            byte[] frame = LZ4Native.CompressFrameToArray(src, options);
            foreach (long max in new long[] { 0, 1, 65535, 65536, 65537, 299_999 })
            {
                var writer = new ArrayBufferWriter<byte>();
                var e = Assert.Throws<InvalidDataException>(() => LZ4Frame.Decompress(frame, writer, max));
                Assert.Contains("maximum", e.Message);
                Assert.True(writer.WrittenCount <= max, $"{options} max={max} : {writer.WrittenCount} bytes written");
            }

            foreach (long max in new long[] { 300_000, 300_001, long.MaxValue })
            {
                var writer = new ArrayBufferWriter<byte>();
                Assert.Equal(src.Length, LZ4Frame.Decompress(frame, writer, max));
                Assert.True(src.AsSpan().SequenceEqual(writer.WrittenSpan));
            }

            // the cap is on the whole input : two frames
            Assert.Throws<InvalidDataException>(() => LZ4Frame.Decompress([.. frame, .. frame], new ArrayBufferWriter<byte>(), 500_000));
            Assert.Equal(600_000, LZ4Frame.Decompress([.. frame, .. frame], new ArrayBufferWriter<byte>(), 600_000));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => LZ4Frame.Decompress([], new ArrayBufferWriter<byte>(), -1));
    }

    // ------------------------------------------------------------------ frame info and frame end

    [Fact]
    public void TryGetFrameInfo_DoesNotThrow()
    {
        byte[] frame = LZ4Native.CompressFrameToArray(TestData.Text(1000, 1), new LZ4FrameOptions { ContentSize = true, DictionaryId = 9 });
        Assert.True(LZ4Frame.TryGetFrameInfo(frame, out LZ4FrameInfo? info));
        Assert.Equal(1000UL, info.ContentSize);
        Assert.Equal(9U, info.DictionaryId);
        Assert.False(LZ4Frame.TryGetFrameInfo(frame.AsSpan(0, 10), out info));   // truncated header
        Assert.Null(info);
        Assert.False(LZ4Frame.TryGetFrameInfo([0x5A, 0x2A, 0x4D, 0x18, 0, 0, 0, 0], out _));   // skippable frame
        Assert.False(LZ4Frame.TryGetFrameInfo(TestData.Random(50, 1), out _));
    }

    [Fact]
    public void TryFindFrameEnd_FindsEveryFrame()
    {
        var rng = new Random(5);
        int cases = 0;
        foreach (var options in new LZ4FrameOptions[]
        {
            LZ4FrameOptions.Default,
            new() { BlockChecksum = true, ContentChecksum = true, ContentSize = true, DictionaryId = 3 },
            new() { IndependentBlocks = true, BlockSize = LZ4FrameBlockSize.Max256KB },
        })
        {
            foreach (byte[] src in Samples(1 << 21))
            {
                byte[] frame = LZ4Native.CompressFrameToArray(src, options);
                byte[] next = [.. frame, .. TestData.Random(30, 1)];   // followed by other data

                // whole buffer, then growing buffers with a resumed position : never beyond the frame, the same end
                Assert.True(LZ4Frame.TryFindFrameEnd(Segmented(next, 1000, 3), out long length));
                Assert.Equal(frame.Length, length);

                long position = 0;
                int received = 0;
                while (true)
                {
                    bool complete = LZ4Frame.TryFindFrameEnd(Segmented(next[..received], 777), ref position, out length);
                    if (complete)
                    {
                        Assert.Equal(frame.Length, length);
                        Assert.True(received >= frame.Length);
                        break;
                    }

                    Assert.True(length > received && length <= frame.Length, $"received {received} : length {length}");
                    received = (int)Math.Min(next.Length, rng.Next(2) == 0 ? length : received + rng.Next(5000));
                }

                cases++;
            }
        }

        // skippable frames, truncated ones
        byte[] skippable = [0x5A, 0x2A, 0x4D, 0x18, 5, 0, 0, 0, 1, 2, 3, 4, 5];
        Assert.True(LZ4Frame.TryFindFrameEnd(new ReadOnlySequence<byte>(skippable), out long skipLength));
        Assert.Equal(13, skipLength);
        Assert.False(LZ4Frame.TryFindFrameEnd(new ReadOnlySequence<byte>(skippable[..6]), out skipLength));
        Assert.Equal(8, skipLength);
        Assert.False(LZ4Frame.TryFindFrameEnd(new ReadOnlySequence<byte>(skippable[..9]), out skipLength));
        Assert.Equal(13, skipLength);
        Assert.False(LZ4Frame.TryFindFrameEnd(ReadOnlySequence<byte>.Empty, out skipLength));
        Assert.Equal(4, skipLength);
        output.WriteLine($"{cases} frames");
    }

    [Fact]
    public void TryFindFrameEnd_InvalidFrames_Throw()
    {
        byte[] frame = LZ4Native.CompressFrameToArray(TestData.Text(100_000, 2), LZ4FrameOptions.Default);
        Assert.Throws<InvalidDataException>(() => LZ4Frame.TryFindFrameEnd(new ReadOnlySequence<byte>(TestData.Random(20, 1)), out _));

        byte[] badHeader = (byte[])frame.Clone();
        badHeader[6] ^= 1;   // header checksum
        Assert.Throws<InvalidDataException>(() => LZ4Frame.TryFindFrameEnd(new ReadOnlySequence<byte>(badHeader), out _));

        byte[] badBlock = (byte[])frame.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(badBlock.AsSpan(7), 70_000);   // first block larger than 64 KB
        Assert.Throws<InvalidDataException>(() => LZ4Frame.TryFindFrameEnd(new ReadOnlySequence<byte>(badBlock), out _));

        long negative = -1;
        Assert.Throws<ArgumentOutOfRangeException>(() => LZ4Frame.TryFindFrameEnd(new ReadOnlySequence<byte>(frame), ref negative, out _));
    }
}
