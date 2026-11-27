using BenchmarkDotNet.Attributes;
using LZ4Managed.Reference;

namespace LZ4Managed.Benchmarks;

// Each benchmark processes a whole data set (as independent single-shot blocks), once per operation.
// Native (lz4native.dll, MSVC x64 /O2 /GL build of the lz4 submodule) is the baseline :
// the Ratio column is managed time / native time, the MB/s column is the throughput on uncompressed data.

public abstract class CodecBenchmarkBase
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
    public static long ProcessedBytes(Type benchmarkType, string dataSet, IReadOnlyDictionary<string, object?> parameters)
    {
        var instance = (CodecBenchmarkBase)Activator.CreateInstance(benchmarkType)!;
        foreach (var (name, value) in parameters)
        {
            benchmarkType.GetProperty(name)?.SetValue(instance, value);
        }

        return DataSets.Get(dataSet).Size(instance.MaxBytes);
    }
}

/// <summary>LZ4_compress_fast() vs LZ4Codec.Compress().</summary>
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
            total += LZ4Native.CompressFast(b, Dst, Acceleration);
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
/// The native side reuses an initialized extended state (LZ4_initStreamHC + LZ4_compress_HC_extStateHC_fastReset) :
/// same output as LZ4_compress_HC(), without its per-call allocation (LZ4HC_HEAPMODE=1), i.e. the same work as the managed side.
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
            total += LZ4Native.CompressHCReusedState(b, Dst, Level);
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
}

/// <summary>LZ4_decompress_safe() vs LZ4Codec.Decompress(), on blocks compressed by the fast compressor.</summary>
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
            return c[..LZ4Native.CompressFast(b, c, 1)];
        }).ToArray();
        _out = new byte[Blocks.Max(b => b.Count)];
    }

    [Benchmark(Baseline = true)]
    public long Native()
    {
        long total = 0;
        for (int i = 0; i < _compressed.Length; i++)
        {
            total += LZ4Native.Decompress(_compressed[i], _out.AsSpan(0, Blocks[i].Count));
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
}
