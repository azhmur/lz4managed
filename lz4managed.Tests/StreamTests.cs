using LZ4Managed.Internal;
using LZ4Managed.Reference;
using Xunit;
using Xunit.Abstractions;

namespace LZ4Managed.Tests;

/// <summary>
/// Validates the frame streams : the encoder stream must produce the frames of native LZ4F_compressFrame()
/// on the whole content, whatever the sizes of the writes ; the decoder stream must decode as native.
/// </summary>
public class StreamTests(ITestOutputHelper output)
{
    private static readonly Lazy<byte[]> s_corelib = new(TestData.CoreLib);

    private static readonly int[] s_sizes = [0, 1, 13, 1000, 65535, 65536, 65537, 200_000, 262144, 262145, (1 << 20) + 5, (4 << 20) + 3000];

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

    /// <summary>Write patterns : one write, random sizes, block-aligned sizes, 1-byte writes (small inputs).</summary>
    private static IEnumerable<(string Name, Func<int, Random, int> NextSize)> WritePatterns(int length)
    {
        yield return ("single", (remaining, _) => remaining);
        yield return ("random", (remaining, rng) => 1 + rng.Next(rng.Next(3) == 0 ? 300_000 : 5000));
        yield return ("64KB", (remaining, _) => 65536);
        if (length <= 70_000)
        {
            yield return ("1-byte", (_, _) => 1);
        }
    }

    private static byte[] CompressWithStream(byte[] data, LZ4FrameOptions options, Func<int, Random, int> nextSize, int seed, bool declareSize)
    {
        var rng = new Random(seed);
        using var ms = new MemoryStream();
        using (var encoder = new LZ4FrameEncoderStream(ms, options, declareSize ? data.Length : -1, leaveOpen: true))
        {
            int pos = 0;
            while (pos < data.Length)
            {
                int n = Math.Min(Math.Max(1, nextSize(data.Length - pos, rng)), data.Length - pos);
                encoder.Write(data, pos, n);
                pos += n;
            }
        }

        return ms.ToArray();
    }

    // ------------------------------------------------------------------ XXH32 streaming

    [Fact]
    public void XxHash32State_MatchesOneShot()
    {
        var rng = new Random(5);
        foreach (int size in new[] { 0, 1, 3, 4, 15, 16, 17, 31, 32, 33, 100, 1000, 65537 })
        {
            byte[] data = TestData.Random(size, size);
            for (int iter = 0; iter < 20; iter++)
            {
                var state = XxHash32.State.Create();
                int pos = 0;
                while (pos < size)
                {
                    int n = Math.Min(1 + rng.Next(40), size - pos);
                    state.Update(data.AsSpan(pos, n));
                    pos += n;
                }

                Assert.Equal(XxHash32.Hash(data), state.Digest());
            }
        }
    }

    // ------------------------------------------------------------------ encoder stream

    [Theory]
    [MemberData(nameof(FrameValidationTests.Profiles), MemberType = typeof(FrameValidationTests))]
    public void EncoderStream_IsIdenticalToNativeFrame(string profile, LZ4FrameOptions options, int maxSize)
    {
        int count = 0;
        foreach (byte[] data in Samples(Math.Min(maxSize, 1 << 21)))
        {
            byte[] expected = LZ4Native.CompressFrameToArray(data, options);
            foreach (var (pattern, nextSize) in WritePatterns(data.Length))
            {
                byte[] actual = CompressWithStream(data, options, nextSize, data.Length, declareSize: options.ContentSize);
                Assert.True(expected.AsSpan().SequenceEqual(actual),
                    $"{profile} size={data.Length} writes={pattern} : stream frame differs ({expected.Length} vs {actual.Length} bytes, "
                    + $"first difference at {expected.AsSpan().CommonPrefixLength(actual)})");
                count++;
            }
        }

        output.WriteLine($"{count} streams");
    }

    [Theory]
    [InlineData(0, LZ4FrameBlockSize.Max64KB)]
    [InlineData(0, LZ4FrameBlockSize.Max4MB)]
    [InlineData(-3, LZ4FrameBlockSize.Max1MB)]
    [InlineData(2, LZ4FrameBlockSize.Max256KB)]
    [InlineData(3, LZ4FrameBlockSize.Max64KB)]
    [InlineData(9, LZ4FrameBlockSize.Max4MB)]
    public void EncoderStream_WholeCoreLib_IsIdenticalToNativeFrame(int level, LZ4FrameBlockSize blockSize)
    {
        // 15 MB : the window slides over many blocks (HC : its history follows the chains' lazy insertion)
        byte[] data = s_corelib.Value;
        var options = new LZ4FrameOptions { CompressionLevel = level, BlockSize = blockSize, ContentChecksum = true };
        byte[] expected = LZ4Native.CompressFrameToArray(data, options);
        byte[] actual = CompressWithStream(data, options, (_, rng) => 1 + rng.Next(1 << 20), 1, declareSize: false);
        Assert.True(expected.AsSpan().SequenceEqual(actual),
            $"level={level} {blockSize} : first difference at {expected.AsSpan().CommonPrefixLength(actual)} of {expected.Length}");
        Assert.True(data.AsSpan().SequenceEqual(LZ4Frame.Decompress(actual)));
    }

    [Fact]
    public async Task EncoderStream_Async_IsIdenticalToNativeFrame()
    {
        byte[] data = TestData.Text(3_000_000, 9);
        foreach (var options in new LZ4FrameOptions[] { LZ4FrameOptions.Default, new() { CompressionLevel = 9, ContentChecksum = true, BlockChecksum = true } })
        {
            byte[] expected = LZ4Native.CompressFrameToArray(data, options);
            var rng = new Random(3);
            using var ms = new MemoryStream();
            await using (var encoder = new LZ4FrameEncoderStream(ms, options, leaveOpen: true))
            {
                int pos = 0;
                while (pos < data.Length)
                {
                    int n = Math.Min(1 + rng.Next(100_000), data.Length - pos);
                    await encoder.WriteAsync(data.AsMemory(pos, n));
                    pos += n;
                }
            }

            Assert.True(expected.AsSpan().SequenceEqual(ms.ToArray()));
        }
    }

    [Fact]
    public void EncoderStream_DeclaredContentSize_IsVerified()
    {
        var options = new LZ4FrameOptions { ContentSize = true };
        Assert.Throws<ArgumentException>(() => new LZ4FrameEncoderStream(new MemoryStream(), options));

        // less than declared : the frame can't be completed
        var encoder = new LZ4FrameEncoderStream(new MemoryStream(), options, 1000);
        encoder.Write(new byte[999]);
        Assert.Throws<InvalidOperationException>(() => encoder.Dispose());

        // more than declared : rejected by the write (nothing consumed), then the frame can't be completed either
        var encoder2 = new LZ4FrameEncoderStream(new MemoryStream(), LZ4FrameOptions.Default, 100);
        Assert.Throws<InvalidOperationException>(() => encoder2.Write(new byte[101]));
        Assert.Throws<InvalidOperationException>(() => encoder2.Dispose());

        // exactly as declared
        var ms = new MemoryStream();
        using (var encoder3 = new LZ4FrameEncoderStream(ms, options, 100_000, leaveOpen: true))
        {
            encoder3.Write(new byte[100_000]);
        }

        Assert.Equal((ulong)100_000, LZ4Frame.GetFrameInfo(ms.ToArray()).ContentSize);
    }

    [Fact]
    public void EncoderStream_LeaveOpen_And_Dispose()
    {
        var ms = new MemoryStream();
        using (var encoder = new LZ4FrameEncoderStream(ms, leaveOpen: true))
        {
            encoder.WriteByte(42);
        }

        Assert.True(ms.CanRead);
        Assert.Equal([42], LZ4Frame.Decompress(ms.ToArray()));

        var ms2 = new MemoryStream();
        new LZ4FrameEncoderStream(ms2).Dispose();
        Assert.False(ms2.CanRead);
    }

    // ------------------------------------------------------------------ decoder stream

    private static byte[] DecompressWithStream(byte[] frames, int seed, int maxRead)
    {
        var rng = new Random(seed);
        using var decoder = new LZ4FrameDecoderStream(new MemoryStream(frames));
        using var result = new MemoryStream();
        var buffer = new byte[maxRead];
        int n;
        while ((n = decoder.Read(buffer, 0, 1 + rng.Next(maxRead))) > 0)
        {
            result.Write(buffer, 0, n);
        }

        return result.ToArray();
    }

    [Fact]
    public void DecoderStream_DecodesNativeFrames()
    {
        int count = 0;
        foreach (var profile in FrameValidationTests.Profiles())
        {
            var options = (LZ4FrameOptions)profile[1];
            foreach (byte[] data in Samples(Math.Min((int)profile[2], 1 << 20)))
            {
                byte[] frame = LZ4Native.CompressFrameToArray(data, options);
                Assert.True(data.AsSpan().SequenceEqual(DecompressWithStream(frame, data.Length, 70_000)), $"{profile[0]} size={data.Length}");
                count++;
            }
        }

        output.WriteLine($"{count} frames");
    }

    [Fact]
    public async Task DecoderStream_ConcatenatedSkippableEmpty_Async()
    {
        byte[] a = TestData.Text(300_000, 1);
        byte[] b = TestData.Compressible(100_000, 2);
        byte[] skippable = [0x51, 0x2A, 0x4D, 0x18, 3, 0, 0, 0, 7, 8, 9];
        byte[] frames =
        [
            .. LZ4Native.CompressFrameToArray(a, new LZ4FrameOptions { ContentChecksum = true }),
            .. skippable,
            .. LZ4Native.CompressFrameToArray([], LZ4FrameOptions.Default),
            .. LZ4Native.CompressFrameToArray(b, new LZ4FrameOptions { IndependentBlocks = true, BlockChecksum = true, ContentSize = true }),
        ];
        await using var decoder = new LZ4FrameDecoderStream(new MemoryStream(frames));
        using var result = new MemoryStream();
        await decoder.CopyToAsync(result, 7000);
        Assert.True(a.Concat(b).ToArray().AsSpan().SequenceEqual(result.ToArray()));

        Assert.Empty(DecompressWithStream([], 1, 100));
    }

    [Fact]
    public void DecoderStream_CorruptedFrames_MatchNative()
    {
        var rng = new Random(11);
        int cases = 0;
        foreach (var options in new LZ4FrameOptions[]
        {
            LZ4FrameOptions.Default,
            new() { IndependentBlocks = true, BlockChecksum = true },
            new() { ContentChecksum = true, ContentSize = true },
            new() { CompressionLevel = 9, BlockSize = LZ4FrameBlockSize.Max256KB },
        })
        {
            foreach (int size in new[] { 10, 1000, 70_000, 300_000 })
            {
                byte[] data = TestData.Text(size, size);
                byte[] frame = LZ4Native.CompressFrameToArray(data, options);
                for (int iter = 0; iter < 40; iter++)
                {
                    byte[] corrupted = (byte[])frame.Clone();
                    switch (iter % 3)
                    {
                        case 0:
                            corrupted[rng.Next(corrupted.Length)] ^= (byte)(1 << rng.Next(8));
                            break;
                        case 1:
                            corrupted[rng.Next(Math.Min(corrupted.Length, 19))] = (byte)rng.Next(256);
                            break;
                        default:
                            corrupted = frame.AsSpan(0, rng.Next(frame.Length)).ToArray();
                            break;
                    }

                    int expected = LZ4Native.DecompressFrames(corrupted, new byte[size + 64], out string? nativeError);
                    byte[]? actual;
                    try
                    {
                        actual = DecompressWithStream(corrupted, iter, 50_000);
                    }
                    catch (InvalidDataException)
                    {
                        actual = null;
                    }

                    Assert.True((expected >= 0) == (actual != null), $"size={size} iter={iter} : native {expected} ({nativeError}), stream {(actual == null ? "failed" : "succeeded")}");
                    if (actual != null)
                    {
                        Assert.Equal(expected, actual.Length);
                    }

                    cases++;
                }
            }
        }

        output.WriteLine($"{cases} corrupted frames");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public void Streams_ReuseMemory(int level)
    {
        // once warmed up, streams take their buffers and LZ4 state from pools : no allocation proportional to blocks
        byte[] data = TestData.Text(1_000_000, 8);
        var options = new LZ4FrameOptions { CompressionLevel = level, ContentChecksum = true };
        byte[] compressed = new byte[LZ4Frame.MaxCompressedSize(data.Length, options)];
        byte[] frame = LZ4Frame.Compress(data, options);
        byte[] chunk = new byte[65536];

        void Compress()
        {
            using var output = new MemoryStream(compressed);
            using var encoder = new LZ4FrameEncoderStream(output, options, leaveOpen: true);
            for (int pos = 0; pos < data.Length; pos += chunk.Length)
            {
                encoder.Write(data, pos, Math.Min(chunk.Length, data.Length - pos));
            }
        }

        void Decompress()
        {
            using var decoder = new LZ4FrameDecoderStream(new MemoryStream(frame));
            while (decoder.Read(chunk) > 0)
            {
            }
        }

        for (int i = 0; i < 3; i++)
        {
            Compress();
            Decompress();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
        {
            Compress();
        }

        long perEncoder = (GC.GetAllocatedBytesForCurrentThread() - before) / 20;
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
        {
            Decompress();
        }

        long perDecoder = (GC.GetAllocatedBytesForCurrentThread() - before) / 20;
        output.WriteLine($"allocated per frame : encoder {perEncoder} bytes, decoder {perDecoder} bytes");
        Assert.True(perEncoder < 4096, $"encoder stream allocates {perEncoder} bytes per frame");
        Assert.True(perDecoder < 4096, $"decoder stream allocates {perDecoder} bytes per frame");
    }

    [Fact]
    public void Streams_RoundTrip_LargeRandomChunks()
    {
        byte[] data = TestData.Compressible(10_000_000, 77, 0.5);
        var options = new LZ4FrameOptions { BlockSize = LZ4FrameBlockSize.Max1MB, ContentChecksum = true, BlockChecksum = true };
        byte[] frame = CompressWithStream(data, options, (_, rng) => 1 + rng.Next(3_000_000), 5, declareSize: false);
        Assert.True(LZ4Native.CompressFrameToArray(data, options).AsSpan().SequenceEqual(frame));
        Assert.True(data.AsSpan().SequenceEqual(DecompressWithStream(frame, 6, 2_000_000)));
    }
}
