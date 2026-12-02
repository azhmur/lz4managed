using System.Buffers;
using BenchmarkDotNet.Attributes;
using LZ4.Managed.Reference;

namespace LZ4.Managed.Benchmarks;

/// <summary>Whole-frame decoding into a caller-owned destination or a newly allocated array.</summary>
public class FrameArrayDecompress : IThroughputBenchmark
{
    [Params("corelib", "text-8MB")]
    public string DataSet { get; set; } = "";

    [Params(false, true)]
    public bool ContentSize { get; set; }

    public long ProcessedBytes => DataSets.Get(DataSet).Data.Length;

    private byte[] _frame = [];
    private byte[] _destination = [];

    [GlobalSetup]
    public void Setup()
    {
        byte[] data = DataSets.Get(DataSet).Data;
        _frame = LZ4Frame.Compress(data, new LZ4FrameOptions { ContentSize = ContentSize });
        _destination = new byte[data.Length];
    }

    [Benchmark(Baseline = true)]
    public int ReusedSpan() => LZ4Frame.Decompress(_frame, _destination);

    [Benchmark]
    public byte[] NewArray() => LZ4Frame.Decompress(_frame);
}

/// <summary>Stream and reusable incremental decoding overhead for short, single-block frames.</summary>
public class SmallFrameDecompress : IThroughputBenchmark
{
    [Params(1024, 4096)]
    public int Size { get; set; }

    [Params(false, true)]
    public bool Checksums { get; set; }

    public long ProcessedBytes => Size;

    private byte[] _frame = [];
    private byte[] _destination = [];
    private LZ4FrameDecompressor? _incremental;

    [GlobalSetup]
    public void Setup()
    {
        byte[] data = TestData.Text(Size, 2);
        _frame = LZ4Frame.Compress(data, new LZ4FrameOptions { BlockChecksum = Checksums, ContentChecksum = Checksums });
        _destination = new byte[Size];
        _incremental = new LZ4FrameDecompressor();
    }

    [GlobalCleanup]
    public void Cleanup() => _incremental?.Dispose();

    [Benchmark]
    public int Stream()
    {
        using var decoder = new LZ4FrameDecoderStream(new MemoryStream(_frame));
        int written = decoder.Read(_destination);
        if (written != Size || decoder.ReadByte() != -1)
        {
            throw new InvalidDataException("The benchmark frame did not decode completely.");
        }

        return written;
    }

    [Benchmark]
    public int Incremental()
    {
        LZ4FrameDecompressor decoder = _incremental!;
        decoder.Reset();
        if (decoder.Decompress(_frame, _destination, out _, out int written) != OperationStatus.Done)
        {
            throw new InvalidDataException("The benchmark frame did not decode completely.");
        }

        return written;
    }
}
