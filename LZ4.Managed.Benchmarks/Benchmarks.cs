using BenchmarkDotNet.Attributes;

namespace LZ4.Managed.Benchmarks;

// Each benchmark processes a whole data set (as independent single-shot blocks), once per operation.
// Native (lz4 from the NativeCompressions.LZ4 NuGet package, see NativeLZ4) is the baseline :
// the Ratio column is managed time / native time, the MB/s column is the throughput on uncompressed data.

/// <summary>A benchmark reporting the bytes of uncompressed data processed by one operation (MB/s column).</summary>
public interface IThroughputBenchmark
{
    long ProcessedBytes { get; }
}

public abstract class CodecBenchmarkBase : IThroughputBenchmark
{
    [ParamsSource(nameof(DataSetNames))]
    public string DataSet { get; set; } = "";

    public static IEnumerable<string> DataSetNames => DataSets.Names;

    protected ArraySegment<byte>[] Blocks = [];
    protected byte[] Dst = [];

    /// <summary>Upper bound of the processed input, in bytes (0 : no limit).</summary>
    protected virtual int MaxBytes => 0;

    protected void SetupBlocks()
    {
        Blocks = DataSets.Get(DataSet).Blocks(MaxBytes);
        int maxBlock = Blocks.Max(b => b.Count);
        Dst = new byte[LZ4Codec.CompressBound(maxBlock)];
    }

    /// <summary>Bytes of uncompressed data processed by one operation (used by the MB/s column).</summary>
    public long ProcessedBytes => DataSets.Get(DataSet).Size(MaxBytes);
}

/// <summary>NativeCompressions.LZ4.Block.Compress() (acceleration 1) or LZ4_compress_fast() vs LZ4Codec.Compress().</summary>
public class CompressFast : CodecBenchmarkBase
{
    [Params(1, 8)]
    public int Acceleration { get; set; }

    [GlobalSetup]
    public void Setup() => SetupBlocks();

    [Benchmark(Baseline = true)]
    public long Native()
    {
        long total = 0;
        foreach (var b in Blocks)
        {
            total += NativeLZ4.CompressFast(b, Dst, Acceleration);
        }

        return total;
    }

    [Benchmark]
    public long Managed()
    {
        long total = 0;
        foreach (var b in Blocks)
        {
            total += LZ4Codec.Compress(b, Dst, Acceleration);
        }

        return total;
    }
}

/// <summary>
/// LZ4_compress_HC() vs LZ4Codec.CompressHC().
/// The native side reuses a state allocated once (LZ4_compress_HC_extStateHC, which initializes it per call) :
/// same output as LZ4_compress_HC(), without its per-call state allocation, i.e. the same work as the managed side.
/// Level 12 is limited to the first 2 MB of each data set, to keep run time reasonable.
/// </summary>
public class CompressHC : CodecBenchmarkBase
{
    [Params(2, 9, 12)]
    public int Level { get; set; }

    protected override int MaxBytes => Level >= 12 ? 2 << 20 : 0;

    [GlobalSetup]
    public void Setup() => SetupBlocks();

    [Benchmark(Baseline = true)]
    public long Native()
    {
        long total = 0;
        foreach (var b in Blocks)
        {
            total += NativeLZ4.CompressHC(b, Dst, Level);
        }

        return total;
    }

    [Benchmark]
    public long Managed()
    {
        long total = 0;
        foreach (var b in Blocks)
        {
            total += LZ4Codec.CompressHC(b, Dst, Level);
        }

        return total;
    }

    /// <summary>
    /// ManagedCompressions.Lz4 (a fully managed port of lz4 1.10.0), run at level 9 only (Program.cs filters the other
    /// levels) : the one HC level where its blocks are byte-identical to native lz4 1.11.1 on every data set. At levels 2
    /// and 12 its output differs (larger at level 2), so its time would not measure the same work.
    /// </summary>
    [Benchmark]
    public long ManagedCompressions()
    {
        long total = 0;
        foreach (var b in Blocks)
        {
            total += _mc!.Compress(b, Dst);
        }

        return total;
    }

    private global::ManagedCompressions.Lz4.Lz4Compressor? _mc;

    [GlobalSetup(Target = nameof(ManagedCompressions))]
    public void SetupManagedCompressions()
    {
        SetupBlocks();
        _mc = new global::ManagedCompressions.Lz4.Lz4Compressor(Level);   // its levels 2 to 12 are LZ4_compress_HC's
    }

    /// <summary>The only level <see cref="ManagedCompressions"/> runs at.</summary>
    public const int ManagedCompressionsLevel = 9;
}

/// <summary>
/// NativeCompressions.LZ4.Block.Decompress() (LZ4_decompress_safe) vs LZ4Codec.Decompress() and ManagedCompressions.Lz4, on blocks compressed by
/// the fast compressor.
/// </summary>
public class Decompress : CodecBenchmarkBase
{
    private byte[][] _compressed = [];
    private byte[] _out = [];

    [GlobalSetup]
    public void Setup()
    {
        SetupBlocks();
        _compressed = Blocks.Select(b =>
        {
            var c = new byte[LZ4Codec.CompressBound(b.Count)];
            return c[..LZ4Codec.Compress(b, c)];
        }).ToArray();
        _out = new byte[Blocks.Max(b => b.Count)];
    }

    [Benchmark(Baseline = true)]
    public long Native()
    {
        long total = 0;
        for (int i = 0; i < _compressed.Length; i++)
        {
            total += NativeLZ4.Decompress(_compressed[i], _out.AsSpan(0, Blocks[i].Count));
        }

        return total;
    }

    [Benchmark]
    public long Managed()
    {
        long total = 0;
        for (int i = 0; i < _compressed.Length; i++)
        {
            total += LZ4Codec.Decompress(_compressed[i], _out.AsSpan(0, Blocks[i].Count));
        }

        return total;
    }
    /// <summary>ManagedCompressions.Lz4's block decoder : it decodes every data set correctly.</summary>
    [Benchmark]
    public long ManagedCompressions()
    {
        long total = 0;
        for (int i = 0; i < _compressed.Length; i++)
        {
            if (!global::ManagedCompressions.Lz4.Lz4Block.TryDecompress(_compressed[i], _out.AsSpan(0, Blocks[i].Count), out int written))
            {
                throw new InvalidDataException("ManagedCompressions.Lz4 : decompression failed");
            }

            total += written;
        }

        return total;
    }
}
