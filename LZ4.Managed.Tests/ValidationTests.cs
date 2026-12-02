using LZ4.Managed.Reference;
using NativeCompressions;
using NativeCompressions.Interop;
using Xunit;
using Xunit.Abstractions;

namespace LZ4.Managed.Tests;

/// <summary>
/// Validates the managed port against the native reference implementation (lz4 from the NativeCompressions.LZ4 package :
/// its public API where it has the operation, its raw bindings LZ4NativeMethods otherwise) :
/// compressed output must be byte-identical, and decompression must return the same results on valid and corrupted input.
/// </summary>
public unsafe class ValidationTests(ITestOutputHelper output)
{
    private const int Guard = 128;
    private const byte GuardByte = 0xA5;

    // ------------------------------------------------------------------ data sets

    private static readonly Lazy<byte[]> s_sources = new(TestData.Lz4Sources);
    private static readonly Lazy<byte[]> s_corelib = new(TestData.CoreLib);

    /// <summary>Sizes around the internal limits : MFLIMIT (12), LZ4_minLength (13), 64 KB + 11 (byU16 / byU32 switch).</summary>
    private static readonly int[] s_sizes =
        [0, 1, 5, 11, 12, 13, 14, 15, 16, 17, 20, 31, 32, 33, 63, 64, 65, 100, 255, 256, 1000, 4096,
         65535, 65536, 65545, 65546, 65547, 65548, 70000, 131072, 200_000, 1 << 20];

    public static IEnumerable<object[]> DataSets()
    {
        foreach (var kind in new[] { "random", "compressible", "lowcompressible", "repetitive", "text", "zeros" })
        {
            yield return [kind];
        }

        yield return ["lz4sources"];
        yield return ["corelib"];
    }

    private static byte[] Generate(string kind, int size, int seed) => kind switch
    {
        "random" => TestData.Random(size, seed),
        "compressible" => TestData.Compressible(size, seed, 0.6),
        "lowcompressible" => TestData.Compressible(size, seed, 0.15, 250),
        "repetitive" => TestData.Repetitive(size, seed),
        "text" => TestData.Text(size, seed),
        "zeros" => TestData.Zeros(size),
        "lz4sources" => Slice(s_sources.Value, size, seed),
        "corelib" => Slice(s_corelib.Value, size, seed),
        _ => throw new ArgumentException(kind),
    };

    private static byte[] Slice(byte[] data, int size, int seed)
    {
        if (size >= data.Length)
        {
            return data;
        }

        int start = new Random(seed).Next(data.Length - size);
        return data.AsSpan(start, size).ToArray();
    }

    private static IEnumerable<byte[]> Samples(string kind, int maxSize = int.MaxValue)
    {
        foreach (int size in s_sizes.Where(s => s <= maxSize))
        {
            yield return Generate(kind, size, size * 31 + kind.Length);
        }

        if (kind is "lz4sources" or "corelib")
        {
            byte[] full = kind == "lz4sources" ? s_sources.Value : s_corelib.Value;
            if (full.Length <= maxSize)
            {
                yield return full;
            }
        }
    }

    // ------------------------------------------------------------------ helpers

    private static byte[] NewGuardedBuffer(int capacity)
    {
        var b = new byte[capacity + Guard];
        b.AsSpan().Fill(GuardByte);
        return b;
    }

    private static void AssertGuard(byte[] buffer, int capacity, string what)
    {
        for (int i = capacity; i < buffer.Length; i++)
        {
            Assert.True(buffer[i] == GuardByte, $"{what} : write beyond capacity at +{i - capacity}");
        }
    }

    // ------------------------------------------------------------------ native operations the public API of NativeCompressions lacks

    /// <summary>LZ4_compress_fast() at any acceleration (NativeCompressions.LZ4.Block.Compress() has acceleration 1 only).</summary>
    private static int NativeCompressFast(ReadOnlySpan<byte> src, Span<byte> dst, int acceleration)
    {
        fixed (byte* s = src)
        fixed (byte* d = dst)
        {
            return LZ4NativeMethods.LZ4_compress_fast(s, d, src.Length, dst.Length, acceleration);
        }
    }

    /// <summary>LZ4_compress_HC() (no block HC in the public API).</summary>
    private static int NativeCompressHC(ReadOnlySpan<byte> src, Span<byte> dst, int level)
    {
        fixed (byte* s = src)
        fixed (byte* d = dst)
        {
            return LZ4NativeMethods.LZ4_compress_HC(s, d, src.Length, dst.Length, level);
        }
    }

    /// <summary>LZ4_decompress_safe() : its return code (negative on error), where NativeCompressions.LZ4.Block.Decompress() throws.</summary>
    private static int NativeDecompress(ReadOnlySpan<byte> src, Span<byte> dst)
    {
        fixed (byte* s = src)
        fixed (byte* d = dst)
        {
            return LZ4NativeMethods.LZ4_decompress_safe(s, d, src.Length, dst.Length);
        }
    }

    /// <summary>
    /// LZ4_compress_HC() with favorDecSpeed. LZ4_favorDecompressionSpeed() is not exported by the package's library :
    /// the flag is set in the state of a fresh stream, whose first LZ4_compress_HC_continue() compresses without
    /// dictionary, as LZ4_compress_HC_extStateHC_fastReset() would.
    /// </summary>
    private static int NativeCompressHCFavorDecSpeed(ReadOnlySpan<byte> src, Span<byte> dst, int level)
    {
        LZ4_streamHC_u* stream = LZ4NativeMethods.LZ4_createStreamHC();
        try
        {
            LZ4NativeMethods.LZ4_resetStreamHC_fast(stream, level);
            stream->internal_donotuse.favorDecSpeed = 1;
            fixed (byte* s = src)
            fixed (byte* d = dst)
            {
                return LZ4NativeMethods.LZ4_compress_HC_continue(stream, s, d, src.Length, dst.Length);
            }
        }
        finally
        {
            LZ4NativeMethods.LZ4_freeStreamHC(stream);
        }
    }

    /// <summary>The benchmarks' native HC baseline : LZ4_compress_HC_extStateHC() on a state allocated once.</summary>
    private static int NativeCompressHCReusedState(ReadOnlySpan<byte> src, Span<byte> dst, int level)
    {
        void* state = System.Runtime.InteropServices.NativeMemory.AlignedAlloc((nuint)LZ4NativeMethods.LZ4_sizeofStateHC(), 64);
        try
        {
            fixed (byte* s = src)
            fixed (byte* d = dst)
            {
                // twice on the same state : the second call must not depend on the first
                LZ4NativeMethods.LZ4_compress_HC_extStateHC(state, s, d, src.Length, dst.Length, level);
                return LZ4NativeMethods.LZ4_compress_HC_extStateHC(state, s, d, src.Length, dst.Length, level);
            }
        }
        finally
        {
            System.Runtime.InteropServices.NativeMemory.AlignedFree(state);
        }
    }

    private static void AssertRoundTrip(byte[] src, ReadOnlySpan<byte> compressed)
    {
        var decoded = NewGuardedBuffer(src.Length);
        int r = LZ4Codec.Decompress(compressed, decoded.AsSpan(0, src.Length));
        Assert.Equal(src.Length, r);
        Assert.True(src.AsSpan().SequenceEqual(decoded.AsSpan(0, src.Length)), "round trip mismatch");
        AssertGuard(decoded, src.Length, "decompress");

        // native decoder agrees
        var decodedN = new byte[src.Length];
        Assert.Equal(src.Length, NativeCompressions.LZ4.Block.Decompress(compressed, decodedN, null!));
        Assert.True(src.AsSpan().SequenceEqual(decodedN), "native round trip mismatch");
    }

    // ------------------------------------------------------------------ fast compression

    [Fact]
    public void NativeLibraryIsLoaded()
    {
        output.WriteLine($"native lz4 version : {NativeCompressions.LZ4.Version}");
        Assert.True(NativeCompressions.LZ4.VersionNumber >= 11000);
        foreach (int s in new[] { -1, 0, 1, 1000, LZ4Codec.MaxInputSize, LZ4Codec.MaxInputSize + 1, int.MaxValue })
        {
            Assert.Equal(LZ4NativeMethods.LZ4_compressBound(s), LZ4Codec.CompressBound(s));   // the public API throws out of range
        }
    }

    [Theory]
    [MemberData(nameof(DataSets))]
    public void Compress_IsIdenticalToNative(string kind)
    {
        int[] accelerations = [1, 2, 3, 8, 17, 100, 65537, 1 << 20, 0, -3];
        int count = 0;
        foreach (var src in Samples(kind))
        {
            int bound = LZ4Codec.CompressBound(src.Length);
            foreach (int accel in accelerations)
            {
                if (src.Length > 300_000 && accel is not (1 or 8))
                {
                    continue;
                }

                var expected = new byte[bound];
                int expectedSize = NativeCompressFast(src, expected, accel);

                var actual = NewGuardedBuffer(bound);
                int actualSize = LZ4Codec.Compress(src, actual.AsSpan(0, bound), accel);

                Assert.True(expectedSize > 0);
                Assert.Equal(expectedSize, actualSize);
                Assert.True(expected.AsSpan(0, expectedSize).SequenceEqual(actual.AsSpan(0, actualSize)),
                    $"{kind} size={src.Length} accel={accel} : compressed output differs");
                AssertGuard(actual, bound, "compress");
                AssertRoundTrip(src, actual.AsSpan(0, actualSize));
                count++;
            }
        }
        output.WriteLine($"{count} cases");
    }

    [Theory]
    [MemberData(nameof(DataSets))]
    public void Compress_LimitedOutput_IsIdenticalToNative(string kind)
    {
        foreach (var src in Samples(kind, 300_000))
        {
            int bound = LZ4Codec.CompressBound(src.Length);
            var full = new byte[bound];
            int fullSize = NativeCompressions.LZ4.Block.Compress(src, full);

            var capacities = new SortedSet<int> { 0, 1, 2, fullSize - 1, fullSize, fullSize + 1, fullSize / 2, bound - 1 };
            foreach (int cap in capacities.Where(c => c >= 0 && c < bound))
            {
                var expected = new byte[cap];
                int expectedSize = NativeCompressions.LZ4.Block.Compress(src, expected);

                var actual = NewGuardedBuffer(cap);
                int actualSize = LZ4Codec.Compress(src, actual.AsSpan(0, cap), 1);

                Assert.Equal(expectedSize, actualSize);
                AssertGuard(actual, cap, $"compress limited cap={cap}");
                if (actualSize > 0)
                {
                    Assert.True(expected.AsSpan(0, expectedSize).SequenceEqual(actual.AsSpan(0, actualSize)));
                    AssertRoundTrip(src, actual.AsSpan(0, actualSize));
                }
            }
        }
    }

    // ------------------------------------------------------------------ high compression

    public static IEnumerable<object[]> HCLevels()
    {
        foreach (int level in new[] { -1, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13 })
        {
            yield return [level];
        }
    }

    [Theory]
    [MemberData(nameof(HCLevels))]
    public void CompressHC_IsIdenticalToNative(int level)
    {
        int maxSize = level >= 12 ? 200_000 : level >= 10 ? 1 << 20 : int.MaxValue;
        int count = 0;
        foreach (var dataSet in DataSets())
        {
            string kind = (string)dataSet[0];
            foreach (var src in Samples(kind, maxSize))
            {
                int bound = LZ4Codec.CompressBound(src.Length);
                var expected = new byte[bound];
                int expectedSize = NativeCompressHC(src, expected, level);

                var actual = NewGuardedBuffer(bound);
                int actualSize = LZ4Codec.CompressHC(src, actual.AsSpan(0, bound), level);

                Assert.True(expectedSize > 0);
                Assert.Equal(expectedSize, actualSize);
                Assert.True(expected.AsSpan(0, expectedSize).SequenceEqual(actual.AsSpan(0, actualSize)),
                    $"{kind} size={src.Length} level={level} : compressed output differs");
                AssertGuard(actual, bound, "compressHC");
                AssertRoundTrip(src, actual.AsSpan(0, actualSize));
                count++;
            }
        }
        output.WriteLine($"{count} cases");
    }

    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    public void CompressHC_FavorDecompressionSpeed_IsIdenticalToNative(int level)
    {
        foreach (var dataSet in DataSets())
        {
            string kind = (string)dataSet[0];
            foreach (var src in Samples(kind, level == 12 ? 131072 : 1 << 20))
            {
                int bound = LZ4Codec.CompressBound(src.Length);
                var expected = new byte[bound];
                int expectedSize = NativeCompressHCFavorDecSpeed(src, expected, level);
                var actual = new byte[bound];
                int actualSize = LZ4Codec.CompressHC(src, actual, level, favorDecompressionSpeed: true);

                Assert.Equal(expectedSize, actualSize);
                Assert.True(expected.AsSpan(0, expectedSize).SequenceEqual(actual.AsSpan(0, actualSize)),
                    $"{kind} size={src.Length} level={level} favorDecSpeed : compressed output differs");
                AssertRoundTrip(src, actual.AsSpan(0, actualSize));
            }
        }
    }

    /// <summary>
    /// Single-shot HC calls reuse the tables of the thread's workspace without clearing them (levels 3 to 12) : consecutive
    /// calls, mixing levels (lz4mid, hash chain, optimal parser), sizes, frames on the same workspace, and start indexes high
    /// or at the reuse limit, must each give the output of a fresh native state.
    /// </summary>
    [Fact]
    public void CompressHC_ConsecutiveCallsReusingTables_AreIdenticalToNative()
    {
        byte[][] inputs =
        [
            TestData.Text(70_000, 1), TestData.Compressible(100, 2, 0.6), TestData.Text(4096, 3), TestData.Compressible(300_000, 4, 0.6),
            TestData.Text(13, 5), TestData.Text(65_547, 6), TestData.Compressible(65_536, 7, 0.9), TestData.Zeros(200_000),
        ];
        int[] levels = [9, 2, 12, 4, 9, 10, 3, 9, 11, 6];
        uint[] startIndexes = [0, 1u << 30, LZ4.Managed.Internal.LZ4HC.SingleShotReuseLimit - 100_000, LZ4.Managed.Internal.LZ4HC.SingleShotReuseLimit - 10];
        int calls = 0;
        foreach (uint startIndex in startIndexes)
        {
            if (startIndex != 0)
            {
                LZ4.Managed.Internal.LZ4HC.SingleShotNextIndex = startIndex;
            }

            for (int i = 0; i < 30; i++)
            {
                byte[] src = inputs[(i * 5 + (int)(startIndex % 7)) % inputs.Length];
                int level = levels[(i * 3 + 1) % levels.Length];
                if (i % 11 == 10)
                {
                    // a frame on the thread's workspace in between : its indexes fill the same tables
                    byte[] frame = LZ4Frame.Compress(src, new LZ4FrameOptions { CompressionLevel = level });
                    Assert.True(src.AsSpan().SequenceEqual(LZ4Frame.Decompress(frame)));
                }

                int bound = LZ4Codec.CompressBound(src.Length);
                var expected = new byte[bound];
                int expectedSize = NativeCompressHC(src, expected, level);
                var actual = new byte[bound];
                int actualSize = LZ4Codec.CompressHC(src, actual, level);
                Assert.True(expectedSize == actualSize && expected.AsSpan(0, expectedSize).SequenceEqual(actual.AsSpan(0, actualSize)),
                    $"start={startIndex} call={i} level={level} size={src.Length} : native {expectedSize}, managed {actualSize}");
                calls++;
            }
        }

        output.WriteLine($"{calls} calls");
    }

    /// <summary>The benchmark's native baseline (reused extended state) must produce the same output as LZ4_compress_HC().</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(9)]
    [InlineData(12)]
    public void NativeReusedHCState_IsIdenticalToNativeCompressHC(int level)
    {
        foreach (var src in Samples("lz4sources", 200_000).Concat(Samples("compressible", 200_000)))
        {
            int bound = LZ4Codec.CompressBound(src.Length);
            var a = new byte[bound];
            var b = new byte[bound];
            int sa = NativeCompressHC(src, a, level);
            int sb = NativeCompressHCReusedState(src, b, level);
            Assert.Equal(sa, sb);
            Assert.True(a.AsSpan(0, sa).SequenceEqual(b.AsSpan(0, sb)));
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(12)]
    public void CompressHC_LimitedOutput_IsIdenticalToNative(int level)
    {
        foreach (var dataSet in DataSets())
        {
            string kind = (string)dataSet[0];
            foreach (var src in Samples(kind, 131072))
            {
                int bound = LZ4Codec.CompressBound(src.Length);
                var full = new byte[bound];
                int fullSize = NativeCompressHC(src, full, level);
                var capacities = new SortedSet<int> { 0, 1, 2, fullSize - 1, fullSize, fullSize + 1, fullSize / 2, bound - 1 };
                foreach (int cap in capacities.Where(c => c >= 0 && c < bound))
                {
                    var expected = new byte[cap];
                    int expectedSize = NativeCompressHC(src, expected, level);
                    var actual = NewGuardedBuffer(cap);
                    int actualSize = LZ4Codec.CompressHC(src, actual.AsSpan(0, cap), level);

                    Assert.Equal(expectedSize, actualSize);
                    AssertGuard(actual, cap, $"compressHC limited cap={cap}");
                    if (actualSize > 0)
                    {
                        Assert.True(expected.AsSpan(0, expectedSize).SequenceEqual(actual.AsSpan(0, actualSize)));
                    }
                }
            }
        }
    }

    // ------------------------------------------------------------------ decompression

    /// <summary>Decodes with both implementations, into guarded buffers pre-filled identically, and compares everything.</summary>
    private static void AssertSameDecode(byte[] compressed, int capacity, string what)
    {
        var expected = NewGuardedBuffer(capacity);
        var actual = NewGuardedBuffer(capacity);
        int expectedR = NativeDecompress(compressed, expected.AsSpan(0, capacity));   // its return code : the public API throws
        int actualR = LZ4Codec.Decompress(compressed, actual.AsSpan(0, capacity));
        Assert.True(expectedR == actualR, $"{what} : native returned {expectedR}, managed {actualR}");
        AssertGuard(actual, capacity, what);
        if (actualR >= 0)
        {
            Assert.True(expected.AsSpan(0, actualR).SequenceEqual(actual.AsSpan(0, actualR)), $"{what} : decoded data differs");
        }
    }

    [Theory]
    [MemberData(nameof(DataSets))]
    public void Decompress_ValidInput_MatchesNative_ForAnyCapacity(string kind)
    {
        foreach (var src in Samples(kind, 300_000))
        {
            foreach (bool hc in new[] { false, true })
            {
                byte[] compressed = new byte[LZ4Codec.CompressBound(src.Length)];
                int cSize = hc ? NativeCompressHC(src, compressed, 9) : NativeCompressions.LZ4.Block.Compress(src, compressed);
                compressed = compressed.AsSpan(0, cSize).ToArray();

                var capacities = new SortedSet<int> { 0, 1, src.Length - 1, src.Length, src.Length + 1, src.Length + 100, src.Length / 2, src.Length - 13, src.Length - 64 };
                foreach (int cap in capacities.Where(c => c >= 0))
                {
                    AssertSameDecode(compressed, cap, $"{kind} size={src.Length} hc={hc} cap={cap}");
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(DataSets))]
    public void Decompress_CorruptedInput_MatchesNative(string kind)
    {
        var rng = new Random(kind.GetHashCode() & 0x7FFF);
        int cases = 0;
        foreach (var src in Samples(kind, 70000))
        {
            if (src.Length == 0)
            {
                continue;
            }

            byte[] compressed = new byte[LZ4Codec.CompressBound(src.Length)];
            int cSize = NativeCompressions.LZ4.Block.Compress(src, compressed);
            compressed = compressed.AsSpan(0, cSize).ToArray();

            for (int iter = 0; iter < 60; iter++)
            {
                byte[] corrupted;
                switch (iter % 4)
                {
                    case 0: // bit flips
                        corrupted = (byte[])compressed.Clone();
                        for (int k = 0, n = 1 + rng.Next(3); k < n; k++)
                        {
                            corrupted[rng.Next(corrupted.Length)] ^= (byte)(1 << rng.Next(8));
                        }

                        break;
                    case 1: // random byte overwrite
                        corrupted = (byte[])compressed.Clone();
                        corrupted[rng.Next(corrupted.Length)] = (byte)rng.Next(256);
                        break;
                    case 2: // truncation
                        corrupted = compressed.AsSpan(0, rng.Next(compressed.Length)).ToArray();
                        break;
                    default: // trailing garbage
                        corrupted = [.. compressed, .. TestData.Random(1 + rng.Next(40), iter)];
                        break;
                }
                AssertSameDecode(corrupted, src.Length, $"{kind} size={src.Length} iter={iter}");
                AssertSameDecode(corrupted, src.Length + 64, $"{kind} size={src.Length} iter={iter} cap+64");
                cases++;
            }
        }
        output.WriteLine($"{cases} corrupted inputs");
    }

    [Fact]
    public void Decompress_RandomGarbage_MatchesNative()
    {
        var rng = new Random(1234);
        for (int i = 0; i < 20000; i++)
        {
            int len = rng.Next(i % 10 == 0 ? 2000 : 64);
            byte[] garbage = TestData.Random(len, i);
            // bias towards structurally plausible tokens sometimes
            if (i % 3 == 0)
            {
                for (int k = 0; k < garbage.Length; k += 1 + rng.Next(8))
                {
                    garbage[k] &= 0x3F;
                }
            }

            int cap = rng.Next(i % 7 == 0 ? 70000 : 300);
            AssertSameDecode(garbage, cap, $"garbage #{i} len={len} cap={cap}");
        }
    }

    [Fact]
    public void Decompress_HandCraftedEdgeCases_MatchNative()
    {
        byte[][] blocks =
        [
            [],
            [0x00],                                   // empty block
            [0x10, 0x41],                             // 1 literal
            [0xF0],                                   // long literal length, missing extension
            [0xF0, 0xFF],                             // extension never ends
            [0x1F, 0x41, 0x01, 0x00, 0xFF, 0xFF, 0x10, 0x00, 0x50, 1, 2, 3, 4, 5],   // offset-1 long match then last literals
            [0x14, 0x41, 0x00, 0x00, 0x50, 1, 2, 3, 4, 5],   // offset 0 (invalid)
            [0x14, 0x41, 0x02, 0x00, 0x50, 1, 2, 3, 4, 5],   // offset beyond start
            [0x40, 1, 2, 3, 4, 0x01, 0x00],           // match too close to the end
        ];
        foreach (var block in blocks)
        {
            foreach (int cap in new[] { 0, 1, 5, 10, 20, 100, 1000, 70000 })
            {
                AssertSameDecode(block, cap, $"block [{Convert.ToHexString(block)}] cap={cap}");
            }
        }
    }

    // ------------------------------------------------------------------ randomized differential test

    [Fact]
    public void RandomizedDifferential()
    {
        var rng = new Random(20261127);
        for (int i = 0; i < 3000; i++)
        {
            int size = rng.Next(4) switch
            {
                0 => rng.Next(64),
                1 => rng.Next(4096),
                2 => rng.Next(70000),
                _ => rng.Next(300_000)
            };
            byte[] src = rng.Next(5) switch
            {
                0 => TestData.Random(size, i),
                1 => TestData.Repetitive(size, i),
                2 => TestData.Text(size, i),
                _ => TestData.Compressible(size, i, rng.NextDouble(), 1 + rng.Next(255)),
            };
            int bound = LZ4Codec.CompressBound(size);
            bool limited = rng.Next(4) == 0;
            int cap = limited ? rng.Next(bound) : bound;

            int mode = rng.Next(3);
            int param = mode == 0 ? 1 + rng.Next(rng.Next(2) == 0 ? 10 : 70000) : rng.Next(size > 70000 ? 10 : 13);
            var expected = new byte[cap];
            var actual = new byte[cap];
            int e, a;
            if (mode == 0)
            {
                e = NativeCompressFast(src, expected, param);
                a = LZ4Codec.Compress(src, actual, param);
            }
            else
            {
                e = NativeCompressHC(src, expected, param);
                a = LZ4Codec.CompressHC(src, actual, param);
            }

            Assert.True(e == a, $"#{i} mode={mode} param={param} size={size} cap={cap} : native {e}, managed {a}");
            if (a > 0)
            {
                Assert.True(expected.AsSpan(0, e).SequenceEqual(actual.AsSpan(0, a)), $"#{i} : output differs");
                AssertRoundTrip(src, actual.AsSpan(0, a));
            }
        }
    }
}
