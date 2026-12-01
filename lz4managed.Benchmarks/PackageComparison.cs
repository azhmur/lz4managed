using BenchmarkDotNet.Attributes;
using ManagedCompressions.Lz4;

namespace LZ4Managed.Benchmarks;

// Block format : lz4managed and the fully managed ManagedCompressions.Lz4 package against NativeCompressions.LZ4 (baseline).
// ManagedCompressions' fast compressor (level 1) is not byte-identical to lz4's : its output is valid but slightly larger.

public abstract class PackageComparisonBase : IThroughputBenchmark
{
    [Params("corelib", "text-8MB", "lz4-sources-4KB-blocks")]
    public string DataSet { get; set; } = "";

    protected ArraySegment<byte>[] Blocks = [];
    protected byte[] Dst = [];

    protected void SetupBlocks()
    {
        Blocks = DataSets.Get(DataSet).Blocks();
        Dst = new byte[LZ4Codec.CompressBound(Blocks.Max(b => b.Count))];
    }

    public long ProcessedBytes => DataSets.Get(DataSet).Size();
}

/// <summary>Fast compression (acceleration 1 ; ManagedCompressions level 1).</summary>
public class PackagesCompressFast : PackageComparisonBase
{
    private readonly Lz4Compressor _mc = new(1);

    [GlobalSetup]
    public void Setup() => SetupBlocks();

    [Benchmark(Baseline = true)]
    public long Native()
    {
        long total = 0;
        foreach (var b in Blocks)
        {
            total += NativeLZ4.CompressFast(b, Dst, 1);
        }

        return total;
    }

    [Benchmark]
    public long LZ4Managed()
    {
        long total = 0;
        foreach (var b in Blocks)
        {
            total += LZ4Codec.Compress(b, Dst);
        }

        return total;
    }

    [Benchmark]
    public long ManagedCompressions()
    {
        long total = 0;
        foreach (var b in Blocks)
        {
            total += _mc.Compress(b, Dst);
        }

        return total;
    }
}

/// <summary>HC level 9.</summary>
public class PackagesCompressHC9 : PackageComparisonBase
{
    private const int Level = 9;
    private readonly Lz4Compressor _mc = new(Level);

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
    public long LZ4Managed()
    {
        long total = 0;
        foreach (var b in Blocks)
        {
            total += LZ4Codec.CompressHC(b, Dst, Level);
        }

        return total;
    }

    [Benchmark]
    public long ManagedCompressions()
    {
        long total = 0;
        foreach (var b in Blocks)
        {
            total += _mc.Compress(b, Dst);
        }

        return total;
    }
}

/// <summary>Block decompression of blocks compressed by the fast compressor (lz4, acceleration 1).</summary>
public class PackagesDecompress : PackageComparisonBase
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
    public long LZ4Managed()
    {
        long total = 0;
        for (int i = 0; i < _compressed.Length; i++)
        {
            total += LZ4Codec.Decompress(_compressed[i], _out.AsSpan(0, Blocks[i].Count));
        }

        return total;
    }

    [Benchmark]
    public long ManagedCompressions()
    {
        long total = 0;
        for (int i = 0; i < _compressed.Length; i++)
        {
            if (!Lz4Block.TryDecompress(_compressed[i], _out.AsSpan(0, Blocks[i].Count), out int written))
            {
                throw new InvalidDataException("ManagedCompressions.Lz4 : decompression failed");
            }

            total += written;
        }

        return total;
    }
}
