using System.Buffers;
using LZ4.Managed.Reference;
using NativeCompressions.Interop;
using Xunit;
using Xunit.Abstractions;

namespace LZ4.Managed.Tests;

/// <summary>
/// Validates dictionaries against the native implementation : blocks (LZ4_decompress_safe_usingDict()) and frames
/// (LZ4F_compressFrame_usingCDict(), LZ4F_decompress_usingDict()) decode the same in every managed path.
/// </summary>
public unsafe class DictionaryTests(ITestOutputHelper output)
{
    // ------------------------------------------------------------------ native block operations the public API of NativeCompressions lacks

    /// <summary>A block compressed with a dictionary : LZ4_loadDictSlow() then LZ4_compress_fast_continue().</summary>
    private static int NativeCompressFastUsingDict(ReadOnlySpan<byte> src, Span<byte> dst, ReadOnlySpan<byte> dict, int acceleration)
    {
        LZ4_stream_u* stream = LZ4NativeMethods.LZ4_createStream();
        try
        {
            fixed (byte* k = dict)
            fixed (byte* s = src)
            fixed (byte* d = dst)
            {
                LZ4NativeMethods.LZ4_loadDictSlow(stream, k, dict.Length);
                return LZ4NativeMethods.LZ4_compress_fast_continue(stream, s, d, src.Length, dst.Length, acceleration);
            }
        }
        finally
        {
            LZ4NativeMethods.LZ4_freeStream(stream);
        }
    }

    /// <summary>
    /// A block compressed with a dictionary at an HC level : LZ4_loadDictHC() then LZ4_compress_HC_continue().
    /// The level is set by LZ4_resetStreamHC_fast() on the fresh stream (LZ4_setCompressionLevel() is not exported).
    /// </summary>
    private static int NativeCompressHCUsingDict(ReadOnlySpan<byte> src, Span<byte> dst, ReadOnlySpan<byte> dict, int level)
    {
        LZ4_streamHC_u* stream = LZ4NativeMethods.LZ4_createStreamHC();
        try
        {
            fixed (byte* k = dict)
            fixed (byte* s = src)
            fixed (byte* d = dst)
            {
                LZ4NativeMethods.LZ4_resetStreamHC_fast(stream, level);
                LZ4NativeMethods.LZ4_loadDictHC(stream, k, dict.Length);
                return LZ4NativeMethods.LZ4_compress_HC_continue(stream, s, d, src.Length, dst.Length);
            }
        }
        finally
        {
            LZ4NativeMethods.LZ4_freeStreamHC(stream);
        }
    }

    /// <summary>LZ4_decompress_safe_usingDict() : its return code (negative on error), where NativeCompressions.LZ4.Block.Decompress() throws.</summary>
    private static int NativeDecompressUsingDict(ReadOnlySpan<byte> src, Span<byte> dst, ReadOnlySpan<byte> dict)
    {
        fixed (byte* s = src)
        fixed (byte* d = dst)
        fixed (byte* k = dict)
        {
            return LZ4NativeMethods.LZ4_decompress_safe_usingDict(s, d, src.Length, dst.Length, k, dict.Length);
        }
    }

    /// <summary>Dictionaries : tiny, small, partial, exactly 64 KB, larger than 64 KB (only the end is used).</summary>
    public static IEnumerable<byte[]> Dictionaries()
    {
        foreach (int size in new[] { 1, 4, 100, 5000, 40_000, 65536, 100_000 })
        {
            yield return TestData.Text(size, 1000 + size);
        }
    }

    /// <summary>Data resembling the dictionaries (text of the same generator), and unrelated data.</summary>
    private static IEnumerable<byte[]> Samples(int maxSize)
    {
        foreach (int size in new[] { 0, 1, 13, 100, 1000, 2047, 2048, 4096, 4097, 20_000, 65536, 70_000, 300_000 }.Where(s => s <= maxSize))
        {
            yield return TestData.Text(size, 1000 + 40_000);   // starts as the 40 KB dictionary
            yield return TestData.Text(size, size);
            if (size <= 70_000)
            {
                yield return TestData.Compressible(size, size, 0.6);
                yield return TestData.Random(size, size);
            }
        }
    }

    // ------------------------------------------------------------------ blocks

    [Fact]
    public void Block_Decompress_MatchesNative()
    {
        var rng = new Random(1);
        int cases = 0;
        foreach (byte[] dict in Dictionaries())
        {
            foreach (byte[] src in Samples(int.MaxValue))
            {
                foreach (int level in new[] { 1, 9 })
                {
                    var block = new byte[LZ4Codec.CompressBound(src.Length)];
                    int size = level < 2
                        ? NativeCompressFastUsingDict(src, block, dict, 1)
                        : NativeCompressHCUsingDict(src, block, dict, level);
                    Assert.True(size > 0);
                    block = block[..size];

                    var decoded = new byte[src.Length];
                    Assert.Equal(src.Length, LZ4Codec.Decompress(block, decoded, dict));
                    Assert.True(src.AsSpan().SequenceEqual(decoded), $"dict={dict.Length} size={src.Length} level={level}");

                    // the dictionary right before the destination : prefix mode
                    var joined = new byte[dict.Length + src.Length];
                    dict.CopyTo(joined, 0);
                    Assert.Equal(src.Length, LZ4Codec.Decompress(block, joined.AsSpan(dict.Length), joined.AsSpan(0, dict.Length)));
                    Assert.True(src.AsSpan().SequenceEqual(joined.AsSpan(dict.Length)));

                    // corrupted blocks and destinations too small : same return value and output as native
                    for (int iter = 0; iter < 6; iter++)
                    {
                        byte[] corrupted = (byte[])block.Clone();
                        if (corrupted.Length > 0 && iter < 4)
                        {
                            corrupted[rng.Next(corrupted.Length)] ^= (byte)(1 << rng.Next(8));
                        }

                        int capacity = iter == 5 ? Math.Max(0, src.Length - 1 - rng.Next(10)) : src.Length + 20;
                        var expected = new byte[capacity];
                        var actual = new byte[capacity];
                        int e = NativeDecompressUsingDict(corrupted, expected, dict);
                        int a = LZ4Codec.Decompress(corrupted, actual, dict);
                        Assert.True(e == a, $"dict={dict.Length} size={src.Length} iter={iter} : native {e}, managed {a}");
                        if (a > 0)
                        {
                            Assert.True(expected.AsSpan(0, a).SequenceEqual(actual.AsSpan(0, a)));
                        }
                    }

                    cases++;
                }
            }
        }

        output.WriteLine($"{cases} blocks");
    }

    [Fact]
    public void Block_DecompressGarbage_MatchesNative()
    {
        var rng = new Random(2);
        byte[] dict = TestData.Text(30_000, 5);
        for (int i = 0; i < 5000; i++)
        {
            byte[] garbage = TestData.Random(rng.Next(200), i);
            var expected = new byte[1000];
            var actual = new byte[1000];
            int e = NativeDecompressUsingDict(garbage, expected, dict);
            int a = LZ4Codec.Decompress(garbage, actual, dict);
            Assert.True(e == a, $"garbage #{i} : native {e}, managed {a}");
            if (a > 0)
            {
                Assert.True(expected.AsSpan(0, a).SequenceEqual(actual.AsSpan(0, a)));
            }
        }
    }

    [Fact]
    public void Block_CompressFast_IsIdenticalToNative()
    {
        int cases = 0;
        foreach (byte[] dictContent in Dictionaries())
        {
            var dict = new LZ4Dictionary(dictContent);
            foreach (byte[] src in Samples(int.MaxValue))
            {
                foreach (int acceleration in new[] { 1, 8, 1000 })
                {
                    int bound = LZ4Codec.CompressBound(src.Length);
                    var expected = new byte[bound];
                    int expectedSize = NativeCompressFastUsingDict(src, expected, dictContent, acceleration);
                    var actual = new byte[bound];
                    int actualSize = LZ4Codec.Compress(src, actual, dict, acceleration);
                    Assert.True(expectedSize == actualSize, $"dict={dictContent.Length} size={src.Length} accel={acceleration} : native {expectedSize}, managed {actualSize}");
                    Assert.True(expected.AsSpan(0, expectedSize).SequenceEqual(actual.AsSpan(0, actualSize)),
                        $"dict={dictContent.Length} size={src.Length} accel={acceleration} : block differs at {expected.AsSpan(0, expectedSize).CommonPrefixLength(actual.AsSpan(0, actualSize))}");

                    // limited output : same result
                    foreach (int capacity in new[] { expectedSize - 1, expectedSize / 2, 1 })
                    {
                        if (capacity <= 0)
                        {
                            continue;
                        }

                        var e = new byte[capacity];
                        var a = new byte[capacity];
                        int es = NativeCompressFastUsingDict(src, e, dictContent, acceleration);
                        int as_ = LZ4Codec.Compress(src, a, dict, acceleration);
                        Assert.True(es == as_ && e.AsSpan(0, es).SequenceEqual(a.AsSpan(0, as_)), $"dict={dictContent.Length} size={src.Length} cap={capacity}");
                    }

                    var decoded = new byte[src.Length];
                    Assert.Equal(src.Length, LZ4Codec.Decompress(actual.AsSpan(0, actualSize), decoded, dictContent));
                    Assert.True(src.AsSpan().SequenceEqual(decoded));
                    cases++;
                }
            }
        }

        output.WriteLine($"{cases} blocks");
    }

    /// <summary>Fast levels : linked and independent blocks, every block size, checksums, accelerations.</summary>
    public static readonly LZ4FrameOptions[] FastFrameProfiles =
    [
        LZ4FrameOptions.Default,
        new() { IndependentBlocks = true },
        new() { ContentChecksum = true, BlockChecksum = true, ContentSize = true, DictionaryId = 99 },
        new() { BlockSize = LZ4FrameBlockSize.Max256KB, CompressionLevel = -3 },
        new() { BlockSize = LZ4FrameBlockSize.Max1MB, IndependentBlocks = true, CompressionLevel = 1 },
        new() { BlockSize = LZ4FrameBlockSize.Max4MB },
    ];

    [Fact]
    public void Frame_CompressFast_IsIdenticalToNative()
    {
        var rng = new Random(6);
        int cases = 0;
        using var compressor = new LZ4FrameCompressor();
        foreach (var profile in FastFrameProfiles)
        {
            foreach (byte[] dictContent in Dictionaries())
            {
                var options = profile with { Dictionary = new LZ4Dictionary(dictContent) };
                foreach (byte[] src in Samples(int.MaxValue).Append(TestData.Text(1 << 20, 1000 + 40_000)).Append(TestData.Compressible((4 << 20) + 100, 3, 0.6)))
                {
                    byte[] expected = NativeFrames.Compress(src, profile, dictContent);
                    string what = $"{profile} dict={dictContent.Length} size={src.Length}";

                    byte[] actual = LZ4Frame.Compress(src, options);
                    Assert.True(expected.AsSpan().SequenceEqual(actual), $"{what} : frame differs at {expected.AsSpan().CommonPrefixLength(actual)} of {expected.Length} / {actual.Length}");

                    // in pieces : compressor, encoder stream
                    compressor.Reset(options, options.ContentSize ? src.Length : -1);
                    var writer = new ArrayBufferWriter<byte>();
                    for (int pos = 0; pos < src.Length;)
                    {
                        int n = Math.Min(src.Length - pos, 1 + rng.Next(100_000));
                        compressor.Compress(src.AsSpan(pos, n), writer, isFinalBlock: false);
                        pos += n;
                    }

                    compressor.Compress([], writer, isFinalBlock: true);
                    Assert.True(expected.AsSpan().SequenceEqual(writer.WrittenSpan), $"{what} : compressor frame differs");

                    // native decodes it, with the dictionary
                    var decoded = new byte[src.Length + 1];
                    Assert.Equal(src.Length, NativeFrames.Decompress(actual, decoded, out _, dictContent));
                    cases++;
                }
            }
        }

        output.WriteLine($"{cases} frames");
    }

    [Fact]
    public void Dictionary_ImprovesSmallMessages()
    {
        var dict = new LZ4Dictionary(TestData.Text(40_000, 1000 + 40_000));
        byte[] message = TestData.Text(1500, 1000 + 40_000);   // as the start of the dictionary
        foreach (bool independent in new[] { false, true })
        {
            int plain = LZ4Frame.Compress(message, new LZ4FrameOptions { IndependentBlocks = independent }).Length;
            int withDict = LZ4Frame.Compress(message, new LZ4FrameOptions { IndependentBlocks = independent, Dictionary = dict }).Length;
            output.WriteLine($"1500 B message : {plain} B without dictionary, {withDict} B with");
            Assert.True(withDict * 4 < plain, $"{withDict} B with the dictionary, {plain} B without");
        }

        var block = new byte[LZ4Codec.CompressBound(message.Length)];
        Assert.True(LZ4Codec.Compress(message, block, dict) * 4 < LZ4Codec.Compress(message, block));
    }

    [Fact]
    public void Frame_CompressHC_WithDictionary_IsNotSupportedYet()
    {
        var options = new LZ4FrameOptions { CompressionLevel = 9, Dictionary = new LZ4Dictionary(TestData.Text(1000, 1)) };
        Assert.Throws<NotSupportedException>(() => LZ4Frame.Compress(TestData.Text(5000, 2), options));
    }

    // ------------------------------------------------------------------ frames

    public static readonly LZ4FrameOptions[] FrameProfiles =
    [
        LZ4FrameOptions.Default,
        new() { IndependentBlocks = true, BlockChecksum = true },
        new() { ContentChecksum = true, ContentSize = true, DictionaryId = 0x1234 },
        new() { CompressionLevel = -4, BlockSize = LZ4FrameBlockSize.Max256KB },
        new() { CompressionLevel = 2, IndependentBlocks = true },
        new() { CompressionLevel = 9, ContentChecksum = true },
        new() { CompressionLevel = 12, BlockSize = LZ4FrameBlockSize.Max256KB, IndependentBlocks = true },
    ];

    [Fact]
    public void Frame_Decompress_EveryPath_MatchesNative()
    {
        var rng = new Random(4);
        int cases = 0;
        using var decompressor = new LZ4FrameDecompressor();
        foreach (var options in FrameProfiles)
        {
            foreach (byte[] dictContent in Dictionaries().Where((_, i) => i % 2 == 0 || options.CompressionLevel <= 2))
            {
                var dict = new LZ4Dictionary(dictContent);
                foreach (byte[] src in Samples(options.CompressionLevel >= 10 ? 70_000 : int.MaxValue))
                {
                    byte[] frame = NativeFrames.Compress(src, options, dictContent);
                    byte[] input = [.. frame, .. frame];   // each frame uses the dictionary
                    byte[] expected = [.. src, .. src];

                    var native = new byte[expected.Length];
                    Assert.Equal(expected.Length, NativeFrames.Decompress(input, native, out _, dictContent));
                    Assert.True(expected.AsSpan().SequenceEqual(native));

                    string what = $"{options} dict={dictContent.Length} size={src.Length}";
                    Assert.True(expected.AsSpan().SequenceEqual(LZ4Frame.Decompress(input, dict)), $"{what} : byte[]");

                    var span = new byte[expected.Length];
                    Assert.True(LZ4Frame.TryDecompress(input, span, dict, out int written) && written == expected.Length, $"{what} : span");
                    Assert.True(expected.AsSpan().SequenceEqual(span), $"{what} : span");

                    var writer = new ArrayBufferWriter<byte>();
                    LZ4Frame.Decompress(input, writer, dictionary: dict);
                    Assert.True(expected.AsSpan().SequenceEqual(writer.WrittenSpan), $"{what} : writer");

                    using (var stream = new LZ4FrameDecoderStream(new MemoryStream(input), dictionary: dict))
                    using (var ms = new MemoryStream())
                    {
                        stream.CopyTo(ms);
                        Assert.True(expected.AsSpan().SequenceEqual(ms.ToArray()), $"{what} : stream");
                    }

                    using (var inPieces = new LZ4FrameDecompressor(dict))
                    {
                        var (decoded, frames) = DecompressorTests.DecompressInPieces(inPieces, input, rng, 1 + rng.Next(70_000), 1 + rng.Next(70_000));
                        Assert.Equal(2, frames);
                        Assert.True(expected.AsSpan().SequenceEqual(decoded), $"{what} : decompressor");
                    }

                    cases++;
                }
            }
        }

        output.WriteLine($"{cases} frames");
    }

    [Fact]
    public void Frame_CorruptedWithDictionary_FailsAsNative()
    {
        var rng = new Random(9);
        int cases = 0;
        byte[] dictContent = TestData.Text(40_000, 1000 + 40_000);
        var dict = new LZ4Dictionary(dictContent);
        foreach (var options in FrameProfiles.Take(4))
        {
            foreach (int size in new[] { 1000, 70_000 })
            {
                byte[] frame = NativeFrames.Compress(TestData.Text(size, 1000 + 40_000), options, dictContent);
                for (int iter = 0; iter < 60; iter++)
                {
                    byte[] corrupted = (byte[])frame.Clone();
                    corrupted[rng.Next(corrupted.Length)] ^= (byte)(1 << rng.Next(8));
                    var expected = new byte[size + 64];
                    int e = NativeFrames.Decompress(corrupted, expected, out string? nativeError, dictContent);
                    var actual = new byte[size + 64];
                    int a;
                    try
                    {
                        a = LZ4Frame.TryDecompress(corrupted, actual, dict, out int n) ? n : -2;
                    }
                    catch (InvalidDataException)
                    {
                        a = -1;
                    }

                    Assert.True((e >= 0) == (a >= 0), $"{options} size={size} iter={iter} : native {e} ({nativeError}), managed {a}");
                    if (a >= 0)
                    {
                        Assert.True(expected.AsSpan(0, e).SequenceEqual(actual.AsSpan(0, a)));
                    }

                    cases++;
                }
            }
        }

        output.WriteLine($"{cases} corrupted frames");
    }
}
