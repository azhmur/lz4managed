using System.Buffers;
using BenchmarkDotNet.Attributes;
using LZ4Managed.Reference;

namespace LZ4Managed.Benchmarks;

// Frame streams : the managed streams against the native streaming API of lz4frame.c, data processed in 64 KB chunks.
// Native compresses with LZ4F_compressBegin() / LZ4F_compressUpdate() per chunk / LZ4F_compressEnd(),
// and decompresses with LZ4F_decompress() into a 64 KB output buffer per call, each on a context reused across frames.
// The managed streams are created per frame, as in typical use : their buffers and LZ4 state come from pools.
// Native streaming output differs slightly from one-shot frames (LZ4F_compressUpdate() keeps history in its own buffer),
// the managed encoder stream produces one-shot frames : both do the same work, not the exact same bytes.

public abstract class StreamBenchmarkBase : IThroughputBenchmark
{
    protected const int ChunkSize = 64 * 1024;

    [ParamsSource(nameof(DataSetNames))]
    public string DataSet { get; set; } = "";

    public static IEnumerable<string> DataSetNames => DataSets.WholeNames;

    /// <summary>0 : fast (default) ; 9 : high compression (default HC level).</summary>
    [Params(0, 9)]
    public int Level { get; set; }

    protected byte[] Data = [];
    protected LZ4FrameOptions Options = LZ4FrameOptions.Default;

    public long ProcessedBytes => DataSets.Get(DataSet).Data.Length;

    protected void SetupData()
    {
        Data = DataSets.Get(DataSet).Data;
        Options = new LZ4FrameOptions { CompressionLevel = Level };
    }
}

/// <summary>LZ4F_compressBegin/Update/End vs LZ4FrameEncoderStream, written in 64 KB chunks.</summary>
public class StreamCompress : StreamBenchmarkBase
{
    private LZ4Native.FrameEncoder? _native;
    private byte[] _nativeDst = [];
    private byte[] _managedDst = [];

    [GlobalSetup]
    public void Setup()
    {
        SetupData();
        _native = new LZ4Native.FrameEncoder(Options);
        _nativeDst = new byte[_native.Bound(Data.Length, ChunkSize)];
        _managedDst = new byte[LZ4Frame.MaxCompressedSize(Data.Length, Options)];
    }

    [GlobalCleanup]
    public void Cleanup() => _native?.Dispose();

    [Benchmark(Baseline = true)]
    public long Native() => _native!.Compress(Data, ChunkSize, _nativeDst);

    [Benchmark]
    public long Managed()
    {
        using var output = new MemoryStream(_managedDst);
        using (var encoder = new LZ4FrameEncoderStream(output, Options, leaveOpen: true))
        {
            for (int pos = 0; pos < Data.Length; pos += ChunkSize)
            {
                encoder.Write(Data, pos, Math.Min(ChunkSize, Data.Length - pos));
            }
        }

        return output.Position;
    }
}

/// <summary>Native and managed buffer decoding and managed stream reads into a 64 KB buffer.</summary>
public class StreamDecompress : StreamBenchmarkBase
{
    [Params(false, true)]
    public bool IndependentBlocks { get; set; }

    private LZ4Native.FrameDecoder? _native;
    private LZ4FrameDecompressor? _managed;
    private byte[] _frame = [];
    private readonly byte[] _chunk = new byte[ChunkSize];

    [GlobalSetup]
    public void Setup()
    {
        SetupData();
        _native = new LZ4Native.FrameDecoder();
        _managed = new LZ4FrameDecompressor();
        _frame = LZ4Native.CompressFrameToArray(Data, Options with { IndependentBlocks = IndependentBlocks });
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _native?.Dispose();
        _managed?.Dispose();
    }

    [Benchmark(Baseline = true)]
    public long Native() => _native!.Decompress(_frame, _chunk);

    [Benchmark]
    public long ManagedBuffer()
    {
        LZ4FrameDecompressor decoder = _managed!;
        decoder.Reset();
        ReadOnlySpan<byte> source = _frame;
        long total = 0;
        while (true)
        {
            OperationStatus status = decoder.Decompress(source, _chunk, out int consumed, out int written);
            total += written;
            source = source.Slice(consumed);
            if (status == OperationStatus.Done)
            {
                return total;
            }

            if (status != OperationStatus.DestinationTooSmall)
            {
                throw new InvalidDataException("The benchmark frame did not decode completely.");
            }
        }
    }

    [Benchmark]
    public long Managed()
    {
        using var decoder = new LZ4FrameDecoderStream(new MemoryStream(_frame));
        long total = 0;
        int n;
        while ((n = decoder.Read(_chunk)) > 0)
        {
            total += n;
        }

        return total;
    }
}
