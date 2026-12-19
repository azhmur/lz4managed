using System.Security.Cryptography;
using System.Text;
using LZ4.Managed.Internal;
using Xunit;

namespace LZ4.Managed.Tests;

public class FastCoverTests
{
    [Fact]
    public void Train_RejectsCorpusShorterThanAMatch()
    {
        ReadOnlyMemory<byte>[] samples = ["abc"u8.ToArray(), "defg"u8.ToArray()];

        Assert.Throws<ArgumentException>("samples", () => FastCover.Train(samples, 64));
    }

    [Fact]
    public void Train_CountsMatchesWithinEachSample()
    {
        ReadOnlyMemory<byte>[] samples = ["abcdefg"u8.ToArray(), "hijklmn"u8.ToArray()];

        Assert.True(FastCover.Train(samples, 64).Content.IsEmpty);
    }

    [Theory]
    [InlineData(8, "frequent")]
    [InlineData(15, "arewordfrequent")]
    [InlineData(16, "rarewordfrequent")]
    [InlineData(64, "rarewordfrequent")]
    public void Train_PrioritizesFrequentMatchesAndClipsTheLastSegment(int maxSize, string expected)
    {
        byte[] frequent = "frequent"u8.ToArray();
        ReadOnlyMemory<byte>[] samples = ["rareword"u8.ToArray(), frequent, "short"u8.ToArray(), frequent];

        LZ4Dictionary dictionary = FastCover.Train(samples, maxSize);

        Assert.Equal(Encoding.ASCII.GetBytes(expected), dictionary.Content.ToArray());
    }

    [Fact]
    public void Train_CanSelectSegmentsAcrossSampleBoundaries()
    {
        ReadOnlyMemory<byte>[] samples = ["ABCDEFGH"u8.ToArray(), "IJKLMNOP"u8.ToArray()];

        LZ4Dictionary dictionary = FastCover.Train(samples, 64);

        Assert.Equal("ABCDEFGHIJKLMNOP"u8.ToArray(), dictionary.Content.ToArray());
    }

    [Fact]
    public void Train_UsesCustomMatchAndSegmentLengths()
    {
        ReadOnlyMemory<byte>[] samples = ["ABCDEF"u8.ToArray(), "GHIJKL"u8.ToArray()];

        LZ4Dictionary dictionary = FastCover.Train(samples, 64, matchLength: 6, segmentLength: 6);

        Assert.Equal("GHIJKLABCDEF"u8.ToArray(), dictionary.Content.ToArray());
    }

    [Fact]
    public void Train_UsesCustomHashBits()
    {
        ReadOnlyMemory<byte>[] samples = ["ABCDEFGH"u8.ToArray(), "IJKLMNOP"u8.ToArray()];

        // Both matches land in the same bucket with a one-bit hash.
        LZ4Dictionary dictionary = FastCover.Train(samples, 16, segmentLength: 8, hashBits: 1);

        Assert.Equal("ABCDEFGH"u8.ToArray(), dictionary.Content.ToArray());
    }

    [Fact]
    public void Train_UsesCustomEmptyEpochLimit()
    {
        ReadOnlyMemory<byte> shortSample = "AAAAAAA"u8.ToArray();
        ReadOnlyMemory<byte>[] samples = [
            .. Enumerable.Repeat(shortSample, 13),
            "BCDEFGHI"u8.ToArray(),
            .. Enumerable.Repeat(shortSample, 12),
        ];

        Assert.Empty(FastCover.Train(samples, 16, segmentLength: 8, maxEmptyEpochs: 1).Content.ToArray());
        Assert.Equal("BCDEFGHI"u8.ToArray(), FastCover.Train(samples, 16, segmentLength: 8).Content.ToArray());
    }

    // Expected hashes come from Zstd 1.5.6's FASTCOVER_buildDictionary before ZDICT_finalizeDictionary.
    [Theory]
    [InlineData(8, 4096, 402, "C20C76DDD3B9F4F9300C4520B2673022F98EC5F8E7DF71097B2237A776985AE2")]
    [InlineData(125, 4096, 4096, "6B22A69FEBCE9E2E401D47EE36DD49B3606DB293E4A290F91727A1D5B77BB678")]
    [InlineData(700, 4096, 4096, "DFFF3CDB512998CCA8B1B265857703FA124938A0AB85577095B581DEC7A85A51")]
    [InlineData(700, 16384, 16377, "EE6BFC9E444DD075718036F724CF7A302F05661CF22A90FD2A4168952A89A624")]
    public void Train_MatchesNativeRawDictionary(int sampleCount, int maxSize, int expectedSize, string expectedHash)
    {
        string[] cities = ["Bath", "York", "Leeds", "Bristol"];
        var samples = new ReadOnlyMemory<byte>[sampleCount];
        for (int i = 0; i < samples.Length; i++)
        {
            string city = cities[i % cities.Length];
            int reading = i * 7919 % 1000;
            string active = i % 3 == 0 ? "true" : "false";
            string json = FormattableString.Invariant(
                $"{{\"id\":{i},\"city\":\"{city}\",\"reading\":{reading},\"active\":{active}}}");
            samples[i] = Encoding.UTF8.GetBytes(json);
        }

        LZ4Dictionary dictionary = FastCover.Train(samples, maxSize);

        Assert.Equal(expectedSize, dictionary.Content.Length);
        Assert.Equal(expectedHash, Convert.ToHexString(SHA256.HashData(dictionary.Content.Span)));
    }

    [Fact]
    public void Train_ProducesDictionaryThatImprovesCompression()
    {
        byte[] sample = "the quick brown fox jumps over the lazy dog"u8.ToArray();
        LZ4Dictionary dictionary = FastCover.Train([sample], sample.Length);
        byte[] input = "the quick brown fox jumps over the lazy dog!"u8.ToArray();
        var compressed = new byte[LZ4Codec.CompressBound(input.Length)];
        var decoded = new byte[input.Length];

        int sizeWithoutDictionary = LZ4Codec.Compress(input, compressed);
        int sizeWithDictionary = LZ4Codec.Compress(input, compressed, dictionary);

        Assert.InRange(sizeWithDictionary, 1, sizeWithoutDictionary - 1);

        int decodedSize = LZ4Codec.Decompress(compressed.AsSpan(0, sizeWithDictionary), decoded, dictionary.Content.Span);
        Assert.Equal(input.Length, decodedSize);
        Assert.Equal(input, decoded);
    }

    [Fact]
    public void PublicTrain_IsFastCover()
    {
        byte[] frequent = "frequent"u8.ToArray();
        ReadOnlyMemory<byte>[] samples = ["rareword"u8.ToArray(), frequent, "short"u8.ToArray(), frequent];

        Assert.Equal(FastCover.Train(samples, 15).Content.ToArray(), LZ4Dictionary.Train(samples, 15).Content.ToArray());
        Assert.Equal(FastCover.Train(samples, 64, 6, 6).Content.ToArray(),
            LZ4Dictionary.Train(samples, 64, matchLength: 6, segmentLength: 6).Content.ToArray());
        Assert.Throws<ArgumentException>("samples", () => LZ4Dictionary.Train(["abc"u8.ToArray()]));
    }
}
