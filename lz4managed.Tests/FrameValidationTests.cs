using System.Buffers.Binary;
using System.IO.Hashing;
using LZ4Managed.Reference;
using Xunit;
using Xunit.Abstractions;

namespace LZ4Managed.Tests;

/// <summary>
/// Validates the managed LZ4 frame implementation against the native one (lz4frame.c) :
/// compressed frames must be byte-identical, and decompression must succeed or fail as native, with the same output.
/// </summary>
public class FrameValidationTests(ITestOutputHelper output)
{
    private static readonly Lazy<byte[]> s_sources = new(TestData.Lz4Sources);
    private static readonly Lazy<byte[]> s_corelib = new(TestData.CoreLib);

    /// <summary>Sizes around block boundaries (64 KB, 256 KB, 1 MB, 4 MB) and the 64 KB + 11 table switch.</summary>
    private static readonly int[] s_sizes =
        [0, 1, 12, 13, 100, 4096, 65535, 65536, 65537, 65547, 65548, 100_000, 131072, 262144, 262145, 600_000,
         1 << 20, (1 << 20) + 1, (4 << 20) + 3000];

    private static byte[] Generate(string kind, int size, int seed) => kind switch
    {
        "random" => TestData.Random(size, seed),
        "compressible" => TestData.Compressible(size, seed, 0.6),
        "repetitive" => TestData.Repetitive(size, seed),
        "text" => TestData.Text(size, seed),
        "zeros" => TestData.Zeros(size),
        "lz4sources" => Slice(s_sources.Value, size),
        "corelib" => Slice(s_corelib.Value, size),
        _ => throw new ArgumentException(kind),
    };

    private static byte[] Slice(byte[] data, int size) => size >= data.Length ? data : data.AsSpan(0, size).ToArray();

    private static readonly string[] s_kinds = ["random", "compressible", "repetitive", "text", "zeros", "lz4sources", "corelib"];

    private static IEnumerable<byte[]> Samples(int maxSize)
    {
        foreach (string kind in s_kinds)
        {
            foreach (int size in s_sizes.Where(s => s <= maxSize))
            {
                yield return Generate(kind, size, size + kind.Length);
            }
        }
    }

    /// <summary>Option profiles, with the largest input size tested for each (high levels are slow).</summary>
    public static IEnumerable<object[]> Profiles()
    {
        var profiles = new (string Name, LZ4FrameOptions Options, int MaxSize)[]
        {
            ("default", LZ4FrameOptions.Default, int.MaxValue),
            ("independent", new() { IndependentBlocks = true }, int.MaxValue),
            ("256KB", new() { BlockSize = LZ4FrameBlockSize.Max256KB }, int.MaxValue),
            ("1MB-independent", new() { BlockSize = LZ4FrameBlockSize.Max1MB, IndependentBlocks = true }, int.MaxValue),
            ("4MB-checksums", new() { BlockSize = LZ4FrameBlockSize.Max4MB, ContentChecksum = true, BlockChecksum = true }, int.MaxValue),
            ("64KB-all-flags", new() { BlockSize = LZ4FrameBlockSize.Max64KB, ContentChecksum = true, BlockChecksum = true, ContentSize = true, DictionaryId = 0x12345678 }, int.MaxValue),
            ("level1", new() { CompressionLevel = 1, ContentSize = true }, int.MaxValue),
            ("accel-8", new() { CompressionLevel = -7 }, int.MaxValue),
            ("accel-max", new() { CompressionLevel = int.MinValue, IndependentBlocks = true }, int.MaxValue),
            ("hc2", new() { CompressionLevel = 2 }, int.MaxValue),
            ("hc2-independent", new() { CompressionLevel = 2, IndependentBlocks = true, BlockSize = LZ4FrameBlockSize.Max256KB }, int.MaxValue),
            ("hc4", new() { CompressionLevel = 4, ContentChecksum = true }, int.MaxValue),
            ("hc9", new() { CompressionLevel = 9, BlockSize = LZ4FrameBlockSize.Max1MB }, 1 << 21),
            ("hc9-independent", new() { CompressionLevel = 9, IndependentBlocks = true }, 1 << 21),
            ("hc10", new() { CompressionLevel = 10 }, 700_000),
            ("hc11-independent-fds", new() { CompressionLevel = 11, IndependentBlocks = true, FavorDecompressionSpeed = true }, 300_000),
            ("hc12-fds", new() { CompressionLevel = 12, FavorDecompressionSpeed = true, BlockChecksum = true }, 300_000),
            ("hc99", new() { CompressionLevel = 99, BlockSize = LZ4FrameBlockSize.Max256KB }, 300_000),
        };
        foreach (var (name, options, maxSize) in profiles)
        {
            yield return [name, options, maxSize];
        }
    }

    // ------------------------------------------------------------------ compression

    [Theory]
    [MemberData(nameof(Profiles))]
    public void CompressFrame_IsIdenticalToNative(string profile, LZ4FrameOptions options, int maxSize)
    {
        int count = 0;
        foreach (byte[] src in Samples(maxSize))
        {
            int bound = LZ4Frame.MaxCompressedSize(src.Length, options);
            Assert.Equal(LZ4Native.CompressFrameBound(src.Length, options), bound);

            var expected = new byte[bound];
            int expectedSize = LZ4Native.CompressFrame(src, expected, options);
            var actual = new byte[bound];
            int actualSize = LZ4Frame.Compress(src, actual, options);

            Assert.True(expectedSize > 0, $"{profile} size={src.Length} : native compression failed");
            Assert.True(expectedSize == actualSize, $"{profile} size={src.Length} : native {expectedSize} bytes, managed {actualSize}");
            Assert.True(expected.AsSpan(0, expectedSize).SequenceEqual(actual.AsSpan(0, actualSize)),
                $"{profile} size={src.Length} : frame differs at {expected.AsSpan(0, expectedSize).CommonPrefixLength(actual.AsSpan(0, actualSize))}");

            // round trip, managed and native decoders
            byte[] decoded = LZ4Frame.Decompress(actual.AsSpan(0, actualSize));
            Assert.True(src.AsSpan().SequenceEqual(decoded), $"{profile} size={src.Length} : round trip mismatch");
            var nativeDecoded = new byte[src.Length + 1];
            Assert.Equal(src.Length, LZ4Native.DecompressFrames(actual.AsSpan(0, actualSize), nativeDecoded, out _));
            count++;
        }

        output.WriteLine($"{count} frames");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(9)]
    public void CompressFrame_SmallDestination_MatchesNative(int level)
    {
        foreach (bool independent in new[] { false, true })
        {
            var options = new LZ4FrameOptions { CompressionLevel = level, IndependentBlocks = independent, ContentChecksum = true, BlockChecksum = true };
            foreach (byte[] src in Samples(300_000))
            {
                int bound = LZ4Frame.MaxCompressedSize(src.Length, options);
                var full = new byte[bound];
                int fullSize = LZ4Native.CompressFrame(src, full, options);
                var capacities = new SortedSet<int> { 0, 6, 7, 10, 11, fullSize - 9, fullSize - 5, fullSize - 4, fullSize - 1, fullSize, fullSize / 2, bound - 1 };
                foreach (int cap in capacities.Where(c => c >= 0 && c <= bound))
                {
                    var expected = new byte[cap];
                    int expectedSize = LZ4Native.CompressFrame(src, expected, options);
                    var actual = new byte[cap];
                    int actualSize = LZ4Frame.Compress(src, actual, options);
                    Assert.True(Math.Max(expectedSize, 0) == actualSize,
                        $"level={level} independent={independent} size={src.Length} cap={cap} : native {expectedSize}, managed {actualSize}");
                    if (actualSize > 0)
                    {
                        Assert.True(expected.AsSpan(0, expectedSize).SequenceEqual(actual.AsSpan(0, actualSize)));
                    }
                }
            }
        }
    }

    [Fact]
    public void CompressFrame_WholeCoreLib_IsIdenticalToNative()
    {
        byte[] src = s_corelib.Value;
        foreach (var options in new LZ4FrameOptions[]
        {
            new() { ContentChecksum = true },
            new() { BlockSize = LZ4FrameBlockSize.Max4MB, IndependentBlocks = true },
            new() { CompressionLevel = 3, BlockSize = LZ4FrameBlockSize.Max256KB },
        })
        {
            var expected = new byte[LZ4Frame.MaxCompressedSize(src.Length, options)];
            var actual = new byte[expected.Length];
            int expectedSize = LZ4Native.CompressFrame(src, expected, options);
            int actualSize = LZ4Frame.Compress(src, actual, options);
            Assert.Equal(expectedSize, actualSize);
            Assert.True(expected.AsSpan(0, expectedSize).SequenceEqual(actual.AsSpan(0, actualSize)), $"{options} : frame differs");
            Assert.True(src.AsSpan().SequenceEqual(LZ4Frame.Decompress(actual.AsSpan(0, actualSize))));
        }
    }

    [Fact]
    public void InvalidOptions_AreRejected()
    {
        var invalid = new LZ4FrameOptions { BlockSize = (LZ4FrameBlockSize)3 };
        Assert.Throws<ArgumentException>(() => LZ4Frame.Compress([1, 2, 3], new byte[100], invalid));
        Assert.Throws<ArgumentException>(() => LZ4Frame.MaxCompressedSize(10, invalid));
        Assert.Throws<ArgumentOutOfRangeException>(() => LZ4Frame.MaxCompressedSize(-1));
    }

    // ------------------------------------------------------------------ decompression

    /// <summary>Decodes with both implementations : same success or failure, same output on success.</summary>
    private static void AssertSameDecode(byte[] frames, int capacity, string what)
    {
        var expected = new byte[capacity];
        int expectedSize = LZ4Native.DecompressFrames(frames, expected, out string? nativeError);

        var actual = new byte[capacity];
        int actualSize;
        string? managedError = null;
        try
        {
            actualSize = LZ4Frame.TryDecompress(frames, actual, out int written) ? written : -2;
        }
        catch (InvalidDataException e)
        {
            actualSize = -1;
            managedError = e.Message;
        }

        Assert.True((expectedSize >= 0) == (actualSize >= 0),
            $"{what} : native {expectedSize} ({nativeError}), managed {actualSize} ({managedError})");
        if (actualSize >= 0)
        {
            Assert.Equal(expectedSize, actualSize);
            Assert.True(expected.AsSpan(0, expectedSize).SequenceEqual(actual.AsSpan(0, actualSize)), $"{what} : decoded data differs");
        }
    }

    private static readonly LZ4FrameOptions[] s_decodeProfiles =
    [
        LZ4FrameOptions.Default,
        new() { IndependentBlocks = true, BlockChecksum = true },
        new() { ContentChecksum = true, ContentSize = true, DictionaryId = 7 },
        new() { CompressionLevel = 9, BlockSize = LZ4FrameBlockSize.Max256KB, ContentChecksum = true },
    ];

    [Fact]
    public void Decompress_ConcatenatedAndSkippableFrames_MatchNative()
    {
        byte[] a = LZ4Native.CompressFrameToArray(Generate("text", 200_000, 1), s_decodeProfiles[0]);
        byte[] b = LZ4Native.CompressFrameToArray(Generate("compressible", 70_000, 2), s_decodeProfiles[2]);
        byte[] empty = LZ4Native.CompressFrameToArray([], s_decodeProfiles[2]);
        byte[] skippable = [0x5A, 0x2A, 0x4D, 0x18, 5, 0, 0, 0, 1, 2, 3, 4, 5];
        byte[] skippableEmpty = [0x50, 0x2A, 0x4D, 0x18, 0, 0, 0, 0];
        byte[][] streams =
        [
            [.. a, .. b],
            [.. skippable, .. a, .. skippableEmpty, .. b, .. empty],
            [.. empty, .. empty],
            skippable,
            [.. a, .. a, .. a],
        ];
        for (int i = 0; i < streams.Length; i++)
        {
            AssertSameDecode(streams[i], 1 << 20, $"stream #{i}");
        }
    }

    [Fact]
    public void Decompress_CorruptedFrames_MatchNative()
    {
        var rng = new Random(7);
        int cases = 0;
        foreach (var options in s_decodeProfiles)
        {
            foreach (string kind in new[] { "text", "random", "repetitive", "lz4sources" })
            {
                foreach (int size in new[] { 0, 10, 1000, 65536, 150_000 })
                {
                    byte[] src = Generate(kind, size, size);
                    byte[] frame = LZ4Native.CompressFrameToArray(src, options);
                    AssertSameDecode(frame, size + 64, $"{kind} {size} valid");

                    for (int iter = 0; iter < 40; iter++)
                    {
                        byte[] corrupted = (byte[])frame.Clone();
                        switch (iter % 4)
                        {
                            case 0:
                                corrupted[rng.Next(corrupted.Length)] ^= (byte)(1 << rng.Next(8));
                                break;
                            case 1:   // within the header : flags, block size, checksum
                                corrupted[rng.Next(Math.Min(corrupted.Length, 19))] = (byte)rng.Next(256);
                                break;
                            case 2:
                                corrupted = frame.AsSpan(0, rng.Next(frame.Length)).ToArray();
                                break;
                            default:
                                corrupted = [.. frame, .. TestData.Random(1 + rng.Next(20), iter)];
                                break;
                        }

                        AssertSameDecode(corrupted, size + 64, $"{kind} {size} iter={iter}");
                        cases++;
                    }
                }
            }
        }

        output.WriteLine($"{cases} corrupted frames");
    }

    [Fact]
    public void Decompress_CraftedBlocks_MatchNative()
    {
        // frame header (independent blocks, 64 KB, no checksum) followed by crafted blocks
        byte[] header = LZ4Native.CompressFrameToArray([], new LZ4FrameOptions { IndependentBlocks = true })[..7];
        byte[] Frame(params byte[][] blocks) => [.. header, .. blocks.SelectMany(b => b), 0, 0, 0, 0];
        byte[] Block(uint headerValue, params byte[] data) => [.. BitConverter.GetBytes(headerValue), .. data];

        byte[][] frames =
        [
            Frame(Block(0x80000000)),                              // empty uncompressed block
            Frame(Block(0x80000003, 1, 2, 3)),                     // uncompressed block
            Frame(Block(1, 0)),                                    // compressed block : empty last literals
            Frame(Block(0)),                                       // endMark only
            Frame(Block(0x00010001, new byte[65537])),             // block larger than max block size
            Frame(Block(0x80010000, new byte[65536])),             // uncompressed block of exactly max size
            Frame(Block(2, 0x10, 0x41)),                           // 1 literal
            Frame(Block(5, 0x14, 0x41, 0x02, 0x00, 0x50)),         // offset beyond start
            [.. header, .. Block(2, 0x10, 0x41)],                  // missing endMark
        ];
        for (int i = 0; i < frames.Length; i++)
        {
            AssertSameDecode(frames[i], 200_000, $"crafted #{i}");
        }
    }

    [Fact]
    public void Decompress_RandomGarbage_MatchesNative()
    {
        var rng = new Random(99);
        byte[] header = LZ4Native.CompressFrameToArray([], LZ4FrameOptions.Default)[..7];
        for (int i = 0; i < 3000; i++)
        {
            byte[] garbage = TestData.Random(rng.Next(300), i);
            byte[] input = i % 2 == 0 ? [.. header, .. garbage] : garbage;
            AssertSameDecode(input, 100_000, $"garbage #{i}");
        }
    }

    [Fact]
    public void Decompress_DestinationTooSmall_ReturnsFalse()
    {
        byte[] src = Generate("text", 100_000, 3);
        byte[] frame = LZ4Frame.Compress(src);
        Assert.False(LZ4Frame.TryDecompress(frame, new byte[src.Length - 1], out _));
        Assert.Throws<ArgumentException>(() => LZ4Frame.Decompress(frame, new byte[1000]));
        Assert.True(LZ4Frame.TryDecompress(frame, new byte[src.Length], out int written));
        Assert.Equal(src.Length, written);
    }

    [Fact]
    public void ArrayDecompress_LimitAppliesAcrossFrames()
    {
        byte[] first = [1, 2, 3];
        byte[] second = TestData.Repetitive(150_000, 10);
        byte[] frames =
        [
            .. LZ4Frame.Compress(first, new LZ4FrameOptions { ContentSize = true }),
            .. LZ4Frame.Compress(second, new LZ4FrameOptions { ContentChecksum = true }),
        ];
        int length = first.Length + second.Length;

        Assert.Equal([.. first, .. second], LZ4Frame.Decompress(frames, maxDecompressedSize: length));
        Assert.Throws<InvalidDataException>(() => LZ4Frame.Decompress(frames, maxDecompressedSize: length - 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => LZ4Frame.Decompress([], maxDecompressedSize: -1));
        Assert.Empty(LZ4Frame.Decompress(LZ4Frame.Compress([]), maxDecompressedSize: 0));
    }

    [Fact]
    public void GetFrameInfo_ReadsHeader()
    {
        byte[] src = Generate("text", 300_000, 4);
        var options = new LZ4FrameOptions
        {
            BlockSize = LZ4FrameBlockSize.Max1MB,
            IndependentBlocks = true,
            ContentChecksum = true,
            BlockChecksum = true,
            ContentSize = true,
            DictionaryId = 42,
        };
        LZ4FrameInfo info = LZ4Frame.GetFrameInfo(LZ4Frame.Compress(src, options));
        // 300 KB input : the block size is reduced to the smallest one holding it (LZ4F_optimalBSID())
        Assert.Equal(new LZ4FrameInfo(19, LZ4FrameBlockSize.Max1MB, true, true, true, (ulong)src.Length, 42), info);

        LZ4FrameInfo small = LZ4Frame.GetFrameInfo(LZ4Frame.Compress(new byte[10]));
        Assert.Equal(new LZ4FrameInfo(7, LZ4FrameBlockSize.Max64KB, true, false, false, null, 0), small);

        Assert.Throws<InvalidDataException>(() => LZ4Frame.GetFrameInfo([1, 2, 3, 4, 5, 6, 7, 8]));
    }

    [Fact]
    public void XxHash32_KnownValues()
    {
        Assert.Equal(0x02CC5D05U, XxHash32.HashToUInt32([], 0));
        // header checksum of a default frame : XXH32(FLG BD) >> 8, as written by native
        byte[] frame = LZ4Native.CompressFrameToArray([], LZ4FrameOptions.Default);
        Assert.Equal(frame[6], (byte)(XxHash32.HashToUInt32(frame.AsSpan(4, 2), 0) >> 8));
        Assert.Equal(0x184D2204U, BinaryPrimitives.ReadUInt32LittleEndian(frame));
    }
}
