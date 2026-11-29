using System.Buffers;
using System.Buffers.Binary;
using LZ4Managed.Reference;
using Xunit;
using Xunit.Abstractions;

namespace LZ4Managed.Tests;

/// <summary>
/// Validates <see cref="LZ4FrameDecompressor"/> : the same result as one-shot decompression (so as native), however the
/// input and the destinations are split, frame boundaries reported, the same failures on invalid input.
/// </summary>
public class DecompressorTests(ITestOutputHelper output)
{
    private static readonly LZ4FrameOptions[] s_profiles =
    [
        LZ4FrameOptions.Default,
        new() { IndependentBlocks = true, BlockChecksum = true },
        new() { ContentChecksum = true, ContentSize = true, DictionaryId = 7 },
        new() { CompressionLevel = 9, BlockSize = LZ4FrameBlockSize.Max256KB, ContentChecksum = true },
        new() { BlockSize = LZ4FrameBlockSize.Max1MB, IndependentBlocks = true, ContentSize = true },
        new() { BlockSize = LZ4FrameBlockSize.Max4MB, ContentChecksum = true },
    ];

    private static readonly byte[] s_skippable = [0x5A, 0x2A, 0x4D, 0x18, 5, 0, 0, 0, 1, 2, 3, 4, 5];

    /// <summary>
    /// Decompresses <paramref name="input"/> in pieces of random sizes into destinations of random sizes :
    /// returns the output and the number of frames reported done.
    /// </summary>
    internal static (byte[] Output, int Frames) DecompressInPieces(LZ4FrameDecompressor decompressor, byte[] input, Random rng,
        int maxPiece, int maxDestination)
    {
        var result = new List<byte>();
        int frames = 0;
        int pos = 0;
        int piece = 0;
        int pieceEnd = 0;
        while (true)
        {
            if (pos == pieceEnd)
            {
                if (pos == input.Length)
                {
                    break;
                }

                pieceEnd = Math.Min(input.Length, pos + rng.Next(maxPiece + 1));
                piece++;
            }

            var destination = new byte[rng.Next(maxDestination + 1)];
            OperationStatus status = decompressor.Decompress(input.AsSpan(pos, pieceEnd - pos), destination, out int consumed, out int written);
            result.AddRange(destination.AsSpan(0, written));
            pos += consumed;
            switch (status)
            {
                case OperationStatus.Done:
                    frames++;
                    break;
                case OperationStatus.NeedMoreData:
                    Assert.True(pieceEnd == pos, $"NeedMoreData at {pos} of piece ending at {pieceEnd} (input {input.Length}, destination {destination.Length}, written {written})");
                    break;
                default:
                    Assert.Equal(OperationStatus.DestinationTooSmall, status);
                    break;
            }
        }

        // output pending at the end of the input (destinations too small) : delivered without more input
        while (true)
        {
            var destination = new byte[1 + rng.Next(maxDestination + 1)];
            OperationStatus status = decompressor.Decompress([], destination, out _, out int written);
            result.AddRange(destination.AsSpan(0, written));
            if (status == OperationStatus.Done)
            {
                frames++;
            }
            else if (status == OperationStatus.NeedMoreData)
            {
                break;
            }
        }

        return ([.. result], frames);
    }

    [Fact]
    public void AnySplit_GivesTheOneShotResult()
    {
        var rng = new Random(3);
        int cases = 0;
        using var decompressor = new LZ4FrameDecompressor();
        foreach (var options in s_profiles)
        {
            foreach (int size in new[] { 0, 1, 1000, 65536, 70_000, 300_000, (1 << 20) + 7 })
            {
                byte[] src = TestData.Compressible(size, size, 0.6);
                byte[] frame = LZ4Native.CompressFrameToArray(src, options);
                byte[] input = [.. s_skippable, .. frame, .. frame];
                foreach (var (maxPiece, maxDestination) in new[] { (100_000, 200_000), (7000, 100), (1 << 22, 1 << 22), (30, 40) })
                {
                    if (maxPiece < 100 && size > 70_000)
                    {
                        continue;   // tiny pieces : header fields split anywhere, on small frames
                    }

                    decompressor.Reset();
                    var (decoded, frames) = DecompressInPieces(decompressor, input, rng, maxPiece, maxDestination);
                    Assert.Equal(3, frames);
                    Assert.False(decompressor.FrameInProgress);
                    Assert.True(decoded.AsSpan().SequenceEqual([.. src, .. src]), $"{options} size={size} pieces<={maxPiece} : output differs");
                    cases++;
                }

                // into a buffer writer, in pieces
                decompressor.Reset();
                var writer = new ArrayBufferWriter<byte>();
                for (int pos = 0; pos < input.Length; pos += 5000)
                {
                    decompressor.Decompress(input.AsSpan(pos, Math.Min(5000, input.Length - pos)), writer);
                }

                Assert.True(writer.WrittenSpan.SequenceEqual([.. src, .. src]));
            }
        }

        output.WriteLine($"{cases} cases");
    }

    [Fact]
    public void CorruptedFrames_FailAsNative()
    {
        var rng = new Random(17);
        int cases = 0;
        using var decompressor = new LZ4FrameDecompressor();
        foreach (var options in s_profiles)
        {
            foreach (int size in new[] { 10, 1000, 70_000, 300_000 })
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

                    var expected = new byte[size + (4 << 20) + 64];
                    int expectedSize = LZ4Native.DecompressFrames(corrupted, expected, out string? nativeError);

                    decompressor.Reset();
                    byte[]? actual;
                    string? error = null;
                    try
                    {
                        actual = DecompressInPieces(decompressor, corrupted, rng, 1 + rng.Next(80_000), 1 + rng.Next(100_000)).Output;
                        if (decompressor.FrameInProgress)
                        {
                            actual = null;   // truncated
                            error = "truncated";
                        }
                    }
                    catch (InvalidDataException e)
                    {
                        actual = null;
                        error = e.Message;
                    }

                    Assert.True((expectedSize >= 0) == (actual != null),
                        $"{options} size={size} iter={iter} : native {expectedSize} ({nativeError}), managed {(actual == null ? error : "succeeded")}");
                    if (actual != null)
                    {
                        Assert.True(expected.AsSpan(0, expectedSize).SequenceEqual(actual));
                    }

                    cases++;
                }
            }
        }

        output.WriteLine($"{cases} corrupted frames");
    }

    [Fact]
    public void Cap_And_Misuse()
    {
        byte[] src = TestData.Text(300_000, 4);
        foreach (var options in new LZ4FrameOptions[] { new() { ContentSize = true }, LZ4FrameOptions.Default, new() { IndependentBlocks = true } })
        {
            byte[] frame = LZ4Native.CompressFrameToArray(src, options);
            using var capped = new LZ4FrameDecompressor(maxDecompressedSize: 100_000);
            var writer = new ArrayBufferWriter<byte>();
            Assert.Throws<InvalidDataException>(() => capped.Decompress(frame, writer));
            Assert.True(writer.WrittenCount <= 100_000);
            Assert.Throws<InvalidOperationException>(() => capped.Decompress(frame, writer));   // failed : Reset() first
            capped.Reset();
            Assert.Throws<InvalidDataException>(() => capped.Decompress(frame, writer));

            using var exact = new LZ4FrameDecompressor(maxDecompressedSize: 300_000);
            writer.Clear();
            Assert.Equal(300_000, exact.Decompress(frame, writer));
        }

        var d = new LZ4FrameDecompressor();
        Assert.Throws<InvalidDataException>(() => d.Decompress(TestData.Random(20, 1), new ArrayBufferWriter<byte>()));
        d.Dispose();
        Assert.Throws<ObjectDisposedException>(() => d.Decompress([], new byte[10], out _, out _));
    }

    [Fact]
    public void Writer_CanDrainOutputPendingAfterASpanCall()
    {
        byte[] source = TestData.Text(100_000, 4);
        byte[] frame = LZ4Frame.Compress(source);
        byte[] prefix = new byte[13];
        using var decompressor = new LZ4FrameDecompressor();

        Assert.Equal(OperationStatus.DestinationTooSmall, decompressor.Decompress(frame, prefix, out int consumed, out int written));
        Assert.Equal(prefix.Length, written);
        Assert.True(source.AsSpan(0, written).SequenceEqual(prefix));

        var writer = new ArrayBufferWriter<byte>();
        Assert.Equal(source.Length - written, decompressor.Decompress(frame.AsSpan(consumed), writer));
        Assert.True(source.AsSpan(written).SequenceEqual(writer.WrittenSpan));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullDestination_LeavesNextIndependentBlockForTheNextCall(bool compressible)
    {
        const int blockSize = 64 * 1024;
        byte[] source = compressible ? TestData.Repetitive(2 * blockSize, 3) : TestData.Random(2 * blockSize, 3);
        byte[] frame = LZ4Frame.Compress(source, new LZ4FrameOptions
        {
            IndependentBlocks = true,
            BlockChecksum = true,
            ContentChecksum = true,
            ContentSize = true,
        });
        int headerSize = LZ4Frame.GetFrameInfo(frame).HeaderSize;
        uint blockHeader = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(headerSize));
        Assert.Equal(compressible, (blockHeader & 0x80000000U) == 0);
        int nextPayloadOffset = headerSize + (int)(blockHeader & 0x7FFFFFFFU) + 3 * sizeof(uint);
        byte[] destination = new byte[blockSize];
        using var decompressor = new LZ4FrameDecompressor(maxDecompressedSize: source.Length);

        Assert.Equal(OperationStatus.DestinationTooSmall, decompressor.Decompress(frame, destination, out int consumed, out int written));
        Assert.Equal(nextPayloadOffset, consumed);
        Assert.Equal(blockSize, written);
        Assert.Equal(blockSize, decompressor.TotalDecompressed);
        Assert.True(source.AsSpan(0, blockSize).SequenceEqual(destination));

        Assert.Equal(OperationStatus.Done, decompressor.Decompress(frame.AsSpan(consumed), destination, out int tailConsumed, out written));
        Assert.Equal(frame.Length - consumed, tailConsumed);
        Assert.Equal(blockSize, written);
        Assert.True(source.AsSpan(blockSize).SequenceEqual(destination));

        decompressor.Reset();
        frame[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => decompressor.Decompress(frame, new byte[source.Length], out _, out _));
    }

    [Fact]
    public void FullDestination_StillProcessesEmptyBlocksAndFooter()
    {
        byte[] source = TestData.Text(4096, 2);
        byte[] frame = LZ4Frame.Compress(source, new LZ4FrameOptions { IndependentBlocks = true, ContentChecksum = true });
        byte[] emptyBlocks = [0, 0, 0, 0x80, 1, 0, 0, 0, 0]; // Empty uncompressed and compressed blocks.
        const int footerSize = 2 * sizeof(uint);
        byte[] input = [.. frame.AsSpan(0, frame.Length - footerSize), .. emptyBlocks, .. frame.AsSpan(frame.Length - footerSize)];
        byte[] destination = new byte[source.Length];
        using var decompressor = new LZ4FrameDecompressor();

        Assert.Equal(OperationStatus.Done, decompressor.Decompress(input, destination, out int consumed, out int written));
        Assert.Equal(input.Length, consumed);
        Assert.Equal(source.Length, written);
        Assert.Equal(source, destination);
    }

    [Fact]
    public void FrameInfo_And_Progress()
    {
        byte[] frame = LZ4Native.CompressFrameToArray(TestData.Text(100_000, 1), new LZ4FrameOptions { ContentSize = true });
        using var decompressor = new LZ4FrameDecompressor();
        Assert.False(decompressor.FrameInProgress);
        Assert.Equal(OperationStatus.NeedMoreData, decompressor.Decompress(frame.AsSpan(0, 2), new byte[10], out _, out _));
        Assert.True(decompressor.FrameInProgress);
        Assert.Null(decompressor.FrameInfo);
        Assert.Equal(OperationStatus.NeedMoreData, decompressor.Decompress(frame.AsSpan(2, 20), new byte[10], out _, out _));
        Assert.Equal(100_000UL, decompressor.FrameInfo?.ContentSize);
        var rest = new byte[200_000];
        Assert.Equal(OperationStatus.Done, decompressor.Decompress(frame.AsSpan(22), rest, out int consumed, out int written));
        Assert.Equal(frame.Length - 22, consumed);
        Assert.Equal(100_000, written);
        Assert.False(decompressor.FrameInProgress);
        Assert.Null(decompressor.FrameInfo);
    }
}
