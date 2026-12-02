using System.Buffers;
using BenchmarkDotNet.Attributes;

namespace LZ4.Managed.Benchmarks;

// Frame streams : the managed streams against NativeCompressions.LZ4 (native lz4frame.c), data processed in 64 KB chunks.
// Native compresses with LZ4Encoder.Compress() per chunk then Close() (LZ4F_compressBegin / Update / End),
// and decompresses with LZ4Decoder.Decompress() (LZ4F_decompress) into a 64 KB output buffer per call, each reused across frames.
// NativeStream is the package's LZ4Stream, created per frame as the managed streams are (theirs pool buffers and LZ4 state).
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

/// <summary>LZ4Encoder and LZ4Stream vs LZ4FrameEncoderStream, written in 64 KB chunks.</summary>
public class StreamCompress : StreamBenchmarkBase
{
    private NativeLZ4.FrameEncoder? _native;
    private byte[] _nativeDst = [];
    private byte[] _managedDst = [];

    [GlobalSetup]
    public void Setup()
    {
        SetupData();
        _native = new NativeLZ4.FrameEncoder(Options);
        _nativeDst = new byte[_native.Bound(Data.Length, ChunkSize)];
        _managedDst = new byte[LZ4Frame.MaxCompressedSize(Data.Length, Options)];
    }

    [GlobalCleanup]
    public void Cleanup() => _native?.Dispose();

    [Benchmark(Baseline = true)]
    public long Native() => _native!.Compress(Data, ChunkSize, _nativeDst);

    [Benchmark]
    public long NativeStream()
    {
        using var output = new MemoryStream(_nativeDst);
        var options = NativeLZ4.ToOptions(Options, 0);
        using (var encoder = new NativeCompressions.LZ4Stream(output, in options, leaveOpen: true))
        {
            for (int pos = 0; pos < Data.Length; pos += ChunkSize)
            {
                encoder.Write(Data, pos, Math.Min(ChunkSize, Data.Length - pos));
            }
        }

        return output.Position;
    }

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

/// <summary>Native and managed buffer decoding and stream reads into a 64 KB buffer.</summary>
public class StreamDecompress : StreamBenchmarkBase
{
    [Params(false, true)]
    public bool IndependentBlocks { get; set; }

    private NativeLZ4.FrameDecoder? _native;
    private LZ4FrameDecompressor? _managed;
    private byte[] _frame = [];
    private readonly byte[] _chunk = new byte[ChunkSize];

    [GlobalSetup]
    public void Setup()
    {
        SetupData();
        _native = new NativeLZ4.FrameDecoder();
        _managed = new LZ4FrameDecompressor();
        _frame = NativeCompressions.LZ4.Compress(Data, NativeLZ4.ToOptions(Options with { IndependentBlocks = IndependentBlocks }, Data.Length));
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
    public long NativeStream()
    {
        using var decoder = new NativeCompressions.LZ4Stream(new MemoryStream(_frame), System.IO.Compression.CompressionMode.Decompress);
        long total = 0;
        int n;
        while ((n = decoder.Read(_chunk)) > 0)
        {
            total += n;
        }

        return total;
    }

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
